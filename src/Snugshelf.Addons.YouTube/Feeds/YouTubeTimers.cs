using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.YouTube;

/// <summary>Timer <c>feeds</c>: queues the feed job when a user with an active link sees a YouTube library.</summary>
internal sealed class YouTubeFeedsTimer(YouTubeLinkStore links, YouTubeFeedStart feeds) : IAddonTimer
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Guid? after = null;
        do
        {
            var page = await links.ListAsync(after, cancellationToken).ConfigureAwait(false);
            foreach (var (userId, link) in page.Links)
            {
                if (link is { IsActive: true } && await feeds.StartForAsync(userId, cancellationToken).ConfigureAwait(false))
                    return;
            }
            after = page.NextAfterUserId;
        }
        while (after is not null);
    }
}

/// <summary>Timer <c>notification-check</c>: queues the check for notifications of vanished videos.</summary>
internal sealed class YouTubeNotificationCheckTimer(IAddonJobScheduler jobs) : IAddonTimer
{
    public Task RunAsync(CancellationToken cancellationToken) => jobs.EnqueueIfIdleAsync(YouTubeNames.NotificationCheckJob, cancellationToken);
}
