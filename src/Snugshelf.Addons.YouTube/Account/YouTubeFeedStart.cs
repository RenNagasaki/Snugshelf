using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.YouTube;

/// <summary>Queues the feed job for a user it has work for.</summary>
internal sealed partial class YouTubeFeedStart(IAddonUsers users, ILibraryQuery libraries, IAddonJobScheduler jobs, ILogger<YouTubeFeedStart> logger)
{
    /// <summary>
    /// Queues the job unless one waits or runs; <c>false</c>, and nothing queued, when the user sees no YouTube library. The
    /// caller knows that the user's link is active. A failure is logged only.
    /// </summary>
    public async Task<bool> StartForAsync(Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            if (await users.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is not { } viewer
                || !(await libraries.ListAsync(viewer, cancellationToken).ConfigureAwait(false)).Any(l => l.Type == YouTubeNames.LibraryType))
                return false;
            await jobs.EnqueueIfIdleAsync(YouTubeNames.FeedsJob, cancellationToken).ConfigureAwait(false);
            return true;
        }
#pragma warning disable CA1031 // The caller's work is done; the timer queues the job later.
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not queue the YouTube feed job")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
