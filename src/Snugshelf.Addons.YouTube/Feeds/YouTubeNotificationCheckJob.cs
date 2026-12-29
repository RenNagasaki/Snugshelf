using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Job <c>notification-check</c> (D164 (5)): a notification whose video YouTube no longer knows (<c>videos.list</c> with the
/// recipient's link answered without it) goes. Recipients without an active link or with a failed call keep their rows.
/// Counters: checked, deleted, failed.
/// </summary>
internal sealed partial class YouTubeNotificationCheckJob(
    IAddonNotifications notifications,
    YouTubeLinkStore links,
    YouTubeLiveData live,
    ILogger<YouTubeNotificationCheckJob> logger) : IAddonJobHandler
{
    public async Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var byUser = (await StoredAsync(cancellationToken).ConfigureAwait(false)).GroupBy(n => n.UserId).ToList();
        var (asked, deleted, failed) = (0, 0, 0);
        for (var i = 0; i < byUser.Count; i++)
        {
            try
            {
                var (count, gone) = await CheckAsync(byUser[i].Key, byUser[i].ToLookup(n => n.VideoId, n => n.Id, StringComparer.Ordinal), cancellationToken)
                    .ConfigureAwait(false);
                asked += count;
                foreach (var chunk in gone.Chunk(IAddonNotifications.MaxPageSize))
                    deleted += await notifications.DeleteAsync(chunk, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // One user's failure must not keep the others from their check.
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                failed++;
                LogUserFailed(logger, e);
            }
            context.ReportProgress(i + 1, byUser.Count);
        }
        context.SetResult(new JsonObject { ["checked"] = asked, ["deleted"] = deleted, ["failed"] = failed });
    }

    private async Task<List<(Guid Id, Guid UserId, string VideoId)>> StoredAsync(CancellationToken cancellationToken)
    {
        var stored = new List<(Guid, Guid, string)>();
        Guid? after = null;
        do
        {
            var page = await notifications.ListAsync(YouTubeNames.VideoNotification, after, IAddonNotifications.MaxPageSize, cancellationToken).ConfigureAwait(false);
            foreach (var entry in page.Entries)
            {
                if (YouTubeVideoNotification.VideoOf(entry.DedupeKey) is { } videoId)
                    stored.Add((entry.Id, entry.UserId, videoId));
            }
            after = page.NextAfterId;
        }
        while (after is not null);
        return stored;
    }

    private async Task<(int Checked, IReadOnlyList<Guid> Gone)> CheckAsync(Guid userId, ILookup<string, Guid> byVideo, CancellationToken cancellationToken)
    {
        // Video details are cached for all users, so without this check a user without a link would lose rows too.
        if (await links.GetAsync(userId, cancellationToken).ConfigureAwait(false) is not { IsActive: true })
            return (0, []);
        var lookup = await live.VideosAsync(userId, [.. byVideo.Select(g => g.Key)], cancellationToken).ConfigureAwait(false);
        return lookup.Value is { } answer ? (byVideo.Sum(g => g.Count()), [.. answer.Gone.SelectMany(id => byVideo[id])]) : (0, []);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The check of one user's YouTube notifications failed, the other users go on")]
    private static partial void LogUserFailed(ILogger logger, Exception exception);
}
