using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>What one feed result changed.</summary>
public sealed record YouTubeFeedOutcome(int NewVideos, int Notifications, bool Failed);

/// <summary>
/// Writes feed results into <c>YouTubeChannel</c>/<c>YouTubeVideo</c> (D155 (i)). Listed videos get <c>FetchedAt</c> =
/// <c>LastFetchedAt</c> of the channel, so a <c>304</c> can refresh exactly the rows the last feed listed (YouTube API
/// policy III.E.4: stored data is refreshed or deleted within 30 days). 404 and unreadable XML count
/// <c>FailedRuns</c>; the third in a row raises the admin notice <see cref="YouTubeErrors.FeedFailedNotice"/>, a success
/// resets it. New video ids notify each follower who still has access to the following library (<c>youtube-video</c>,
/// dedupe <c>yt:&lt;videoId&gt;</c>, payload ids only).
/// </summary>
public sealed class YouTubeFeedStore(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IServiceProvider services,
    TimeProvider time)
{
    public const int FailuresForNotice = 3;

    public static string DedupeKey(string videoId) => "yt:" + videoId;

    public const string PayloadVideoId = "videoId";

    public const string PayloadChannelId = "channelId";

    /// <summary>Inserts a channel seen for the first time together with its videos (no notifications) and returns its row id; an existing row wins.</summary>
    public async Task<Guid> AddChannelAsync(string channelId, string? titleHint, YouTubeFeedFetch fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        var feed = fetch.Feed ?? throw new ArgumentException("A new channel needs a fetched feed.", nameof(fetch));
        var now = Now();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await ChannelRowAsync(db, channelId, cancellationToken).ConfigureAwait(false) is { } existing)
                return existing;
            var channel = new YouTubeChannel
            {
                ChannelId = channelId,
                Title = feed.Title.Length > 0 ? feed.Title : titleHint ?? channelId,
                FeedETag = fetch.ETag,
                FeedLastModified = fetch.LastModified,
                LastFetchedAt = now,
            };
            db.YouTubeChannels.Add(channel);
            var known = await KnownVideosAsync(db, feed, cancellationToken).ConfigureAwait(false);
            foreach (var entry in feed.Entries.Where(e => !known.Contains(e.VideoId)))
                db.YouTubeVideos.Add(Video(channel.Id, entry, now));
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return channel.Id;
            }
            catch (DbUpdateException)
            {
                // A parallel follow of the same new channel inserted it first.
            }
        }
        await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await ChannelRowAsync(check, channelId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Channel {channelId} could not be stored.");
    }

    /// <summary>Applies one conditional fetch of a followed channel.</summary>
    public async Task<YouTubeFeedOutcome> ApplyAsync(Guid channelRowId, YouTubeFeedFetch fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        var now = Now();
        List<YouTubeVideo> added = [];
        string channelId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var channel = await db.YouTubeChannels.SingleOrDefaultAsync(c => c.Id == channelRowId, cancellationToken).ConfigureAwait(false);
            if (channel is null)
                return new YouTubeFeedOutcome(0, 0, false);
            channelId = channel.ChannelId;
            switch (fetch.Status)
            {
                case YouTubeFeedStatus.Unreachable:
                    return new YouTubeFeedOutcome(0, 0, true);
                case YouTubeFeedStatus.NotFound or YouTubeFeedStatus.Malformed:
                    channel.FailedRuns++;
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    if (channel.FailedRuns == FailuresForNotice)
                        await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, YouTubeErrors.FeedFailedNotice,
                            "youtube-channel:" + channel.ChannelId,
                            $"The feed of the YouTube channel {channel.Title} ({channel.ChannelId}) failed {FailuresForNotice} times in a row ({fetch.Status}).",
                            cancellationToken).ConfigureAwait(false);
                    return new YouTubeFeedOutcome(0, 0, true);
                case YouTubeFeedStatus.NotModified:
                    var previous = channel.LastFetchedAt;
                    if (previous is { } listedAt)
                    {
                        await db.YouTubeVideos.Where(v => v.YouTubeChannelId == channelRowId && v.FetchedAt == listedAt)
                            .ExecuteUpdateAsync(u => u.SetProperty(v => v.FetchedAt, now), cancellationToken).ConfigureAwait(false);
                    }
                    channel.LastFetchedAt = now;
                    channel.FailedRuns = 0;
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return new YouTubeFeedOutcome(0, 0, false);
            }

            var feed = fetch.Feed!;
            if (feed.Title.Length > 0)
                channel.Title = feed.Title;
            channel.FeedETag = fetch.ETag;
            channel.FeedLastModified = fetch.LastModified;
            channel.LastFetchedAt = now;
            channel.FailedRuns = 0;
            var ids = feed.Entries.Select(e => e.VideoId).ToList();
            var existing = await db.YouTubeVideos.Where(v => ids.Contains(v.VideoId)).ToDictionaryAsync(v => v.VideoId, StringComparer.Ordinal, cancellationToken)
                .ConfigureAwait(false);
            foreach (var entry in feed.Entries)
            {
                if (existing.TryGetValue(entry.VideoId, out var video))
                {
                    if (video.YouTubeChannelId != channelRowId)
                        continue;
                    video.Title = entry.Title;
                    video.PublishedAt = entry.PublishedAt;
                    video.FetchedAt = now;
                }
                else
                {
                    var row = Video(channelRowId, entry, now);
                    db.YouTubeVideos.Add(row);
                    added.Add(row);
                }
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        var notifications = added.Count == 0 ? 0 : await NotifyAsync(channelRowId, channelId, added, cancellationToken).ConfigureAwait(false);
        return new YouTubeFeedOutcome(added.Count, notifications, false);
    }

    private async Task<int> NotifyAsync(Guid channelRowId, string channelId, IReadOnlyList<YouTubeVideo> videos, CancellationToken cancellationToken)
    {
        List<(Guid UserId, Guid LibraryId)> follows;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var rows = await db.YouTubeFollows.AsNoTracking()
                .Where(f => f.YouTubeChannelId == channelRowId
                    && db.Libraries.Any(l => l.Id == f.LibraryId && l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null))
                .OrderBy(f => f.CreatedAt).Select(f => new { f.UserId, f.LibraryId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            follows = [.. rows.Select(r => (r.UserId, r.LibraryId))];
        }
        var visibility = services.GetRequiredService<IItemVisibilityCache>();
        var publisher = services.GetRequiredService<INotificationPublisher>();
        var count = 0;
        foreach (var group in follows.GroupBy(f => f.UserId))
        {
            var viewer = await visibility.GetViewerAsync(group.Key, cancellationToken).ConfigureAwait(false);
            if (viewer is null)
                continue;
            var library = group.Select(f => (Guid?)f.LibraryId).FirstOrDefault(l => viewer.IsAdmin || viewer.LibraryIds.Contains(l!.Value));
            if (library is null)
                continue;
            foreach (var video in videos)
            {
                var draft = new NotificationDraft(group.Key, NotificationKinds.YouTubeVideo, DedupeKey(video.VideoId),
                    new JsonObject { [PayloadVideoId] = video.VideoId, [PayloadChannelId] = channelId }, TargetLibraryId: library);
                if (await publisher.PublishAsync(draft, cancellationToken).ConfigureAwait(false))
                    count++;
            }
        }
        return count;
    }

    private static YouTubeVideo Video(Guid channelRowId, YouTubeFeedEntry entry, DateTimeOffset now) => new()
    {
        VideoId = entry.VideoId,
        YouTubeChannelId = channelRowId,
        Title = entry.Title,
        PublishedAt = entry.PublishedAt,
        ThumbUrl = YouTubeApi.ThumbnailUrl(entry.VideoId),
        FetchedAt = now,
    };

    private static async Task<HashSet<string>> KnownVideosAsync(SnugshelfDbContext db, YouTubeFeed feed, CancellationToken cancellationToken)
    {
        var ids = feed.Entries.Select(e => e.VideoId).ToList();
        var known = await db.YouTubeVideos.Where(v => ids.Contains(v.VideoId)).Select(v => v.VideoId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return known.ToHashSet(StringComparer.Ordinal);
    }

    private static Task<Guid?> ChannelRowAsync(SnugshelfDbContext db, string channelId, CancellationToken cancellationToken) =>
        db.YouTubeChannels.Where(c => c.ChannelId == channelId).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(cancellationToken);

    // Millisecond precision survives every provider's round trip, so FetchedAt == LastFetchedAt compares exactly.
    private DateTimeOffset Now()
    {
        var now = time.GetUtcNow().ToUniversalTime();
        return new DateTimeOffset(now.Ticks - (now.Ticks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
    }
}
