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
            targeted = [.. await db.ArrRequestTargets.AsNoTracking().Select(t => t.ArrInstanceId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false)];
            counts.Deleted += await db.ArrLibraryEntries
                .Where(e => !db.ArrRequestTargets.Any(t => t.ArrInstanceId == e.ArrInstanceId))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        var instances = targeted.Count == 0
            ? []
            : (await connections.LoadAsync(null, cancellationToken).ConfigureAwait(false)).Where(i => targeted.Contains(i.Instance.Id)).ToList();

        var (synced, failed, skipped) = (new List<Guid>(), new List<Guid>(), new List<Guid>());
        foreach (var instance in instances)
        {
            var id = instance.Instance.Id;
            IReadOnlyList<ArrLibraryEntry> rows;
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
    private async Task<bool> WriteAsync(ArrInstance loaded, IReadOnlyList<ArrLibraryEntry> rows, Counts counts, CancellationToken cancellationToken)
    {
        var now = Now();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var version = await db.ArrInstances.AsNoTracking().Where(i => i.Id == loaded.Id).Select(i => (long?)i.Version)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (version != loaded.Version)
            {
                LogInstanceChanged(logger, loaded.Id);
                return false;
            }
            var stored = await db.ArrLibraryEntries.Where(e => e.ArrInstanceId == loaded.Id)
                .ToDictionaryAsync(e => e.EntryId, cancellationToken).ConfigureAwait(false);
            var fresh = rows.ToDictionary(r => r.EntryId);
            var (inserted, updated, deleted) = (0, 0, 0);
            foreach (var (entryId, row) in stored)
            {
                if (fresh.ContainsKey(entryId))
                    continue;
                db.ArrLibraryEntries.Remove(row);
                deleted++;
            }
            foreach (var row in rows)
            {
                if (!stored.TryGetValue(row.EntryId, out var existing))
                {
                    row.SyncedAt = now;
                    db.ArrLibraryEntries.Add(row);
                    inserted++;
                    continue;
                }
                if (ArrLibraryRows.SameContent(existing, row))
                    continue;
                (existing.Kind, existing.TmdbId, existing.TvdbId) = (row.Kind, row.TmdbId, row.TvdbId);
                (existing.QualityProfileId, existing.HeldSeasons, existing.SyncedAt) = (row.QualityProfileId, row.HeldSeasons, now);
                updated++;
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await db.ArrLibraryEntries.Where(e => e.ArrInstanceId == loaded.Id && e.SyncedAt != now)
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

    private async Task<bool> ExistsAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ArrInstances.AnyAsync(i => i.Id == instanceId, cancellationToken).ConfigureAwait(false);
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
/// An ownership change of an instance (base URL, path mappings, D145) deletes its rows in the instance's transaction:
/// they may describe another *arr. The next run rebuilds them; a delete removes them by cascade anyway.
/// </summary>
public sealed class ArrLibraryInstanceChangeParticipant : IArrInstanceChangeParticipant
{
    public IReadOnlyList<string> LockKeys(ArrInstanceChange change) => [];

    public async Task<string?> ApplyAsync(SnugshelfDbContext db, ArrInstanceChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        if (change.AffectsOwnership)
        {
            await db.ArrLibraryEntries.Where(e => e.ArrInstanceId == change.InstanceId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        return null;
    }
}
