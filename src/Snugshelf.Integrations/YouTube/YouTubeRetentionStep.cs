using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// Housekeeping step <c>youtube</c> (D155 (i), YouTube API policy III.E.4): video rows the feed has not listed for
/// <see cref="MaxAge"/> go (the feed refreshes <c>FetchedAt</c> of every row it still lists), channels nobody follows
/// go with their videos, then <c>youtube-video</c> notifications and watched states whose video is gone.
/// Runs before the notification retention (order 66).
/// </summary>
public sealed class YouTubeRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public string Name => "youtube";

    public int Order => 64;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - MaxAge;
        var follows = db.YouTubeFollows;
        var videos = db.YouTubeVideos;
        var old = await HousekeepingDelete.BatchAsync(db.YouTubeVideos, v => v.FetchedAt < cutoff, options.BatchSize, cancellationToken).ConfigureAwait(false);
        var unfollowed = await HousekeepingDelete.BatchAsync(db.YouTubeChannels, c => !follows.Any(f => f.YouTubeChannelId == c.Id), options.BatchSize,
            cancellationToken).ConfigureAwait(false);
        var notifications = await HousekeepingDelete.BatchAsync(db.UserNotifications,
            n => n.Kind == NotificationKinds.YouTubeVideo && !videos.Any(v => "yt:" + v.VideoId == n.DedupeKey), options.BatchSize, cancellationToken)
            .ConfigureAwait(false);
        var states = await HousekeepingDelete.BatchAsync(db.YouTubeVideoStates, s => !videos.Any(v => v.VideoId == s.VideoId), options.BatchSize, cancellationToken)
            .ConfigureAwait(false);
        return HousekeepingDelete.Combine(old, unfollowed, notifications, states);
    }
}
