using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Sync;

/// <summary>What one library sync run did (tests, log). <c>Skipped</c>: instances deleted or changed between load and write.</summary>
public sealed record ArrLibrarySyncResult(
    int Inserted, int Updated, int Deleted, IReadOnlyList<Guid> InstancesSynced, IReadOnlyList<Guid> InstancesFailed, IReadOnlyList<Guid> InstancesSkipped);

/// <summary>
/// One run of the library sync (timer <c>arr-library-sync</c>, D148). Rows of instances without a request target are
/// deleted; every instance with a target gets one bulk call (<see cref="ArrEntryLoader.LoadResourcesAsync"/>), its held
/// entries (<see cref="ArrLibraryRows"/>) are diffed by entry id in one transaction per instance, and every kept row gets
/// the run's time as <c>SyncedAt</c>. A failing instance keeps its rows. The write is skipped when the instance was deleted
/// or changed (its <c>Version</c>) since the load: an ownership change may have deleted its rows meanwhile.
/// </summary>
public sealed partial class ArrLibrarySync(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrEntryLoader entries,
    TimeProvider time,
    ILogger<ArrLibrarySync> logger) : IDisposable
{
    private readonly SemaphoreSlim _run = new(1, 1);

    public async Task<ArrLibrarySyncResult> RunAsync(CancellationToken cancellationToken)
    {
        await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _run.Release();
        }
    }

    private async Task<ArrLibrarySyncResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        var counts = new Counts();
        HashSet<Guid> targeted;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            targeted = [.. await db.ExternalServiceTargets.AsNoTracking().Select(t => t.ServiceId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false)];
            counts.Deleted += await db.ExternalHoldings
                .Where(e => !db.ExternalServiceTargets.Any(t => t.ServiceId == e.ServiceId))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        var instances = targeted.Count == 0
            ? []
            : (await connections.LoadAsync(null, cancellationToken).ConfigureAwait(false)).Where(i => targeted.Contains(i.Instance.Id)).ToList();

        var (synced, failed, skipped) = (new List<Guid>(), new List<Guid>(), new List<Guid>());
        foreach (var instance in instances)
        {
            var id = instance.Instance.Id;
            IReadOnlyList<ArrHoldingRow> rows;
            try
            {
                var bulk = await entries.LoadResourcesAsync(instance, cancellationToken).ConfigureAwait(false);
                rows = ArrLibraryRows.From(id, bulk, Now());
            }
            catch (ArrApiException e)
            {
                LogInstanceFailed(logger, e, id, e.Code);
                failed.Add(id);
                continue;
            }
            if (await WriteAsync(instance.Instance, rows, counts, cancellationToken).ConfigureAwait(false))
                synced.Add(id);
            else
                skipped.Add(id);
        }
        return new ArrLibrarySyncResult(counts.Inserted, counts.Updated, counts.Deleted, synced, failed, skipped);
    }

    /// <summary>The diff of one instance in one transaction; <c>false</c> when the instance is gone or changed since the load.</summary>
    private async Task<bool> WriteAsync(ExternalService loaded, IReadOnlyList<ArrHoldingRow> rows, Counts counts, CancellationToken cancellationToken)
    {
        var now = Now();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var version = await db.ExternalServices.AsNoTracking().Where(i => i.Id == loaded.Id).Select(i => (long?)i.Version)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (version != loaded.Version)
            {
                LogInstanceChanged(logger, loaded.Id);
                return false;
            }
            var stored = await db.ExternalHoldings.Where(e => e.ServiceId == loaded.Id)
                .ToDictionaryAsync(e => e.ExternalEntryKey, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
            var storedIds = (await db.ExternalHoldingCatalogueIds
                    .Where(c => db.ExternalHoldings.Any(e => e.Id == c.HoldingId && e.ServiceId == loaded.Id))
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(c => c.HoldingId);
            var fresh = rows.ToDictionary(r => r.Holding.ExternalEntryKey, StringComparer.Ordinal);
            var (inserted, updated, deleted) = (0, 0, 0);
            foreach (var (entryKey, row) in stored)
            {
                if (fresh.ContainsKey(entryKey))
                    continue;
                db.ExternalHoldingCatalogueIds.RemoveRange(storedIds[row.Id]);
                db.ExternalHoldings.Remove(row);
                deleted++;
            }
            foreach (var row in rows)
            {
                if (!stored.TryGetValue(row.Holding.ExternalEntryKey, out var existing))
                {
                    row.Holding.SyncedAt = now;
                    db.ExternalHoldings.Add(row.Holding);
                    db.ExternalHoldingCatalogueIds.AddRange(row.CatalogueIds);
                    inserted++;
                    continue;
                }
                var existingIds = storedIds[existing.Id].ToList();
                if (ArrLibraryRows.SameContent(existing, existingIds, row))
                    continue;
                (existing.ContentKind, existing.QualityKey) = (row.Holding.ContentKind, row.Holding.QualityKey);
                (existing.HeldSeasons, existing.SyncedAt) = (row.Holding.HeldSeasons, now);
                RewriteIds(db, existing.Id, existingIds, row.CatalogueIds);
                updated++;
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await db.ExternalHoldings.Where(e => e.ServiceId == loaded.Id && e.SyncedAt != now)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SyncedAt, now), cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            (counts.Inserted, counts.Updated, counts.Deleted) = (counts.Inserted + inserted, counts.Updated + updated, counts.Deleted + deleted);
            return true;
        }
        catch (DbUpdateException)
        {
            if (await ExistsAsync(loaded.Id, cancellationToken).ConfigureAwait(false))
                throw;
            LogInstanceChanged(logger, loaded.Id);
            return false;
        }
    }

    /// <summary>Brings the stored catalogue id rows of a holding to <paramref name="fresh"/>: drops, rekeys and adds per provider.</summary>
    private static void RewriteIds(
        SnugshelfDbContext db, Guid holdingId, IReadOnlyList<ExternalHoldingCatalogueId> stored, IReadOnlyList<ExternalHoldingCatalogueId> fresh)
    {
        foreach (var row in stored)
        {
            if (fresh.FirstOrDefault(f => f.Provider == row.Provider) is { } wanted)
                row.Key = wanted.Key;
            else
                db.ExternalHoldingCatalogueIds.Remove(row);
        }
        foreach (var wanted in fresh.Where(f => stored.All(s => s.Provider != f.Provider)))
            db.ExternalHoldingCatalogueIds.Add(new ExternalHoldingCatalogueId { HoldingId = holdingId, Provider = wanted.Provider, Key = wanted.Key });
    }

    private async Task<bool> ExistsAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ExternalServices.AnyAsync(i => i.Id == instanceId, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _run.Dispose();

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private sealed class Counts
    {
        public int Inserted { get; set; }

        public int Updated { get; set; }

        public int Deleted { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Library sync: *arr instance {InstanceId} did not answer ({Code}), keeping its rows")]
    private static partial void LogInstanceFailed(ILogger logger, Exception exception, Guid instanceId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Library sync: *arr instance {InstanceId} was deleted or changed during the run, its write is skipped")]
    private static partial void LogInstanceChanged(ILogger logger, Guid instanceId);
}

/// <summary>
/// The timer <c>arr-library-sync</c> and <see cref="IArrLibrarySync"/>: first run at once, then every
/// <see cref="ArrLibrarySyncOptions.Interval"/>; webhook events and request target changes ask for a debounced run.
/// </summary>
public sealed class ArrLibrarySyncService(
    IServiceProvider services,
    TimeProvider time,
    IOptions<ArrLibrarySyncOptions> options,
    ILogger<ArrLibrarySyncService> logger)
    : SyncLoopService<ArrLibrarySync, ArrLibrarySyncResult>(services, time,
        new RequestSyncSchedule(time, options.Value.Interval, options.Value.Debounce, options.Value.MaxDelay), options.Value.PollInterval, logger),
    IArrLibrarySync
{
    protected override string Timer => "arr-library-sync";

    protected override Task<ArrLibrarySyncResult> RunAsync(ArrLibrarySync sync, CancellationToken cancellationToken) => sync.RunAsync(cancellationToken);
}

/// <summary>
/// An ownership change of an instance (base URL, settings, D145) deletes its rows in the instance's transaction:
/// they may describe another *arr. The next run rebuilds them; a delete removes them by cascade anyway.
/// </summary>
public sealed class ArrLibraryInstanceChangeParticipant : IExternalServiceChangeParticipant
{
    public IReadOnlyList<string> LockKeys(ExternalServiceChange change) => [];

    public async Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        if (change.AffectsOwnership)
        {
            await db.ExternalHoldings.Where(e => e.ServiceId == change.ServiceId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        return null;
    }
}
