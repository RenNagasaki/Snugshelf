using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// Job <c>youtube-feeds</c> (D164 (4)): for every active link of an active user who sees a YouTube library, under the
/// link lock, reads the subscriptions (a snapshot at most <see cref="SnapshotMaxAge"/> old, kept on a quota stop), the
/// RSS feeds of the subscribed channels (four at a time, shared feed cache) and records first sightings in
/// <c>YouTubeSeenVideo</c>. A first sighting notifies when the channel's bell is on and the video is newer than the link
/// baseline, the subscription and <see cref="NotifyWindow"/>. Mutes of channels no longer subscribed go only after a
/// complete fresh snapshot. Counters: links, skipped, channels, feeds-failed, new-videos, notifications, quota-stopped.
/// </summary>
public sealed class YouTubeFeedsJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    YouTubeApi api,
    YouTubeLiveData live,
    YouTubeAccountService accounts,
    IItemVisibilityCache visibility,
    INotificationPublisher notifications,
    IEventBus events,
    TimeProvider time) : IJobHandler
{
    public static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromHours(6);

    public static readonly TimeSpan NotifyWindow = TimeSpan.FromDays(7);

    public static readonly TimeSpan TitleRefresh = TimeSpan.FromDays(1);

    public const string PayloadVideoId = "videoId";

    public const string PayloadChannelId = "channelId";

    private const int Parallelism = 4;

    public string Kind => JobKinds.YouTubeFeeds;

    public static string DedupeKey(string videoId) => "yt:" + videoId;

    private sealed record LinkRow(Guid Id, Guid UserId, DateTimeOffset FeedBaselineAt);

    private sealed record YouTubeLibrary(Guid Id, string Name);

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.SetResult(await RunAllAsync(context.ReportProgress, cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyDictionary<string, long>> RunAllAsync(Action<double>? progress, CancellationToken cancellationToken)
    {
        List<LinkRow> links;
        List<YouTubeLibrary> libraries;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            libraries = await db.Libraries.AsNoTracking().Where(l => l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null)
                .Select(l => new YouTubeLibrary(l.Id, l.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
            links = await db.YouTubeAccountLinks.AsNoTracking().Where(l => l.State == YouTubeAccountLink.Active).OrderBy(l => l.Id)
                .Select(l => new LinkRow(l.Id, l.UserId, l.FeedBaselineAt)).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        libraries = [.. libraries.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.Id)];
        var counters = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["links"] = links.Count, ["skipped"] = 0, ["channels"] = 0, ["feeds-failed"] = 0, ["new-videos"] = 0, ["notifications"] = 0,
            ["quota-stopped"] = 0,
        };
        var done = 0;
        foreach (var link in links)
        {
            var viewer = await visibility.GetViewerAsync(link.UserId, cancellationToken).ConfigureAwait(false);
            var visible = viewer is null ? [] : libraries.Where(l => viewer.IsAdmin || viewer.LibraryIds.Contains(l.Id)).ToList();
            if (visible.Count == 0)
                counters["skipped"]++;
            else
                await RunLinkAsync(link, visible, counters, cancellationToken).ConfigureAwait(false);
            progress?.Invoke((double)++done / links.Count);
        }
        return counters;
    }

    private async Task RunLinkAsync(LinkRow row, List<YouTubeLibrary> visible, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        await using var held = await accounts.LockAsync(row.UserId, cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            counters["skipped"]++;
            return;
        }
        YouTubeAccountLink? link;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            link = await db.YouTubeAccountLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == row.Id, cancellationToken).ConfigureAwait(false);
        if (link is null || link.State != YouTubeAccountLink.Active || link.FeedBaselineAt != row.FeedBaselineAt)
        {
            counters["skipped"]++;
            return;
        }
        var now = time.GetUtcNow();
        if (link.TitleRefreshedAt is null || now - link.TitleRefreshedAt >= TitleRefresh)
            await RefreshTitleAsync(link, now, cancellationToken).ConfigureAwait(false);

        var fresh = await live.SubscriptionsAsync(link.UserId, SnapshotMaxAge, cancellationToken).ConfigureAwait(false);
        YouTubeSubscriptionSnapshot snapshot;
        if (fresh.IsOk)
        {
            snapshot = fresh.Value!;
        }
        else
        {
            if (fresh.Code == YouTubeErrors.QuotaExceeded)
                counters["quota-stopped"]++;
            if (fresh.Code is not (YouTubeErrors.QuotaExceeded or YouTubeErrors.Unreachable) || live.CachedSubscriptions(link.UserId) is not { } kept)
            {
                counters["skipped"]++;
                return;
            }
            snapshot = kept;
        }
        var channels = snapshot.List.Items;
        counters["channels"] += channels.Count;

        var muted = await MutesAsync(link.UserId, snapshot, cancellationToken).ConfigureAwait(false);
        var feeds = new ConcurrentDictionary<string, YouTubeFeed>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(channels, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (channel, ct) =>
            {
                if (await live.FeedAsync(channel.ChannelId, fetch: true, ct).ConfigureAwait(false) is { } cached)
                    feeds[channel.ChannelId] = cached.Feed;
            }).ConfigureAwait(false);
        counters["feeds-failed"] += channels.Count(c => !feeds.ContainsKey(c.ChannelId));

        var sightings = channels.Where(c => feeds.ContainsKey(c.ChannelId))
            .SelectMany(c => feeds[c.ChannelId].Entries.Select(e => (Channel: c, Entry: e)))
            .GroupBy(s => s.Entry.VideoId, StringComparer.Ordinal).Select(g => g.First()).ToList();
        var added = await RecordSeenAsync(link.UserId, sightings.Select(s => (s.Entry.VideoId, s.Channel.ChannelId)).ToList(), now, cancellationToken)
            .ConfigureAwait(false);
        counters["new-videos"] += added.Count;
        if (added.Count == 0)
            return;
        var floor = Max(link.FeedBaselineAt, now - NotifyWindow);
        var target = visible[0].Id;
        foreach (var (channel, entry) in sightings.Where(s => added.Contains(s.Entry.VideoId)).OrderBy(s => s.Entry.PublishedAt))
        {
            if (muted.Contains(channel.ChannelId) || entry.PublishedAt <= Max(floor, channel.SubscribedAt))
                continue;
            var draft = new NotificationDraft(link.UserId, NotificationKinds.YouTubeVideo, DedupeKey(entry.VideoId),
                new JsonObject { [PayloadVideoId] = entry.VideoId, [PayloadChannelId] = channel.ChannelId }, TargetLibraryId: target);
            if (await notifications.PublishAsync(draft, cancellationToken).ConfigureAwait(false))
                counters["notifications"]++;
        }
        foreach (var library in visible)
            events.Publish(new LibraryChangedEvent(library.Id, link.UserId));
    }

    private async Task RefreshTitleAsync(YouTubeAccountLink link, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var access = await accounts.AccessAsync(link.UserId, cancellationToken).ConfigureAwait(false);
        if (!access.IsOk)
            return;
        var own = await api.OwnChannelAsync(access.Value!.Token, cancellationToken).ConfigureAwait(false);
        if (!own.IsOk)
            return;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeAccountLinks.Where(l => l.Id == link.Id).ExecuteUpdateAsync(u => u
            .SetProperty(l => l.GoogleChannelId, own.Value?.ChannelId)
            .SetProperty(l => l.Title, own.Value?.Title)
            .SetProperty(l => l.TitleRefreshedAt, now), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The muted channel ids; a complete snapshot read in this run also removes mutes of channels no longer subscribed.</summary>
    private async Task<HashSet<string>> MutesAsync(Guid userId, YouTubeSubscriptionSnapshot snapshot, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var muted = (await db.YouTubeChannelMutes.Where(m => m.UserId == userId).Select(m => m.ChannelId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToHashSet(StringComparer.Ordinal);
        if (snapshot.FetchedNow && snapshot.List.Complete)
        {
            var subscribed = snapshot.List.Items.Select(s => s.ChannelId).ToHashSet(StringComparer.Ordinal);
            var stale = muted.Where(m => !subscribed.Contains(m)).ToList();
            if (stale.Count > 0)
            {
                await db.YouTubeChannelMutes.Where(m => m.UserId == userId && stale.Contains(m.ChannelId)).ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
                muted.ExceptWith(stale);
            }
        }
        return muted;
    }

    /// <summary>Refreshes <c>SeenAt</c> of known videos, inserts the others and returns their ids.</summary>
    private async Task<HashSet<string>> RecordSeenAsync(Guid userId, List<(string VideoId, string ChannelId)> sightings, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var added = new HashSet<string>(StringComparer.Ordinal);
        if (sightings.Count == 0)
            return added;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in sightings.Chunk(500))
        {
            var ids = chunk.Select(s => s.VideoId).ToList();
            var known = (await db.YouTubeSeenVideos.Where(v => v.UserId == userId && ids.Contains(v.VideoId)).Select(v => v.VideoId)
                .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
            if (known.Count > 0)
            {
                await db.YouTubeSeenVideos.Where(v => v.UserId == userId && ids.Contains(v.VideoId))
                    .ExecuteUpdateAsync(u => u.SetProperty(v => v.SeenAt, now), cancellationToken).ConfigureAwait(false);
            }
            foreach (var (videoId, channelId) in chunk.Where(s => !known.Contains(s.VideoId)))
            {
                db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = userId, VideoId = videoId, ChannelId = channelId, SeenAt = now });
                added.Add(videoId);
            }
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}

/// <summary>Enqueues <c>youtube-feeds</c> when an active link and a YouTube library exist and no such job waits or runs.</summary>
public sealed partial class YouTubeFeedScheduler(IServiceProvider services, ILogger<YouTubeFeedScheduler> logger)
{
    /// <summary><c>true</c> when a job was enqueued.</summary>
    public async Task<bool> EnqueueIfDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            if (!scheduler.CanRun(JobKinds.YouTubeFeeds))
                return false;
            await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await db.YouTubeAccountLinks.AnyAsync(l => l.State == YouTubeAccountLink.Active, cancellationToken).ConfigureAwait(false)
                    || !await db.Libraries.AnyAsync(l => l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null, cancellationToken).ConfigureAwait(false))
                    return false;
                if (await db.Jobs.AnyAsync(j => j.Kind == JobKinds.YouTubeFeeds && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken)
                        .ConfigureAwait(false))
                    return false;
            }
            await scheduler.EnqueueAsync(new JobRequest(JobKinds.YouTubeFeeds), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogEnqueueFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enqueue the YouTube feed fetch")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Runs <see cref="YouTubeFeedScheduler"/> <see cref="FirstRun"/> after the start and then every <see cref="Tick"/>
/// (<c>Task.Delay</c> per round, so a clock jump fires once).
/// </summary>
public sealed class YouTubeFeedTicker(YouTubeFeedScheduler scheduler, TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var wait = FirstRun;
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(wait, time, stoppingToken).ConfigureAwait(false);
                await scheduler.EnqueueIfDueAsync(stoppingToken).ConfigureAwait(false);
                wait = Tick;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
