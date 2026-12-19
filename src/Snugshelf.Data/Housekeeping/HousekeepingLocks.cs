using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;

namespace Snugshelf.Data.Housekeeping;

/// <summary>
/// Locks der <c>housekeeping</c>-Schritte, die Tabellen laufender Jobs berühren (D66 Punkt 2). Ein Schritt hält sie nur
/// während seines Aufrufs, nicht bis zum Commit des Hosts: Er löscht deshalb unter dem Lock per <c>ExecuteDeleteAsync</c>
/// (D66 Punkt 11). Belegt → <see cref="HousekeepingStepSkippedException"/>, der Schritt setzt in dieser Nacht aus.
/// </summary>
public static class HousekeepingLocks
{
    /// <summary>
    /// <c>scan:{lib}</c> aller Bibliotheken über <c>AcquireAllAsync</c>, höchstens <paramref name="wait"/> lang (Stammzeilen).
    /// Die eigene Wartezeit endet mit <see cref="HousekeepingStepSkippedException"/>, nicht mit einem Abbruch des Jobs.
    /// </summary>
    public static async Task<IAsyncDisposable> AcquireAllScansAsync(SnugshelfDbContext db, IJobLock locks, TimeSpan wait, CancellationToken cancellationToken)
    {
        var keys = await ScanKeysAsync(db, cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(wait);
        try
        {
            return await locks.AcquireAllAsync(keys, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HousekeepingStepSkippedException($"A library is being scanned, refreshed or purged (no scan lock within {wait.TotalSeconds:0.#} s).");
        }
    }

    /// <summary>
    /// <c>scan:{lib}</c> je Bibliothek per <c>TryAcquireAsync</c> in globaler Reihenfolge (Grabsteine). Ist einer belegt,
    /// sind die schon geholten wieder frei und der Schritt setzt aus.
    /// </summary>
    public static async Task<IAsyncDisposable> TryAcquireEachScanAsync(SnugshelfDbContext db, IJobLock locks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locks);
        var keys = await ScanKeysAsync(db, cancellationToken).ConfigureAwait(false);
        var held = new Held();
        try
        {
            foreach (var key in keys)
            {
                var one = await locks.TryAcquireAsync(key, cancellationToken).ConfigureAwait(false)
                    ?? throw new HousekeepingStepSkippedException($"Lock {key} is held by a running job.");
                held.Add(one);
            }
        }
        catch
        {
            await held.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return held;
    }

    private static async Task<List<string>> ScanKeysAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var libraries = await db.Libraries.AsNoTracking().Select(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var keys = libraries.Select(JobLockKeys.Scan).ToList();
        keys.Sort(JobLockKeys.Compare);
        return keys;
    }

    private sealed class Held : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _held = [];

        public void Add(IAsyncDisposable one) => _held.Add(one);

        public async ValueTask DisposeAsync()
        {
            for (var i = _held.Count - 1; i >= 0; i--)
                await _held[i].DisposeAsync().ConfigureAwait(false);
            _held.Clear();
        }
    }
}
