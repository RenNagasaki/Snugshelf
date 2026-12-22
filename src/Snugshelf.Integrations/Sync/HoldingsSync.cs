using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Requests;

namespace Snugshelf.Integrations.Sync;

/// <summary>What one holdings sync run did (tests, log). <c>Skipped</c>: services deleted or changed between load and write.</summary>
public sealed record HoldingsSyncResult(
    int Inserted, int Updated, int Deleted, IReadOnlyList<Guid> InstancesSynced, IReadOnlyList<Guid> InstancesFailed, IReadOnlyList<Guid> InstancesSkipped);

/// <summary>
/// One run of the holdings sync (timer <c>arr-library-sync</c>, D148, decision 7). Rows of services without a request
/// target are deleted; every service of an active request backend (<see cref="RequestBackendStates"/>) with a target gets
/// one <see cref="IRequestBackend.ListHoldingsAsync"/> call, its holdings (<see cref="Normalize"/>) are diffed by entry key
/// in one transaction per service, and every kept row gets the run's time as <c>SyncedAt</c>. A failing service keeps its
/// rows; an inactive one is not asked and keeps them too (they are ignored on read). The write is skipped when the service
/// was deleted or changed (its <c>Version</c>) since the load: an ownership change may have deleted its rows meanwhile.
/// </summary>
public sealed partial class HoldingsSync(
    IDbContextFactory<SnugshelfDbContext> contexts,
    RequestBackendStates backends,
    TimeProvider time,
    ILogger<HoldingsSync> logger) : IDisposable
{
    private readonly SemaphoreSlim _run = new(1, 1);

    public async Task<HoldingsSyncResult> RunAsync(CancellationToken cancellationToken)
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

    /// <summary>
    /// The holdings of one answer as the sync stores them: ordered by entry key (ordinal, the contract leaves the order
    /// open), the first of a repeated entry key, held seasons ascending without repeats.
    /// </summary>
    public static IReadOnlyList<RequestHolding> Normalize(IEnumerable<RequestHolding> holdings)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        return
        [
            .. holdings.GroupBy(h => h.EntryKey, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(h => h.EntryKey, StringComparer.Ordinal)
                .Select(h => h with { HeldSeasons = h.HeldSeasons is null ? null : [.. h.HeldSeasons.Distinct().Order()] }),
        ];
    }

    /// <summary>
    /// Whether a stored holding and its catalogue ids already say what <paramref name="fresh"/> says (everything except id
    /// and time); <paramref name="fresh"/> as <see cref="Normalize"/> gives it.
    /// </summary>
    public static bool SameContent(ExternalHolding stored, IReadOnlyCollection<ExternalHoldingCatalogueId> storedIds, RequestHolding fresh)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(storedIds);
        ArgumentNullException.ThrowIfNull(fresh);
        return stored.ContentKind == fresh.ContentKind
            && stored.QualityKey == fresh.QualityKey
            && (stored.HeldSeasons ?? []).SequenceEqual(fresh.HeldSeasons ?? [])
            && (stored.HeldSeasons is null) == (fresh.HeldSeasons is null)
            && storedIds.Count == fresh.CatalogueIds.Count
            && fresh.CatalogueIds.All(c => storedIds.Any(s => s.Provider == c.Key && s.Key == c.Value));
    }

    private async Task<HoldingsSyncResult> RunOnceAsync(CancellationToken cancellationToken)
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
        var services = targeted.Count == 0
            ? []
            : (await backends.TakeStateAsync(cancellationToken).ConfigureAwait(false)).Backends
                .SelectMany(b => b.Services.Values.Where(s => targeted.Contains(s.Id)).OrderBy(s => s.Id).Select(s => (b.Backend, Service: s)))
                .ToList();

        var (synced, failed, skipped) = (new List<Guid>(), new List<Guid>(), new List<Guid>());
        foreach (var (backend, service) in services)
        {
            var answer = await backend.ListHoldingsAsync(service, cancellationToken).ConfigureAwait(false);
            if (!answer.IsOk)
            {
                LogServiceFailed(logger, service.Id, answer.Code);
                failed.Add(service.Id);
                continue;
            }
            if (await WriteAsync(service, Normalize(answer.Value!), counts, cancellationToken).ConfigureAwait(false))
                synced.Add(service.Id);
            else
                skipped.Add(service.Id);
        }
        return new HoldingsSyncResult(counts.Inserted, counts.Updated, counts.Deleted, synced, failed, skipped);
    }

    /// <summary>The diff of one service in one transaction; <c>false</c> when the service is gone or changed since the load.</summary>
    private async Task<bool> WriteAsync(ServiceRecord loaded, IReadOnlyList<RequestHolding> holdings, Counts counts, CancellationToken cancellationToken)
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
                LogServiceChanged(logger, loaded.Id);
                return false;
            }
            var stored = await db.ExternalHoldings.Where(e => e.ServiceId == loaded.Id)
                .ToDictionaryAsync(e => e.ExternalEntryKey, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
            var storedIds = (await db.ExternalHoldingCatalogueIds
                    .Where(c => db.ExternalHoldings.Any(e => e.Id == c.HoldingId && e.ServiceId == loaded.Id))
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(c => c.HoldingId);
            var fresh = holdings.Select(h => h.EntryKey).ToHashSet(StringComparer.Ordinal);
            var (inserted, updated, deleted) = (0, 0, 0);
            foreach (var (entryKey, row) in stored)
            {
                if (fresh.Contains(entryKey))
                    continue;
                db.ExternalHoldingCatalogueIds.RemoveRange(storedIds[row.Id]);
                db.ExternalHoldings.Remove(row);
                deleted++;
            }
            foreach (var holding in holdings)
            {
                if (!stored.TryGetValue(holding.EntryKey, out var existing))
                {
                    var row = new ExternalHolding
                    {
                        ServiceId = loaded.Id,
                        ExternalEntryKey = holding.EntryKey,
                        ContentKind = holding.ContentKind,
                        QualityKey = holding.QualityKey,
                        HeldSeasons = holding.HeldSeasons?.ToList(),
                        SyncedAt = now,
                    };
                    db.ExternalHoldings.Add(row);
                    db.ExternalHoldingCatalogueIds.AddRange(IdsOf(row.Id, holding));
                    inserted++;
                    continue;
                }
                var existingIds = storedIds[existing.Id].ToList();
                if (SameContent(existing, existingIds, holding))
                    continue;
                (existing.ContentKind, existing.QualityKey) = (holding.ContentKind, holding.QualityKey);
                (existing.HeldSeasons, existing.SyncedAt) = (holding.HeldSeasons?.ToList(), now);
                RewriteIds(db, existing.Id, existingIds, IdsOf(existing.Id, holding));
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
            LogServiceChanged(logger, loaded.Id);
            return false;
        }
    }

    /// <summary>The catalogue id rows of a holding, in provider order (ordinal).</summary>
    private static List<ExternalHoldingCatalogueId> IdsOf(Guid holdingId, RequestHolding holding) =>
    [
        .. holding.CatalogueIds.OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new ExternalHoldingCatalogueId { HoldingId = holdingId, Provider = c.Key, Key = c.Value }),
    ];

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

    private async Task<bool> ExistsAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ExternalServices.AnyAsync(i => i.Id == serviceId, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _run.Dispose();

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private sealed class Counts
    {
        public int Inserted { get; set; }

        public int Updated { get; set; }

        public int Deleted { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Holdings sync: service {ServiceId} did not answer ({Code}), keeping its rows")]
    private static partial void LogServiceFailed(ILogger logger, Guid serviceId, string? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holdings sync: service {ServiceId} was deleted or changed during the run, its write is skipped")]
    private static partial void LogServiceChanged(ILogger logger, Guid serviceId);
}

/// <summary>
/// The timer <c>arr-library-sync</c> and <see cref="IHoldingsSync"/>: first run at once, then every
/// <see cref="ArrLibrarySyncOptions.Interval"/>; <c>HoldingsChanged</c> events and request target changes ask for a debounced run.
/// </summary>
public sealed class HoldingsSyncService(
    IServiceProvider services,
    TimeProvider time,
    IOptions<ArrLibrarySyncOptions> options,
    ILogger<HoldingsSyncService> logger)
    : SyncLoopService<HoldingsSync, HoldingsSyncResult>(services, time,
        new RequestSyncSchedule(time, options.Value.Interval, options.Value.Debounce, options.Value.MaxDelay), options.Value.PollInterval, logger),
    IHoldingsSync
{
    protected override string Timer => "arr-library-sync";

    protected override Task<HoldingsSyncResult> RunAsync(HoldingsSync sync, CancellationToken cancellationToken) => sync.RunAsync(cancellationToken);
}

/// <summary>
/// An ownership change of a request backend service (base URL, settings, D145) deletes its holdings in the change's
/// transaction: they may describe another service. The next run rebuilds them; a delete removes them by cascade anyway. A
/// service without the point <c>request-backend</c> holds nothing and reaches nothing here.
/// </summary>
public sealed class HoldingsChangeParticipant : IExternalServiceChangeParticipant
{
    public IReadOnlyList<string> LockKeys(ExternalServiceChange change) => [];

    public async Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        if (change.AffectsOwnership && change.HasPoint(ServicePoints.RequestBackend))
        {
            await db.ExternalHoldings.Where(e => e.ServiceId == change.ServiceId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        return null;
    }
}
