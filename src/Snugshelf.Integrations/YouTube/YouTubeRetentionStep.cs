using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// Housekeeping step <c>youtube</c> (D164 (5)): seen video ids whose <c>SeenAt</c> is older than <see cref="SeenMaxAge"/>
/// (the ticker refreshes it while the feed lists the id), watched states not updated for <see cref="StateMaxAge"/>, and
/// for links <c>needs-relink</c> for <see cref="RelinkMaxAge"/> the own channel id and title (set null) and the user's mutes.
/// </summary>
public sealed class YouTubeRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan SeenMaxAge = TimeSpan.FromDays(30);

    public static readonly TimeSpan StateMaxAge = TimeSpan.FromDays(180);

    public static readonly TimeSpan RelinkMaxAge = TimeSpan.FromDays(30);

    public string Name => "youtube";

    public int Order => 64;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var seenCutoff = context.Now - SeenMaxAge;
        var stateCutoff = context.Now - StateMaxAge;
        var relinkCutoff = context.Now - RelinkMaxAge;
        var links = db.YouTubeAccountLinks;
        var seen = await HousekeepingDelete.BatchAsync(db.YouTubeSeenVideos, v => v.SeenAt < seenCutoff, options.BatchSize, cancellationToken).ConfigureAwait(false);
        var states = await HousekeepingDelete.BatchAsync(db.FeedEntryStates,
            s => s.SourceKind == TransitionalFeeds.YouTubeSourceKind && s.UpdatedAt < stateCutoff, options.BatchSize, cancellationToken)
            .ConfigureAwait(false);
        var mutes = await HousekeepingDelete.BatchAsync(db.YouTubeChannelMutes,
            m => links.Any(l => l.UserId == m.UserId && l.State == YouTubeAccountLink.NeedsRelink && l.NeedsRelinkSince <= relinkCutoff),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        await db.YouTubeAccountLinks
            .Where(l => l.State == YouTubeAccountLink.NeedsRelink && l.NeedsRelinkSince <= relinkCutoff && (l.Title != null || l.GoogleChannelId != null))
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.Title, (string?)null).SetProperty(l => l.GoogleChannelId, (string?)null), cancellationToken)
            .ConfigureAwait(false);
        return HousekeepingDelete.Combine(seen, states, mutes);
    }
}

/// <summary>
/// Housekeeping step <c>youtube-notifications</c> (D164 (5)): a <c>youtube-video</c> notification whose video YouTube
/// no longer knows (the recipient's <c>videos.list</c> answered without it) goes. Recipients without an active link or
/// a failed call keep their rows. Runs before the notification retention (order 66).
/// </summary>
public sealed class YouTubeNotificationRetentionStep(YouTubeLiveData live, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "youtube-notifications";

    public int Order => 65;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var rows = await db.UserNotifications.AsNoTracking()
            .Where(n => n.Kind == NotificationKinds.YouTubeVideo
                && db.YouTubeAccountLinks.Any(l => l.UserId == n.UserId && l.State == YouTubeAccountLink.Active))
            .Select(n => new { n.Id, n.UserId, n.DedupeKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var gone = new List<Guid>();
        foreach (var user in rows.GroupBy(r => r.UserId))
        {
            var byVideo = user.Where(r => r.DedupeKey.StartsWith(YouTubeFeedsJob.DedupeKey(""), StringComparison.Ordinal))
                .ToLookup(r => r.DedupeKey[YouTubeFeedsJob.DedupeKey("").Length..], StringComparer.Ordinal);
            var ids = byVideo.Select(g => g.Key).Where(YouTubeIds.IsVideoId).ToList();
            if (ids.Count == 0)
                continue;
            var lookup = await live.VideosAsync(user.Key, ids, cancellationToken).ConfigureAwait(false);
            if (lookup.IsOk)
                gone.AddRange(lookup.Value!.Gone.SelectMany(id => byVideo[id]).Select(r => r.Id));
        }
        var deleted = 0;
        foreach (var chunk in gone.Chunk(Math.Max(1, options.BatchSize)))
            deleted += await db.UserNotifications.Where(n => chunk.Contains(n.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return new HousekeepingStepResult(deleted);
    }
}
