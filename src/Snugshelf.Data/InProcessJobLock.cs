using System.Collections.Concurrent;
using Snugshelf.Core.Data;

namespace Snugshelf.Data;

/// <summary>
/// <see cref="IJobLock"/> für beide Provider: ein <see cref="SemaphoreSlim"/> je Schlüssel (DATABASE.md). Keine Advisory
/// Locks, die am Verbindungspool hingen. Reicht, weil D26 nur eine Instanz zulässt. Freie Semaphoren bleiben im
/// Wörterbuch, die Schlüssel sind wenige (je Bibliothek, Quelle und Zweck einer).
/// Addon keys (<c>addon:&lt;rank&gt;:&lt;addonId&gt;:&lt;name&gt;[:&lt;suffix&gt;]</c>) only when <see cref="IAddonLockCatalog"/>
/// registered that name with that rank.
/// </summary>
public sealed class InProcessJobLock(IAddonLockCatalog addonLocks) : IJobLock
{
    /// <summary>Without addons: CLI commands and tests.</summary>
    public InProcessJobLock()
        : this(EmptyAddonLockCatalog.Instance)
    {
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public async Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken)
    {
        var semaphore = Get(key);
        return await semaphore.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false) ? new Releaser(semaphore) : null;
    }

    public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
    {
        var semaphore = Get(key);
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(semaphore);
    }

    private SemaphoreSlim Get(string key)
    {
        // Nur Schlüssel aus dem Katalog (D60): wirft sonst, damit kein Lock ohne Rang an der Reihenfolge vorbeiläuft.
        _ = JobLockKeys.Rank(key);
        if (JobLockKeys.TryParseAddon(key, out var rank, out var addonId, out var name) && !addonLocks.IsRegistered(addonId, name, rank))
            throw new ArgumentException($"Addon lock '{name}' of '{addonId}' with rank {rank} is not registered.", nameof(key));
        return _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                semaphore.Release();
            return ValueTask.CompletedTask;
        }
    }
}
