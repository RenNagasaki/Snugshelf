using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.YouTube;

/// <summary>The lock of one user's link, held by link, relink, unlink and the feed run of that user.</summary>
internal sealed class YouTubeAccountLock(AddonLockKey key, IAddonLocks locks, TimeProvider time)
{
    public const int Rank = 100;

    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>Waits at most <see cref="Wait"/>; <c>null</c> = still taken. Dispose the result to release it.</summary>
    public async Task<IAsyncDisposable?> AcquireAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(Wait, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await locks.AcquireAsync([key.Key(userId.ToString("D"))], linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
