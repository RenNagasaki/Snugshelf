using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Registries;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Job <c>import-run</c> (Ziel = <c>ImportSource</c>, IMPORT „Ablauf“, D13, D19, D21, D28, D31, D47, D90 bis D97). Ablauf:
/// <c>ImportRun</c> anlegen, auf <c>backup</c> warten (D57), ohne Lock auf die Scans der zugeordneten Bibliotheken warten
/// (<c>Import:ScanWaitHours</c>, Prüfung alle <see cref="ImportRunOptions.ScanPollInterval"/>), dann <c>import-source:{id}</c>
/// holen und die Scan-Bedingung erneut prüfen. Unter dem Lock: Instanz prüfen, alles lesen (Bibliotheken, Accounts, Zustände),
/// jedes gelesene Quell-Item einmal matchen, <c>AddedAt</c> übernehmen, in Batches schreiben (<see cref="ImportRecordUpdater"/>),
/// <c>MissingSince</c> (D91), <c>HistoryBaselineAt</c>, Bericht. Der wartende Lauf belegt einen der Job-Plätze. Kein
/// Abbrechen (D94), ein unterbrochener Lauf endet <c>Failed</c> (beim Start über <see cref="ImportRunRecovery"/>).
/// </summary>
public sealed partial class ImportRunJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IServiceProvider services,
    IJobLock locks,
    IImportSources sources,
    IImportSourceSnapshots snapshots,
    IImportSourceRegistry registry,
    ImportSourceConnections connections,
    ISourceInstanceGuard instanceGuard,
    ImportRecordUpdater updater,
    IAdminNotices notices,
    IEventBus bus,
    TimeProvider time,
    ImportRunOptions options,
    WatchlistApplier watchlists,
    SelfImportSessions sessions,
    PlaylistImporter playlists,
    ILogger<ImportRunJob> logger) : IJobHandler
{
    /// <summary>Weg in <c>Detail.via</c> des Audits <c>HistoryBaselineSet</c>.</summary>
    public const string BaselineViaRun = "run";

    public string Kind => JobKinds.ImportRun;

    private const int Chunk = 500;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<ImportRunJobParameters>();
        if (parameters.Self is { } self)
        {
            await RunSelfAsync(context, self, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (context.TargetType != JobTargetTypes.ImportSource || context.TargetId is not { } sourceId)
            throw new JobFailedException(ImportErrors.SourceNotFound, "import-run needs an import source.");

        Guid runId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await db.ImportSources.AnyAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false))
                throw new JobFailedException(ImportErrors.SourceNotFound);
            var run = new ImportRun
            {
                ImportSourceId = sourceId,
                JobId = context.JobId,
                Trigger = parameters.Trigger,
                DryRun = parameters.DryRun,
                Status = ImportRunStatus.Running,
                StartedAt = time.GetUtcNow(),
            };
            db.ImportRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            runId = run.Id;
        }

        var progress = new Progress(context, bus, sourceId, runId);
        try
        {
            var result = await ExecuteAsync(sourceId, runId, parameters, progress, cancellationToken).ConfigureAwait(false);
            context.SetResult(result);
            LogFinished(logger, sourceId, runId, parameters.DryRun, result.GetValueOrDefault("import.items"), result.GetValueOrDefault("import.unmatched"));
        }
        catch (Exception e)
        {
            await FinishFailedAsync(runId, sourceId, parameters.DryRun).ConfigureAwait(false);
            progress.Report(ImportProgressPhases.Failed, 1, new Dictionary<string, long>());
            if (e is SourceUnavailableException unavailable)
                throw new JobFailedException(unavailable.Code, unavailable.Message);
            throw;
        }
    }

    private async Task<Dictionary<string, long>> ExecuteAsync(
        Guid sourceId, Guid runId, ImportRunJobParameters parameters, Progress progress, CancellationToken cancellationToken, SelfScope? self = null)
    {
        var settings = services.GetRequiredService<SnugshelfSettings>();
        var dryRun = parameters.DryRun;
        var handle = await AvailableHandleAsync(sourceId, cancellationToken).ConfigureAwait(false);

        // D57: ein laufendes Backup abwarten, den Lock nur zum Warten holen.
        await (await locks.AcquireAsync(JobLockKeys.Backup, cancellationToken).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);

        var deadline = time.GetUtcNow() + TimeSpan.FromHours(settings.Import.ScanWaitHours);
        progress.Report(ImportProgressPhases.Waiting, 0, new Dictionary<string, long>());
        await using var held = await AcquireAfterScansAsync(sourceId, deadline, cancellationToken).ConfigureAwait(false);

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.SingleAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false);
        if (source.ArchivedAt is not null)
            throw new JobFailedException(ImportErrors.SourceArchived);
        var handler = handle.Source;
        var connection = await connections.ResolveAsync(db, source, cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(ImportErrors.SourceUnreachable, "The connection of the import source cannot be read.");

        // Vorab: Instanz prüfen (D46), Abweichung → Failed + Hinweis, nichts geschrieben.
        var info = await handler.TestAsync(connection, cancellationToken).ConfigureAwait(false);
        if (await instanceGuard.CheckExistingAsync(db, source, info.SourceInstanceKey, false, cancellationToken).ConfigureAwait(false) != SourceInstanceCheck.Ok)
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, ImportErrors.SourceInstanceMismatch, sourceId.ToString(),
                $"Import source '{source.Name}' now answers as another server instance; the run was stopped. Confirm the new instance in the source settings.",
                CancellationToken.None).ConfigureAwait(false);
            throw new JobFailedException(ImportErrors.SourceInstanceMismatch);
        }
        if (self is not null && info.SourceInstanceKey != self.MachineIdentifier)
            throw new JobFailedException(SelfImportErrors.ServerNotConfigured, "The chosen server is no longer this import source.");
        var platform = info.Platform;
        if (source.Platform != platform)
        {
            source.Platform = platform;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var mappedLibraries = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == sourceId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var libraryIds = mappedLibraries.Select(l => l.LibraryId).Distinct().ToList();
        var librarySettings = (await db.Libraries.AsNoTracking().Where(l => libraryIds.Contains(l.Id)).Select(l => new { l.Id, l.Settings })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(l => l.Id, l => ParseObject(l.Settings));
        var mappings = SourcePaths.NormalizeMappings(ReadMappings(source.PathMappings), platform);
        var accountMaps = self is null
            ? await db.ImportAccountMaps.AsNoTracking().Where(a => a.ImportSourceId == sourceId && a.UserId != null)
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : await SelfMapAsync(db, sourceId, self, cancellationToken).ConfigureAwait(false);

        // Lesen (Review M-2): Bibliotheksabfrage jeder zugeordneten Bibliothek, Accounts, Zustände je Account mit eigenen Zählern.
        progress.Report(ImportProgressPhases.Read, 0.05, new Dictionary<string, long>());
        var fullRead = true;
        var read = new List<(ImportSourceLibrary Mapping, SourceItem Item)>();
        var readLibraries = new List<string>();
        foreach (var mapping in mappedLibraries.OrderBy(m => m.SourceLibraryKey, StringComparer.Ordinal))
        {
            var library = info.Libraries.FirstOrDefault(l => l.Key == mapping.SourceLibraryKey);
            if (library is null)
            {
                fullRead = false;
                continue;
            }
            readLibraries.Add(library.Key);
            var libraryItems = new List<SourceItem>();
            await foreach (var item in handler.GetItemsAsync(connection, library, cancellationToken).ConfigureAwait(false))
            {
                if (item.LibraryKey == library.Key)
                    libraryItems.Add(item);
            }
            read.AddRange(SourceItemDuplicates.Merge(libraryItems).Select(item => (mapping, item)));
        }

        var accounts = new List<SourceAccount>();
        await foreach (var account in handler.GetAccountsAsync(connection, cancellationToken).ConfigureAwait(false))
            accounts.Add(account);
        var unavailable = new List<string>();
        var historyOnly = new List<string>();
        var counters = new List<SourceReadCounters>();
        var states = new Dictionary<string, List<UserStatePlan>>(StringComparer.Ordinal);
        var readAccounts = new List<ImportAccountMap>();
        foreach (var map in accountMaps.OrderBy(a => a.SourceAccountKey, StringComparer.Ordinal))
        {
            var account = accounts.FirstOrDefault(a => a.Key == map.SourceAccountKey);
            if (account is null && self is not null)
                throw new JobFailedException(SelfImportErrors.AccountNotOnServer, "The server does not list the signed-in account.");
            if (self is not null)
                await StoreSelfMapAsync(db, sourceId, self, cancellationToken).ConfigureAwait(false);
            if (account is null)
            {
                unavailable.Add(map.SourceAccountKey);
                continue;
            }
            if (account.Access == SourceAccountAccess.Unavailable)
                unavailable.Add(account.Key);
            else if (account.Access == SourceAccountAccess.HistoryOnly)
                historyOnly.Add(account.Key);
            readAccounts.Add(map);
            var accountCounters = new SourceReadCounters();
            counters.Add(accountCounters);
            await foreach (var sourceState in handler.GetStatesAsync(connection, account, new StateQuery(readLibraries, Counters: accountCounters), cancellationToken).ConfigureAwait(false))
            {
                if ((self is null ? sourceState : self.Filter(sourceState)) is not { } state)
                    continue;
                if (!states.TryGetValue(state.SourceItemKey, out var list))
                    states[state.SourceItemKey] = list = [];
                if (list.All(s => s.UserId != map.UserId!.Value))
                    list.Add(new UserStatePlan(map.UserId!.Value, account.Key, state));
            }
        }

        // Match: jedes gelesene Quell-Item einmal je Lauf.
        progress.Report(ImportProgressPhases.Match, 0.2, new Dictionary<string, long> { ["import.items"] = read.Count });
        var stored = (await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == sourceId)
            .Select(s => new { s.SourceItemKey, s.Status, s.ItemId, s.MatchedBy, s.IdentityHash })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.SourceItemKey, StringComparer.Ordinal);
        var matcher = services.GetRequiredService<IImportMatcher>();
        var decided = new List<(ImportSourceLibrary Mapping, SourceItem Item, SourceSnapshot Snapshot, string Hash, MatchOutcome Outcome)>();
        foreach (var (mapping, item) in read)
        {
            var snapshot = SourceSnapshot.From(item, platform);
            var hash = snapshot.IdentityHash();
            MatchOutcome outcome;
            if (stored.TryGetValue(item.Key, out var row) && (row.MatchedBy == ImportMatchedBy.Manual
                || (row.Status == ImportMatchStatus.Matched && row.IdentityHash == hash)))
            {
                // Manuell (D49) oder unverändert gematcht: gespeichertes Ergebnis.
                outcome = new MatchOutcome(row.Status, row.ItemId, [], null);
            }
            else
            {
                var scope = new MatchScope(mapping.LibraryId, EpisodeOrderingRules.FileNumberingOf(librarySettings.GetValueOrDefault(mapping.LibraryId)), mappings, platform);
                outcome = await matcher.MatchAsync(db, snapshot, scope, cancellationToken).ConfigureAwait(false);
            }
            decided.Add((mapping, item, snapshot, hash, outcome));
        }

        // Doppelfolgen (D97): Haupt-Quell-Item über die Nummern, sonst kleinste Episodennummer.
        var episodeItems = decided.Where(d => d.Item.Kind == ImportItemKind.Episode && d.Outcome.Status == ImportMatchStatus.Matched)
            .Select(d => d.Outcome.ItemId!.Value).Distinct().ToList();
        var numbers = await EpisodeNumbersAsync(db, episodeItems, cancellationToken).ConfigureAwait(false);
        var parts = PartEpisodeRule.Parts(decided
            .Where(d => d.Item.Kind == ImportItemKind.Episode && d.Outcome.Status == ImportMatchStatus.Matched)
            .Select(d => new PartCandidate(d.Item.Key, d.Item.LibraryKey, d.Outcome.ItemId!.Value,
                d.Item.Episode is { } e && numbers.TryGetValue(d.Outcome.ItemId!.Value, out var n) && n == (e.Season, e.Episode),
                d.Item.Episode?.Episode)));

        // Bericht je Bibliothek und Liste der Ungematchten.
        var libraryReports = new List<ImportRunLibraryReport>();
        foreach (var mapping in mappedLibraries.OrderBy(m => m.SourceLibraryKey, StringComparer.Ordinal))
        {
            var mine = decided.Where(d => d.Mapping.SourceLibraryKey == mapping.SourceLibraryKey).ToList();
            var unmatchedCount = mine.LongCount(d => d.Outcome.Status == ImportMatchStatus.Unmatched);
            var conflictCount = mine.LongCount(d => d.Outcome.Status == ImportMatchStatus.Conflict);
            libraryReports.Add(new ImportRunLibraryReport(mapping.SourceLibraryKey, mapping.LibraryId, mine.Count, unmatchedCount, conflictCount,
                mine.Count == 0 ? 0 : (double)(unmatchedCount + conflictCount) / mine.Count,
                info.Libraries.FirstOrDefault(l => l.Key == mapping.SourceLibraryKey)?.Name));
        }
        var unmatchedItems = decided.Where(d => d.Outcome.Status != ImportMatchStatus.Matched)
            .Select(d => new ImportRunUnmatchedItem(d.Item.Key, d.Item.LibraryKey, d.Item.Kind, d.Item.Title, d.Item.Year, d.Outcome.Status,
                d.Outcome.Candidates, ImportRunReports.ReasonOf(d.Outcome.Status, d.Outcome.Candidates.Count)))
            .ToList();

        // AddedAt für jedes gematchte Item (D92), auch ohne Zustand. Der DryRun zählt nur.
        var addedAtChanged = await ApplyAddedAtAsync(db, decided.Where(d => self is null && d.Outcome.Status == ImportMatchStatus.Matched && d.Item.AddedAt is not null)
            .Select(d => (d.Outcome.ItemId!.Value, d.Item.AddedAt!.Value, d.Item.AddedAtReliable)).ToList(), dryRun, cancellationToken).ConfigureAwait(false);

        // Schreiben in Batches (DryRun: dieselben Schritte, zurückgerollt).
        var known = new KnownPlayKeys();
        foreach (var key in await db.PlayEvents.AsNoTracking().Where(e => e.ImportSourceId == sourceId && e.SourceKey != null)
            .Select(e => new { e.UserId, e.SourceKey }).ToListAsync(cancellationToken).ConfigureAwait(false))
            known.Add(key.UserId, key.SourceKey!);
        var work = new List<SourceItemWork>();
        foreach (var d in decided)
        {
            var itemStates = states.GetValueOrDefault(d.Item.Key) ?? [];
            if (itemStates.Count == 0 && !stored.ContainsKey(d.Item.Key))
                continue;
            var plan = new SourceItemPlan(d.Item.Key, d.Outcome.Status, d.Outcome.ItemId, parts.Contains(d.Item.Key), d.Item, d.Snapshot, d.Hash);
            work.Add(new SourceItemWork(plan, itemStates));
        }
        var total = new WriteOutcome();
        var batchSize = Math.Max(1, options.BatchSize);
        for (var i = 0; i < work.Count; i += batchSize)
        {
            var batch = work.GetRange(i, Math.Min(batchSize, work.Count - i));
            (await updater.WriteAsync(sourceId, batch, known, dryRun, cancellationToken).ConfigureAwait(false)).MergeInto(total);
            progress.Report(ImportProgressPhases.Write, 0.3 + (0.6 * (i + batch.Count) / work.Count), Totals(total));
        }

        if (self is not null)
        {
            self.Written = total;
            if (self.AfterWrite is { } afterWrite)
            {
                var targets = new Dictionary<string, Guid>(StringComparer.Ordinal);
                foreach (var d in decided)
                {
                    if (new SourceItemPlan(d.Item.Key, d.Outcome.Status, d.Outcome.ItemId, parts.Contains(d.Item.Key)).Target is { } target)
                        targets[d.Item.Key] = target;
                }
                await afterWrite(connection, targets, cancellationToken).ConfigureAwait(false);
            }
            if (!dryRun)
            {
                foreach (var (user, items) in total.StateItems)
                    bus.Publish(new ItemStateChangedEvent(user, [.. items]));
            }
            return Totals(total);
        }

        var watchlistReport = parameters.Watchlist && handle.Watchlists is { } watchlistSource
            ? await ImportWatchlistsAsync(watchlistSource, connection, accounts, readAccounts, dryRun, cancellationToken).ConfigureAwait(false)
            : null;

        long missing = 0;
        if (fullRead && readLibraries.Count > 0)
        {
            var (marked, _) = await updater.MarkMissingAsync(sourceId, readLibraries, read.Select(r => r.Item.Key).ToHashSet(StringComparer.Ordinal), dryRun, cancellationToken).ConfigureAwait(false);
            missing = marked;
        }

        // HistoryBaselineAt (IMPORT „Ausführen“): nur ausgeführt, alles gelesen; HistoryOnly → Bestätigung, Unavailable → nichts.
        var baselineSet = false;
        var needsConfirmation = false;
        if (!dryRun && fullRead && unavailable.Count == 0)
        {
            if (historyOnly.Count > 0)
            {
                needsConfirmation = true;
            }
            else
            {
                await HistoryBaselines.SetAsync(db, libraryIds, time.GetUtcNow(), null, BaselineViaRun, runId, cancellationToken).ConfigureAwait(false);
                baselineSet = true;
            }
        }

        var userReports = readAccounts.Select(a =>
        {
            var c = total.Users.GetValueOrDefault(a.UserId!.Value) ?? new UserCounters();
            return new ImportRunUserReport(a.SourceAccountKey, a.UserId!.Value, c.Imported, c.Unchanged, c.Unmatched, c.Conflicts, c.Plays, c.ParkedPlays);
        }).ToList();
        var report = new ImportRunReport(userReports, libraryReports, [.. historyOnly.Concat(unavailable).Distinct().Order(StringComparer.Ordinal)],
            baselineSet, needsConfirmation, total.SourceResetSuspected, counters.Sum(c => c.PlaysWithoutSourceItem), missing,
            [.. unavailable.Distinct().Order(StringComparer.Ordinal)], unmatchedItems, false, ImportRunReports.AccountNames(accounts), watchlistReport);

        var now = time.GetUtcNow();
        var run = await db.ImportRuns.SingleAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
        run.Status = ImportRunStatus.Succeeded;
        run.FinishedAt = now;
        run.Report = ImportRunReports.Write(report);
        if (!dryRun)
        {
            source.LastRunAt = now;
            source.LastSuccessAt = now;
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Nach dem Commit (Review N-4): Items je Bibliothek (Drossel → library-changed), item-state je User.
        if (!dryRun)
        {
            foreach (var group in addedAtChanged.GroupBy(a => a.LibraryId))
                bus.Publish(new ItemsChanged(group.Key, [.. group.Select(a => a.ItemId)]));
            foreach (var (user, items) in total.StateItems)
                bus.Publish(new ItemStateChangedEvent(user, [.. items]));
        }

        var result = new Dictionary<string, long>(Totals(total))
        {
            ["import.items"] = read.Count,
            ["import.unmatched"] = libraryReports.Sum(l => l.Unmatched),
            ["import.conflicts"] = libraryReports.Sum(l => l.Conflicts),
            ["import.added-at"] = addedAtChanged.Count,
            ["import.missing-source-items"] = missing,
            ["import.plays-without-source-item"] = report.PlaysWithoutSourceItem,
            ["import.skipped-entries"] = counters.Sum(c => c.SkippedEntries),
        };
        progress.Report(ImportProgressPhases.Done, 1, result);
        return result;
    }

    private static Dictionary<string, long> Totals(WriteOutcome total) => new()
    {
        ["import.imported"] = total.Users.Values.Sum(u => u.Imported),
        ["import.unchanged"] = total.Users.Values.Sum(u => u.Unchanged),
        ["import.plays"] = total.Users.Values.Sum(u => u.Plays),
        ["import.parked-plays"] = total.Users.Values.Sum(u => u.ParkedPlays),
    };

    /// <summary>
    /// Auf Scans warten (ohne Lock), dann den Lock der Quelle holen und die Bedingung unter dem Lock erneut prüfen (Review M-4,
    /// R-M4). Kein <c>scan:{lib}</c>: Rangfolge <c>scan</c> vor <c>import-source</c>.
    /// </summary>
    private async Task<IAsyncDisposable> AcquireAfterScansAsync(Guid sourceId, DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        while (true)
        {
            while (!await ScansReadyAsync(contexts, sourceId, cancellationToken).ConfigureAwait(false))
            {
                if (time.GetUtcNow() >= deadline)
                {
                    await notices.RaiseAsync(AdminNoticeSeverity.Warning, ImportErrors.ScanWaitExpired, sourceId.ToString(),
                        "An import run waited longer than Import:ScanWaitHours for a finished scan of every mapped library and was stopped. Check the scans of these libraries.",
                        CancellationToken.None).ConfigureAwait(false);
                    throw new JobFailedException(ImportErrors.ScanWaitExpired);
                }
                await Task.Delay(options.ScanPollInterval, time, cancellationToken).ConfigureAwait(false);
            }
            var held = await locks.AcquireAsync(JobLockKeys.ImportSource(sourceId), cancellationToken).ConfigureAwait(false);
            if (await ScansReadyAsync(contexts, sourceId, cancellationToken).ConfigureAwait(false))
                return held;
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The handle of the source's type from one snapshot taken when the run starts, before any waiting; a type not
    /// available now (ADDONS.md 9.2: its addon is disabled or missing) fails the run with <see cref="ImportErrors.SourceTypeUnavailable"/>.
    /// </summary>
    private async Task<ImportSourceHandle> AvailableHandleAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        string type;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var source = await db.ImportSources.AsNoTracking().Where(s => s.Id == sourceId).Select(s => new { s.Type, s.ArchivedAt })
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            if (source.ArchivedAt is not null)
                throw new JobFailedException(ImportErrors.SourceArchived);
            type = source.Type;
        }
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return sources.TryGet(type, snapshot, out var handle)
            ? handle
            : throw new JobFailedException(ImportErrors.SourceTypeUnavailable, $"The import source type '{type}' is not available: its addon is disabled or missing.");
    }

    /// <summary>
    /// Jede zugeordnete Bibliothek ist einmal ganz gescannt (jeder Ordner mit <c>InitialScanCompletedAt</c>), kein Scan läuft.
    /// Auch der Zeitplan fragt das vor dem Einstellen (D102).
    /// </summary>
    internal static async Task<bool> ScansReadyAsync(IDbContextFactory<SnugshelfDbContext> contexts, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == sourceId).Select(l => l.LibraryId)
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (libraries.Count == 0)
            return true;
        if (await db.LibraryFolders.AnyAsync(f => libraries.Contains(f.LibraryId) && f.InitialScanCompletedAt == null, cancellationToken).ConfigureAwait(false))
            return false;
        var targets = libraries.Select(l => (Guid?)l).ToList();
        return !await db.Jobs.AnyAsync(j => j.Kind == JobKinds.Scan && j.State == JobState.Running && targets.Contains(j.TargetId), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Dictionary<Guid, (int Season, int Episode)>> EpisodeNumbersAsync(SnugshelfDbContext db, List<Guid> itemIds, CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<Guid, (int, int)>();
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            var rows = await db.Items.AsNoTracking().Where(i => list.Contains(i.Id))
                .Select(i => new { i.Id, i.ParentIndexNumber, i.IndexNumber }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (row.ParentIndexNumber is { } s && row.IndexNumber is { } e)
                    numbers[row.Id] = (s, e);
            }
        }
        return numbers;
    }

    /// <summary>
    /// <c>AddedAt</c> nach <see cref="AddedAtRules.ApplyImport"/>, je Item über alle seine Quell-Items. Geschrieben per
    /// <c>ExecuteUpdate</c> nur, wenn der Wert noch der gelesene ist, mit <c>Version + 1</c> (R-N8).
    /// </summary>
    private async Task<List<(Guid ItemId, Guid LibraryId)>> ApplyAddedAtAsync(
        SnugshelfDbContext db, List<(Guid ItemId, DateTimeOffset AddedAt, bool Reliable)> imports, bool dryRun, CancellationToken cancellationToken)
    {
        var changed = new List<(Guid, Guid)>();
        var now = time.GetUtcNow();
        foreach (var chunk in imports.Select(i => i.ItemId).Distinct().Chunk(Chunk))
        {
            var list = chunk.ToList();
            var items = await db.Items.AsNoTracking().Where(i => list.Contains(i.Id))
                .Select(i => new { i.Id, i.LibraryId, i.AddedAt, i.AddedAtSource, i.AddedAtProvider }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var item in items)
            {
                var value = new AddedAtValue(item.AddedAt, item.AddedAtSource, item.AddedAtProvider);
                foreach (var import in imports.Where(i => i.ItemId == item.Id))
                {
                    if (AddedAtRules.ApplyImport(value.At, value.Source, ImportedSourceState.Seconds(import.AddedAt)!.Value, import.Reliable, now) is { } next)
                        value = next;
                }
                if (value.At == item.AddedAt && value.Source == item.AddedAtSource && value.Provider == item.AddedAtProvider)
                    continue;
                if (!dryRun)
                {
                    var readAt = item.AddedAt;
                    var readSource = item.AddedAtSource;
                    var readProvider = item.AddedAtProvider;
                    var newAt = SnugshelfDbContext.TruncateToMicroseconds(value.At);
                    var newSource = value.Source;
                    var newProvider = value.Provider;
                    // Past SaveChanges, so the statement stamps UpdatedAt itself (D157 (1)).
                    var stamp = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
                    var updated = await db.Items.Where(i => i.Id == item.Id && i.AddedAt == readAt && i.AddedAtSource == readSource && i.AddedAtProvider == readProvider)
                        .ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, newAt).SetProperty(i => i.AddedAtSource, newSource)
                            .SetProperty(i => i.AddedAtProvider, newProvider)
                            .SetProperty(i => i.UpdatedAt, stamp).SetProperty(i => i.Version, i => i.Version + 1), cancellationToken).ConfigureAwait(false);
                    if (updated == 0)
                        continue;
                }
                changed.Add((item.Id, item.LibraryId));
            }
        }
        return changed;
    }

    private async Task FinishFailedAsync(Guid runId, Guid sourceId, bool dryRun)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            var now = time.GetUtcNow();
            await db.ImportRuns.Where(r => r.Id == runId && r.Status == ImportRunStatus.Running)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ImportRunStatus.Failed).SetProperty(r => r.FinishedAt, now), CancellationToken.None)
                .ConfigureAwait(false);
            if (!dryRun)
            {
                var source = await db.ImportSources.SingleOrDefaultAsync(s => s.Id == sourceId, CancellationToken.None).ConfigureAwait(false);
                if (source is not null)
                {
                    source.LastRunAt = now;
                    await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
#pragma warning disable CA1031 // Der eigentliche Fehler des Laufs geht vor; ein Running-Lauf wird beim Start zu Failed.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogFinishFailed(logger, e, runId);
        }
    }

    internal static IReadOnlyList<PathMapping> ReadMappings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<PathMapping>>(json, JobJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonObject? ParseObject(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Fortschritt in <c>Job.Progress</c> und als <c>import-progress</c> (nur Admins; the self-import only reports progress).</summary>
    private sealed class Progress(IJobContext context, IEventBus bus, Guid sourceId, Guid runId, bool publish = true)
    {
        public void Report(string phase, double value, IReadOnlyDictionary<string, long> counters)
        {
            var clamped = Math.Clamp(value, 0, 1);
            context.ReportProgress(clamped);
            if (publish)
                bus.Publish(new ImportProgressEvent(context.JobId, runId, sourceId, phase, clamped, counters));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Import run {RunId} of source {SourceId} finished (dry run {DryRun}): {Items} items, {Unmatched} unmatched")]
    private static partial void LogFinished(ILogger logger, Guid sourceId, Guid runId, bool dryRun, long items, long unmatched);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import run {RunId} could not be marked as failed")]
    private static partial void LogFinishFailed(ILogger logger, Exception exception, Guid runId);
}

/// <summary>Setzt <c>Library.HistoryBaselineAt</c> samt Audit <c>HistoryBaselineSet</c> (Lauf, <c>confirm-baseline</c>, Bibliothek).</summary>
public static class HistoryBaselines
{
    /// <summary>
    /// Setzt <paramref name="at"/> für die Bibliotheken ohne Baseline (bei <paramref name="overwrite"/> für alle), schreibt das
    /// Audit in denselben Kontext und speichert. Gibt die betroffenen Bibliotheken zurück.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> SetAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> libraryIds, DateTimeOffset at, Guid? actorId,
        string via, Guid? runId, CancellationToken cancellationToken, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(libraryIds);
        var ids = libraryIds.ToList();
        var libraries = await db.Libraries.Where(l => ids.Contains(l.Id) && l.DeletingAt == null && (overwrite || l.HistoryBaselineAt == null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (libraries.Count == 0)
            return [];
        foreach (var library in libraries)
            library.HistoryBaselineAt = at;
        var detail = new JsonObject
        {
            ["libraryIds"] = new JsonArray([.. libraries.Select(l => (JsonNode)JsonValue.Create(l.Id.ToString())!)]),
            ["via"] = via,
            ["at"] = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        if (runId is { } run)
            detail["runId"] = run.ToString();
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.HistoryBaselineSet, detail, ActorId: actorId), at);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return [.. libraries.Select(l => l.Id)];
    }
}
