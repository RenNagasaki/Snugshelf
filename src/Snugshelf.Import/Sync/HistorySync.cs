using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Data;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;

namespace Snugshelf.Import.Sync;

/// <summary>
/// Inkrementeller Abgleich vor dem Löschen (<see cref="IHistorySync"/>, D21, DELETION_RULES „Parallelbetrieb“): je Quelle mit
/// <c>ParallelMode</c>, die auf eine Bibliothek der Items abgebildet ist. A source whose type is not available now (ADDONS.md
/// 9.2) is <c>Unreachable</c> at once, without a lock and without an <c>ImportRun</c>. Jünger als <c>MaxImportAgeHours</c> → <c>Current</c>
/// ohne Abfrage. Sonst unter dem Lock der Quelle (bis <see cref="ImportRunOptions.SyncLockWait"/>, sonst <c>Busy</c>):
/// Accounts lesen (R-H1), ein zugeordneter Account <c>Unavailable</c> oder fehlend → <c>Unreachable</c>, dann Zustände nur
/// der Quell-Items dieser Items (samt Episoden einer Serie oder Staffel) mit derselben Logik wie der Lauf
/// (<see cref="ImportRecordUpdater"/>), danach laufende Wiedergaben. Schreibt einen <c>ImportRun</c> mit Trigger
/// <c>HistorySync</c>, setzt nie <c>MissingSince</c> und nie <c>HistoryBaselineAt</c>.
/// </summary>
public sealed partial class HistorySync(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IImportSources sources,
    IImportSourceSnapshots snapshots,
    ImportSourceConnections connections,
    ImportRecordUpdater updater,
    IEventBus bus,
    TimeProvider time,
    ImportRunOptions options,
    ILogger<HistorySync> logger) : IHistorySync
{
    private const int Chunk = 500;

    public async Task<IReadOnlyList<HistorySyncResult>> SyncItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var all = new HashSet<Guid>(itemIds);
        var level = itemIds.Select(i => (Guid?)i).ToList();
        for (var depth = 0; depth < 2 && level.Count > 0; depth++)
        {
            var children = new List<Guid?>();
            foreach (var chunk in level.Chunk(Chunk))
            {
                var list = chunk.ToList();
                children.AddRange((await db.Items.AsNoTracking().Where(i => list.Contains(i.ParentId)).Select(i => i.Id)
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).Where(all.Add).Select(i => (Guid?)i));
            }
            level = children;
        }
        var libraryIds = new HashSet<Guid>();
        foreach (var chunk in all.Chunk(Chunk))
        {
            var list = chunk.ToList();
            libraryIds.UnionWith(await db.Items.AsNoTracking().Where(i => list.Contains(i.Id)).Select(i => i.LibraryId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var libraries = libraryIds.ToList();
        var sourceIds = await (from s in db.ImportSources.AsNoTracking()
                               join l in db.ImportSourceLibraries.AsNoTracking() on s.Id equals l.ImportSourceId
                               where s.ParallelMode && s.ArchivedAt == null && libraries.Contains(l.LibraryId)
                               select s.Id).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<HistorySyncResult>();
        if (sourceIds.Count == 0)
            return results;
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        foreach (var sourceId in sourceIds.Order())
            results.Add(await SyncSourceAsync(sourceId, all, snapshot, cancellationToken).ConfigureAwait(false));
        return results;
    }

    private async Task<HistorySyncResult> SyncSourceAsync(Guid sourceId, HashSet<Guid> itemIds, ImportSourceSnapshot snapshot, CancellationToken cancellationToken)
    {
        ImportSourceHandle? handle;
        await using (var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await check.ImportSources.AsNoTracking().Where(s => s.Id == sourceId)
                .Select(s => new { s.Type, s.LastSuccessAt, s.MaxImportAgeHours }).SingleAsync(cancellationToken).ConfigureAwait(false);
            if (!sources.TryGet(state.Type, snapshot, out handle))
            {
                LogTypeUnavailable(logger, sourceId, state.Type);
                return new HistorySyncResult(sourceId, HistorySyncOutcome.Unreachable, []);
            }
            if (state.LastSuccessAt is { } last && last >= time.GetUtcNow() - TimeSpan.FromHours(state.MaxImportAgeHours))
                return new HistorySyncResult(sourceId, HistorySyncOutcome.Current, []);
        }

        IAsyncDisposable held;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            wait.CancelAfter(options.SyncLockWait);
            try
            {
                held = await locks.AcquireAsync(Core.Data.JobLockKeys.ImportSource(sourceId), wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new HistorySyncResult(sourceId, HistorySyncOutcome.Busy, []);
            }
        }
        await using var lockHeld = held;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.SingleAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false);
        var run = new ImportRun
        {
            ImportSourceId = sourceId,
            Trigger = ImportRunTrigger.HistorySync,
            DryRun = false,
            Status = ImportRunStatus.Running,
            StartedAt = time.GetUtcNow(),
        };
        db.ImportRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await ReadAndMergeAsync(db, source, run, itemIds, handle, cancellationToken).ConfigureAwait(false);
            if (result.Outcome != HistorySyncOutcome.Current)
                await FailAsync(db, run).ConfigureAwait(false);
            return result;
        }
        catch (SourceUnavailableException e)
        {
            LogUnreachable(logger, e, sourceId);
            await FailAsync(db, run).ConfigureAwait(false);
            return new HistorySyncResult(sourceId, HistorySyncOutcome.Unreachable, []);
        }
        catch
        {
            await FailAsync(db, run).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<HistorySyncResult> ReadAndMergeAsync(
        SnugshelfDbContext db, ImportSource source, ImportRun run, HashSet<Guid> itemIds, ImportSourceHandle handle, CancellationToken cancellationToken)
    {
        var sourceId = source.Id;
        var unreachable = new HistorySyncResult(sourceId, HistorySyncOutcome.Unreachable, []);
        if (await connections.ResolveAsync(db, source, cancellationToken).ConfigureAwait(false) is not { } connection)
            return unreachable;

        var handler = handle.Source;
        // Accounts zuerst (R-H1), ein zugeordneter Account nicht lesbar → Unreachable (D21).
        var accounts = new List<SourceAccount>();
        await foreach (var account in handler.GetAccountsAsync(connection, cancellationToken).ConfigureAwait(false))
            accounts.Add(account);
        var maps = await db.ImportAccountMaps.AsNoTracking().Where(a => a.ImportSourceId == sourceId && a.UserId != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var mapped = new List<(ImportAccountMap Map, SourceAccount Account)>();
        foreach (var map in maps)
        {
            var account = accounts.FirstOrDefault(a => a.Key == map.SourceAccountKey);
            if (account is null || account.Access == SourceAccountAccess.Unavailable)
                return unreachable;
            mapped.Add((map, account));
        }

        var targets = itemIds.Select(i => (Guid?)i).ToList();
        var rows = new List<ImportSourceItem>();
        foreach (var chunk in targets.Chunk(Chunk))
        {
            var list = chunk.ToList();
            rows.AddRange(await db.ImportSourceItems.AsNoTracking()
                .Where(s => s.ImportSourceId == sourceId && s.Status == ImportMatchStatus.Matched && list.Contains(s.ItemId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var libraryKeys = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == sourceId)
            .Select(l => l.SourceLibraryKey).ToListAsync(cancellationToken).ConfigureAwait(false);
        var outcome = new WriteOutcome();
        var readCounters = new SourceReadCounters();
        if (rows.Count > 0)
        {
            var keys = rows.Select(r => r.SourceItemKey).ToList();
            var states = new Dictionary<string, List<UserStatePlan>>(StringComparer.Ordinal);
            foreach (var (map, account) in mapped)
            {
                await foreach (var state in handler.GetStatesAsync(connection, account, new StateQuery(libraryKeys, SourceItemKeys: keys, Counters: readCounters), cancellationToken).ConfigureAwait(false))
                {
                    if (!states.TryGetValue(state.SourceItemKey, out var list))
                        states[state.SourceItemKey] = list = [];
                    if (list.All(s => s.UserId != map.UserId!.Value))
                        list.Add(new UserStatePlan(map.UserId!.Value, account.Key, state));
                }
            }
            var parts = await PartsAsync(db, rows, cancellationToken).ConfigureAwait(false);
            var known = new KnownPlayKeys();
            foreach (var key in await db.PlayEvents.AsNoTracking().Where(e => e.ImportSourceId == sourceId && e.SourceKey != null)
                .Select(e => new { e.UserId, e.SourceKey }).ToListAsync(cancellationToken).ConfigureAwait(false))
                known.Add(key.UserId, key.SourceKey!);
            var work = rows.Select(r => new SourceItemWork(new SourceItemPlan(r.SourceItemKey, r.Status, r.ItemId, parts.Contains(r.SourceItemKey)),
                states.GetValueOrDefault(r.SourceItemKey) ?? [])).ToList();
            var batchSize = Math.Max(1, options.BatchSize);
            for (var i = 0; i < work.Count; i += batchSize)
                (await updater.WriteAsync(sourceId, work.GetRange(i, Math.Min(batchSize, work.Count - i)), known, false, cancellationToken).ConfigureAwait(false)).MergeInto(outcome);
        }

        // Laufende Wiedergaben, nur auf gematchte Quell-Items der angefragten Items.
        var active = new List<SourceActivityOnItem>();
        if (await handler.GetActiveSessionsAsync(connection, cancellationToken).ConfigureAwait(false) is { Count: > 0 } sessions)
        {
            var activeKeys = sessions.Select(s => s.SourceItemKey).Distinct().ToList();
            var byKey = (await db.ImportSourceItems.AsNoTracking()
                .Where(s => s.ImportSourceId == sourceId && s.Status == ImportMatchStatus.Matched && activeKeys.Contains(s.SourceItemKey))
                .Select(s => new { s.SourceItemKey, s.ItemId }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(s => s.SourceItemKey, s => s.ItemId!.Value, StringComparer.Ordinal);
            foreach (var session in sessions)
            {
                if (byKey.TryGetValue(session.SourceItemKey, out var itemId) && itemIds.Contains(itemId))
                    active.Add(new SourceActivityOnItem(itemId, maps.FirstOrDefault(m => m.SourceAccountKey == session.AccountKey)?.UserId));
            }
        }

        var users = mapped.Select(m =>
        {
            var c = outcome.Users.GetValueOrDefault(m.Map.UserId!.Value) ?? new UserCounters();
            return new ImportRunUserReport(m.Map.SourceAccountKey, m.Map.UserId!.Value, c.Imported, c.Unchanged, c.Unmatched, c.Conflicts, c.Plays, c.ParkedPlays);
        }).ToList();
        var tracked = await db.ImportRuns.SingleAsync(r => r.Id == run.Id, cancellationToken).ConfigureAwait(false);
        tracked.Status = ImportRunStatus.Succeeded;
        tracked.FinishedAt = time.GetUtcNow();
        tracked.Report = ImportRunReports.Write(new ImportRunReport(users, [], [], false, false, outcome.SourceResetSuspected,
            readCounters.PlaysWithoutSourceItem, 0, [], [], false, ImportRunReports.AccountNames(accounts)));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (user, items) in outcome.StateItems)
            bus.Publish(new ItemStateChangedEvent(user, [.. items]));
        return new HistorySyncResult(sourceId, HistorySyncOutcome.Current, active);
    }

    /// <summary>Doppelfolgen (D97) unter den gespeicherten Quell-Items, wie im Lauf über die Nummern der Episoden-Items.</summary>
    private static async Task<IReadOnlySet<string>> PartsAsync(SnugshelfDbContext db, List<ImportSourceItem> rows, CancellationToken cancellationToken)
    {
        var episodes = rows.Where(r => r.Kind == ImportItemKind.Episode).ToList();
        if (episodes.Count < 2)
            return new HashSet<string>();
        var ids = episodes.Select(r => r.ItemId!.Value).Distinct().ToList();
        var numbers = (await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.ParentIndexNumber, i.IndexNumber })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(i => i.Id);
        return PartEpisodeRule.Parts(episodes.Select(r =>
        {
            var own = PartEpisodeRule.NumbersOf(r.SourceExternalIds);
            var item = numbers.GetValueOrDefault(r.ItemId!.Value);
            var byNumbers = own is { } o && item is not null && item.ParentIndexNumber == o.Season && item.IndexNumber == o.Episode;
            return new PartCandidate(r.SourceItemKey, r.SourceLibraryKey, r.ItemId!.Value, byNumbers, own?.Episode);
        }));
    }

    private async Task FailAsync(SnugshelfDbContext db, ImportRun run)
    {
        var now = time.GetUtcNow();
        await db.ImportRuns.Where(r => r.Id == run.Id && r.Status == ImportRunStatus.Running)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ImportRunStatus.Failed).SetProperty(r => r.FinishedAt, now), CancellationToken.None)
            .ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "History sync: import source {SourceId} is not reachable")]
    private static partial void LogUnreachable(ILogger logger, Exception exception, Guid sourceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "History sync: the type {Type} of import source {SourceId} is not available, the source counts as unreachable")]
    private static partial void LogTypeUnavailable(ILogger logger, Guid sourceId, string type);
}
