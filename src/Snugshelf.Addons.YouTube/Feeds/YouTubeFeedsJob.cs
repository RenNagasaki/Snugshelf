using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Job <c>feeds</c> (D164 (4)): for every active link of a user who sees a YouTube library, under the link lock, reads the
/// subscriptions (a snapshot at most <see cref="SnapshotMaxAge"/> old, kept on a quota stop) and the RSS feeds of the
/// subscribed channels and records first sightings. A first sighting notifies when the channel's bell is on and the video is
/// newer than the link baseline, the subscription and <see cref="NotifyWindow"/>. Sightings are committed before anything is
/// published, so a stop in between loses notifications and never repeats one. A failure ends only that user's run.
/// Counters: links, skipped, failed, channels, feeds-failed, new-videos, notifications, quota-stopped.
/// </summary>
internal sealed partial class YouTubeFeedsJob(
    YouTubeLinkStore links,
    YouTubeAccountService accounts,
    YouTubeLiveData live,
    YouTubeApi api,
    YouTubeMuteStore mutes,
    YouTubeSeenStore seen,
    IAddonUsers users,
    ILibraryQuery libraries,
    IAddonNotifications notifications,
    IAddonClientEvents events,
    TimeProvider time,
    ILogger<YouTubeFeedsJob> logger) : IAddonJobHandler
{
    public static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromHours(6);

    public static readonly TimeSpan NotifyWindow = TimeSpan.FromDays(7);

    public static readonly TimeSpan TitleRefresh = TimeSpan.FromDays(1);

    private const int Parallelism = 4;

    private sealed class Counters
    {
        public int Links { get; init; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public int Channels { get; set; }

        public int FeedsFailed { get; set; }

        public int NewVideos { get; set; }

        public int Notifications { get; set; }

        public int QuotaStopped { get; set; }

        public JsonObject ToResult() => new()
        {
            ["links"] = Links,
            ["skipped"] = Skipped,
            ["failed"] = Failed,
            ["channels"] = Channels,
            ["feeds-failed"] = FeedsFailed,
            ["new-videos"] = NewVideos,
            ["notifications"] = Notifications,
            ["quota-stopped"] = QuotaStopped,
        };
    }

    public async Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (active, unreadable) = await ActiveLinksAsync(cancellationToken).ConfigureAwait(false);
        if (unreadable > 0)
            LogLinksUnreadable(logger, unreadable);
        var counters = new Counters { Links = active.Count + unreadable, Failed = unreadable };
        for (var i = 0; i < active.Count; i++)
        {
            var (userId, linkId) = active[i];
            try
            {
                if (!await RunUserAsync(userId, linkId, counters, cancellationToken).ConfigureAwait(false))
                    counters.Skipped++;
            }
#pragma warning disable CA1031 // One user's broken row or timed out transaction must not keep the others from their run.
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                counters.Failed++;
                LogUserFailed(logger, e);
            }
            context.ReportProgress(i + 1, active.Count);
        }
        context.SetResult(counters.ToResult());
    }

    private async Task<(List<(Guid UserId, Guid LinkId)> Active, int Unreadable)> ActiveLinksAsync(CancellationToken cancellationToken)
    {
        var active = new List<(Guid, Guid)>();
        var unreadable = 0;
        Guid? after = null;
        do
        {
            var page = await links.ListAsync(after, cancellationToken).ConfigureAwait(false);
            foreach (var (userId, link) in page.Links)
            {
                if (link is null)
                    unreadable++;
                else if (link.IsActive)
                    active.Add((userId, link.Id));
            }
            after = page.NextAfterUserId;
        }
        while (after is not null);
        return (active, unreadable);
    }

    /// <summary><c>false</c> when the user's feeds could not be looked at or their sightings not be stored.</summary>
    private async Task<bool> RunUserAsync(Guid userId, Guid linkId, Counters counters, CancellationToken cancellationToken)
    {
        if (await users.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return false;
        var visible = (await libraries.ListAsync(viewer, cancellationToken).ConfigureAwait(false)).Where(l => l.Type == YouTubeNames.LibraryType).ToList();
        if (visible.Count == 0)
            return false;
        await using var held = await accounts.LockAsync(userId, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return false;
        var link = await links.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (link is null || link.Id != linkId || !link.IsActive)
            return false;

        var now = time.GetUtcNow();
        if (link.TitleRefreshedAt is not { } refreshed || now - refreshed >= TitleRefresh)
            await RefreshTitleAsync(userId, cancellationToken).ConfigureAwait(false);
        var snapshot = await SnapshotAsync(userId, counters, cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.LinkId != linkId)
            return false;
        var channels = snapshot.List.Items;
        counters.Channels += channels.Count;
        if (snapshot.FetchedNow && snapshot.List.Complete)
        {
            await mutes.PruneAsync(userId, linkId, channels.Select(c => c.ChannelId).ToHashSet(StringComparer.Ordinal), snapshot.RequestedAt, cancellationToken)
                .ConfigureAwait(false);
        }

        var feeds = await FeedsAsync(channels, cancellationToken).ConfigureAwait(false);
        counters.FeedsFailed += channels.Count(c => !feeds.ContainsKey(c.ChannelId));
        var listed = channels.Where(c => feeds.ContainsKey(c.ChannelId))
            .SelectMany(c => feeds[c.ChannelId].Entries.Select(e => (Channel: c, Entry: e)))
            .DistinctBy(v => v.Entry.VideoId, StringComparer.Ordinal).ToList();
        var recorded = await seen.RecordAsync(userId, linkId, [.. listed.Select(v => new YouTubeSighting(v.Channel.ChannelId, v.Entry.VideoId))], cancellationToken)
            .ConfigureAwait(false);
        if (recorded.Status != YouTubeWrite.Done)
        {
            LogNotRecorded(logger, recorded.Status);
            return false;
        }
        counters.NewVideos += recorded.Added.Count;
        if (recorded.Added.Count == 0)
            return true;

        var muted = await mutes.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        var floor = Max(link.FeedBaselineAt, now - NotifyWindow);
        foreach (var (channel, entry) in listed.Where(v => recorded.Added.Contains(v.Entry.VideoId)).OrderBy(v => v.Entry.PublishedAt))
        {
            if (muted.Contains(channel.ChannelId) || entry.PublishedAt <= Max(floor, channel.SubscribedAt))
                continue;
            var draft = YouTubeVideoNotification.Draft(userId, visible[0].Id, entry.VideoId, channel.ChannelId);
            if (await notifications.PublishAsync(draft, cancellationToken).ConfigureAwait(false))
                counters.Notifications++;
        }
        foreach (var library in visible)
            await events.PublishLibraryChangedAsync(library.Id, userId, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task RefreshTitleAsync(Guid userId, CancellationToken cancellationToken)
    {
        var own = await live.CallAsync(userId, api.OwnChannelAsync, YouTubeErrors.NotLinked, cancellationToken).ConfigureAwait(false);
        if (own.Value is { } answer)
            await links.RefreshTitleAsync(userId, answer.LinkId, answer.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The subscriptions, or those still in memory while YouTube refuses for its quota or cannot be reached.</summary>
    private async Task<YouTubeSubscriptionSnapshot?> SnapshotAsync(Guid userId, Counters counters, CancellationToken cancellationToken)
    {
        var fresh = await live.SubscriptionsAsync(userId, SnapshotMaxAge, cancellationToken).ConfigureAwait(false);
        if (fresh.IsOk)
            return fresh.Value;
        if (fresh.Code == YouTubeErrors.QuotaExceeded)
            counters.QuotaStopped++;
        return fresh.Code is YouTubeErrors.QuotaExceeded or YouTubeErrors.Unreachable ? live.CachedSubscriptions(userId) : null;
    }

    private async Task<ConcurrentDictionary<string, YouTubeFeed>> FeedsAsync(IReadOnlyList<YouTubeSubscription> channels, CancellationToken cancellationToken)
    {
        var feeds = new ConcurrentDictionary<string, YouTubeFeed>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(channels, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (channel, stop) =>
            {
                if (await live.FeedAsync(channel.ChannelId, stop).ConfigureAwait(false) is { } cached)
                    feeds[channel.ChannelId] = cached.Feed;
            }).ConfigureAwait(false);
        return feeds;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    [LoggerMessage(Level = LogLevel.Warning, Message = "The YouTube feed run of one user failed, the other users go on")]
    private static partial void LogUserFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} stored YouTube links cannot be read, the feed run leaves these users out")]
    private static partial void LogLinksUnreadable(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The new YouTube videos of one user could not be stored ({Outcome}), the next run tries again")]
    private static partial void LogNotRecorded(ILogger logger, YouTubeWrite outcome);
}
