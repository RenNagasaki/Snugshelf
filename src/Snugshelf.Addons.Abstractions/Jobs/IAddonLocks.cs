namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>
/// Takes addon locks (host service over the job lock). Only keys built by an <see cref="AddonLockKey"/> of this addon are
/// accepted; anything else is refused with <see cref="ArgumentException"/>.
/// </summary>
public interface IAddonLocks
{
    /// <summary>Waits until every key is free and takes them in rank order; dispose the result to release all.</summary>
    Task<IAsyncDisposable> AcquireAsync(IEnumerable<string> keys, CancellationToken cancellationToken);

    /// <summary>Takes the key at once or returns <c>null</c> when it is held.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken);
}
