using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Rematch;

/// <summary>
/// Job <c>import-rematch</c> (ohne Ziel, Parameter <see cref="ImportRematchJobParameters"/>, IMPORT „Neuabgleich bei
/// geänderter Identität“ und „Manuelle Zuordnung“, D31, D40, D47 bis D49, D97). Lokal über das gespeicherte Quell-Abbild,
/// ohne die Quelle, auch bei archivierten Quellen. Ablauf:
/// <list type="number">
/// <item>Betroffene Quellen bestimmen, dann <c>import-rematch</c> und <c>import-source:{id}</c> aller in globaler Reihenfolge
/// holen (<c>AcquireAllAsync</c>, aufsteigende Ids). Ein Lauf oder <c>IHistorySync</c> hält ihn: warten.</item>
/// <item>Manuelle Zuordnungen je Eintrag in eigener Transaktion, vorher erneut geprüft. Übersprungene stehen am Ende in der
/// Meldung, der Job endet dann <c>Failed</c> (<see cref="ImportErrors.AssignmentsSkipped"/>).</item>
/// <item>Je Quelle die Kandidaten unter dem Lock: Quell-Items an den Items (Serie/Staffel samt Episoden), passende
/// <c>Unmatched</c>/<c>Conflict</c>-Quell-Items der abgebildeten Quell-Bibliotheken über <c>ImportSourceItemKey</c> und
/// <c>SourcePath</c> (nie im JSON), bei <see cref="ImportRematchJobParameters.LibraryIds"/> alle der Bibliothek, die nach
/// <c>DELETE …/match</c> gelösten. Nie <c>Manual</c>, außer gelöst oder zugeordnet. Jeder durch <see cref="IImportMatcher"/>.</item>
/// <item>Doppelfolgen nach <see cref="PartEpisodeRule"/> mit den schon gespeicherten Treffern derselben Episoden.</item>
/// <item>Schreiben nur über <see cref="ImportRecordUpdater"/> mit den Zuständen aus <c>ImportRecord.SourceState</c>: Events
/// ziehen mit, Offsets neu, Hash geleert und am neuen Item zusammengeführt, Altwerte am vorigen Item weg.</item>
/// </list>
/// Item-IDs, die es nicht mehr gibt (zusammengeführt, gelöscht, D67 Punkt 8), werden übergangen.
/// </summary>
public sealed partial class ImportRematchJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IServiceProvider services,
    IJobLock locks,
    IPathMapper paths,
    ImportRecordUpdater updater,
    ImportRunOptions options,
    IEventBus bus,
    IItemKinds kinds,
    ILogger<ImportRematchJob> logger) : IJobHandler
{
    private const int Chunk = 500;

    public string Kind => JobKinds.ImportRematch;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<ImportRematchJobParameters>();
        var progress = new Progress(context, bus);
        var tally = new Tally();
        var skipped = new List<(Guid SourceItemId, string Code)>();
        try
        {
            progress.Report(null, ImportProgressPhases.Match, 0, tally.Result());
            var itemIds = await ExpandAsync(parameters.ItemIds ?? [], cancellationToken).ConfigureAwait(false);
            var sources = await AffectedSourcesAsync(parameters, itemIds, cancellationToken).ConfigureAwait(false);
            if (sources.Count == 0)
            {
                progress.Report(null, ImportProgressPhases.Done, 1, tally.Result());
                context.SetResult(tally.Result());
                return;
            }
            await using var held = await locks.AcquireAllAsync([JobLockKeys.ImportRematch, .. sources.Select(JobLockKeys.ImportSource)], cancellationToken)
                .ConfigureAwait(false);

            var total = new WriteOutcome();
            var assignments = parameters.Assignments ?? [];
            var assignedIds = assignments.Select(a => a.SourceItemId).ToHashSet();
            var releasedIds = (parameters.SourceItemIds ?? []).Where(id => !assignedIds.Contains(id)).ToHashSet();
            var done = 0;
            foreach (var sourceId in sources)
            {
                await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var scope = await SourceScope.LoadAsync(db, sourceId, cancellationToken).ConfigureAwait(false);
                if (scope is null)
                    continue;
                var matcher = services.GetRequiredService<IImportMatcher>();

                // Manuelle Zuordnungen: je Eintrag eine Transaktion (IMPORT „Viele Bestätigungen“).
                foreach (var assignment in assignments)
                {
                    var row = await LoadRowsAsync(db, sourceId, [assignment.SourceItemId], cancellationToken).ConfigureAwait(false);
                    if (row.Count == 0)
                        continue;
                    if (await CheckAssignmentAsync(db, kinds, scope, row[0], assignment.ItemId, cancellationToken).ConfigureAwait(false) is { } code)
                    {
                        skipped.Add((assignment.SourceItemId, code));
                        tally.AssignmentsSkipped++;
                        tally.Skipped[RematchResults.SkippedBecause(code)] = tally.Skipped.GetValueOrDefault(RematchResults.SkippedBecause(code)) + 1;
                        LogSkipped(logger, assignment.SourceItemId, code);
                        continue;
                    }
                    var outcome = assignment.ItemId is { } target
                        ? new MatchOutcome(ImportMatchStatus.Matched, target, [], null)
                        : MatchOutcome.Unmatched;
                    var decisions = new List<Decision> { new(row[0], outcome, ImportMatchedBy.Manual) };
                    var work = await PlanAsync(db, scope, decisions, tally, cancellationToken).ConfigureAwait(false);
                    (await updater.WriteAsync(sourceId, work, new KnownPlayKeys(), false, cancellationToken).ConfigureAwait(false)).MergeInto(total);
                    tally.AssignmentsApplied++;
                }

                // Neuabgleich: Kandidaten, Matching, Schreiben in Batches.
                var candidates = await CandidatesAsync(db, scope, parameters, itemIds, releasedIds, assignedIds, cancellationToken).ConfigureAwait(false);
                var rows = await LoadRowsAsync(db, sourceId, candidates, cancellationToken).ConfigureAwait(false);
                var matched = new List<Decision>();
                foreach (var row in rows)
                {
                    var outcome = scope.LibraryOf(row.SourceLibraryKey) is { } match
                        ? await matcher.MatchAsync(db, SourceSnapshot.FromStored(row.SourceLibraryKey, row.Kind, row.SourceExternalIds, row.SourcePath),
                            match, cancellationToken).ConfigureAwait(false)
                        : MatchOutcome.Unmatched;
                    matched.Add(new Decision(row, outcome, releasedIds.Contains(row.Id) ? ImportMatchedBy.Auto : null));
                }
                tally.Candidates += matched.Count;
                progress.Report(sourceId, ImportProgressPhases.Write, 0.3, tally.Result());
                var all = await PlanAsync(db, scope, matched, tally, cancellationToken).ConfigureAwait(false);
                var batchSize = Math.Max(1, options.BatchSize);
                for (var i = 0; i < all.Count; i += batchSize)
                {
                    var batch = all.GetRange(i, Math.Min(batchSize, all.Count - i));
                    (await updater.WriteAsync(sourceId, batch, new KnownPlayKeys(), false, cancellationToken).ConfigureAwait(false)).MergeInto(total);
                    tally.Imported = total.Users.Values.Sum(u => u.Imported);
                    progress.Report(sourceId, ImportProgressPhases.Write, 0.3 + (0.6 * (i + batch.Count) / all.Count), tally.Result());
                }
                done++;
                context.ReportProgress((double)done / sources.Count);
            }

            tally.Imported = total.Users.Values.Sum(u => u.Imported);
            foreach (var (user, items) in total.StateItems)
                bus.Publish(new ItemStateChangedEvent(user, [.. items]));
            var result = tally.Result();
            context.SetResult(result);
            LogFinished(logger, sources.Count, tally.Candidates, tally.Rematched, tally.Unmatched);
            if (skipped.Count > 0)
            {
                progress.Report(null, ImportProgressPhases.Failed, 1, result);
                throw new JobFailedException(ImportErrors.AssignmentsSkipped,
                    "Skipped assignments: " + string.Join("; ", skipped.Select(s => $"{s.SourceItemId}: {s.Code}")));
            }
            progress.Report(null, ImportProgressPhases.Done, 1, result);
        }
        catch (Exception e) when (e is not JobFailedException || skipped.Count == 0)
        {
            context.SetResult(tally.Result());
            progress.Report(null, ImportProgressPhases.Failed, 1, tally.Result());
            throw;
        }
    }

    /// <summary>Items samt Staffeln und Episoden darunter (Fix-Match einer Serie ordnet ihre Episoden neu, IMPORT „Tests“).</summary>
    private async Task<HashSet<Guid>> ExpandAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        var all = itemIds.ToHashSet();
        if (all.Count == 0)
            return all;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var level = all.ToList();
        for (var depth = 0; depth < 2 && level.Count > 0; depth++)
        {
            var next = new List<Guid>();
            foreach (var chunk in level.Chunk(Chunk))
            {
                var list = chunk.ToList();
                next.AddRange(await db.Items.AsNoTracking().Where(i => i.ParentId != null && list.Contains(i.ParentId.Value))
                    .Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
            }
            level = next.Where(all.Add).ToList();
        }
        return all;
    }

    private async Task<List<Guid>> AffectedSourcesAsync(ImportRematchJobParameters parameters, HashSet<Guid> itemIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = new HashSet<Guid>();
        var libraries = (parameters.LibraryIds ?? []).ToHashSet();
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            libraries.UnionWith(await db.Items.AsNoTracking().Where(i => list.Contains(i.Id)).Select(i => i.LibraryId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false));
            found.UnionWith(await db.ImportSourceItems.AsNoTracking().Where(s => s.ItemId != null && list.Contains(s.ItemId.Value))
                .Select(s => s.ImportSourceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var libraryList = libraries.ToList();
        found.UnionWith(await db.ImportSourceLibraries.AsNoTracking().Where(l => libraryList.Contains(l.LibraryId)).Select(l => l.ImportSourceId)
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false));
        foreach (var library in parameters.LibraryIds ?? [])
        {
            var items = db.Items.Where(i => i.LibraryId == library);
            found.UnionWith(await db.ImportSourceItems.AsNoTracking().Where(s => s.ItemId != null && items.Any(i => i.Id == s.ItemId))
                .Select(s => s.ImportSourceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var explicitIds = (parameters.SourceItemIds ?? []).Concat((parameters.Assignments ?? []).Select(a => a.SourceItemId)).Distinct().ToList();
        foreach (var chunk in explicitIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            found.UnionWith(await db.ImportSourceItems.AsNoTracking().Where(s => list.Contains(s.Id)).Select(s => s.ImportSourceId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        return [.. found.Order()];
    }

    /// <summary>Prüfung einer Zuordnung im Job (der Stand kann sich seit dem <c>202</c> geändert haben). <c>null</c> = passt.</summary>
    internal static async Task<string?> CheckAssignmentAsync(SnugshelfDbContext db, IItemKinds kinds, SourceScope scope, StoredSourceItem row, Guid? itemId, CancellationToken cancellationToken)
    {
        if (itemId is not { } id)
            return null;
        var item = await db.Items.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { i.Kind, i.LibraryId, i.RemovedAt, Deleting = db.Libraries.Any(l => l.Id == i.LibraryId && l.DeletingAt != null) })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return ImportErrors.ItemNotFound;
        if (kinds.ImportKindOf(item.Kind) != row.Kind)
            return ImportErrors.KindMismatch;
        if (item.RemovedAt is not null || item.Deleting || scope.LibraryOf(row.SourceLibraryKey)?.LibraryId != item.LibraryId)
            return ImportErrors.ItemNotEligible;
        return null;
    }

    private async Task<List<Guid>> CandidatesAsync(SnugshelfDbContext db, SourceScope scope, ImportRematchJobParameters parameters,
        HashSet<Guid> itemIds, HashSet<Guid> releasedIds, HashSet<Guid> assignedIds, CancellationToken cancellationToken)
    {
        var sourceId = scope.SourceId;
        var found = new HashSet<Guid>();
        var open = db.ImportSourceItems.AsNoTracking()
            .Where(s => s.ImportSourceId == sourceId && s.MatchedBy == ImportMatchedBy.Auto
                && (s.Status == ImportMatchStatus.Unmatched || s.Status == ImportMatchStatus.Conflict));

        // Gelöste Zuordnungen (DELETE …/match).
        foreach (var chunk in releasedIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            found.UnionWith(await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == sourceId && list.Contains(s.Id))
                .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        // (1) Quell-Items an den Items.
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            found.UnionWith(await db.ImportSourceItems.AsNoTracking()
                .Where(s => s.ImportSourceId == sourceId && s.MatchedBy == ImportMatchedBy.Auto && s.ItemId != null && list.Contains(s.ItemId.Value))
                .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        // (2) Offene Quell-Items über Suchschlüssel und Pfad der Items, nur in den abgebildeten Quell-Bibliotheken.
        if (itemIds.Count > 0)
        {
            var search = await SearchValuesAsync(db, scope, itemIds, cancellationToken).ConfigureAwait(false);
            foreach (var (libraryKeys, values, pathKeys) in search)
            {
                var keys = libraryKeys.ToList();
                foreach (var chunk in values.Select(v => v.Value).Distinct(StringComparer.Ordinal).Chunk(Chunk))
                {
                    var list = chunk.ToList();
                    var hits = await (from k in db.ImportSourceItemKeys.AsNoTracking()
                                      join s in open on k.ImportSourceItemId equals s.Id
                                      where keys.Contains(s.SourceLibraryKey) && list.Contains(k.Value)
                                      select new { s.Id, k.Provider, k.Value }).ToListAsync(cancellationToken).ConfigureAwait(false);
                    found.UnionWith(hits.Where(h => values.Contains((h.Provider, h.Value))).Select(h => h.Id));
                }
                foreach (var chunk in pathKeys.Chunk(Chunk))
                {
                    var list = chunk.Select(p => (string?)p).ToList();
                    found.UnionWith(await open.Where(s => keys.Contains(s.SourceLibraryKey) && list.Contains(s.SourcePath))
                        .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
                }
            }
        }

        // Ganze Bibliotheken (Ordnung oder FileNumbering umgestellt, D48).
        foreach (var library in parameters.LibraryIds ?? [])
        {
            var keys = scope.KeysOf(library).ToList();
            var items = db.Items.Where(i => i.LibraryId == library);
            found.UnionWith(await db.ImportSourceItems.AsNoTracking()
                .Where(s => s.ImportSourceId == sourceId && s.MatchedBy == ImportMatchedBy.Auto
                    && (keys.Contains(s.SourceLibraryKey) || (s.ItemId != null && items.Any(i => i.Id == s.ItemId))))
                .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        found.ExceptWith(assignedIds);
        return [.. found.Order()];
    }

    /// <summary>Je Bibliothek der Items: die Quell-Bibliotheken der Quelle, Suchschlüssel (Provider, Wert) und Pfad-Schlüssel.</summary>
    private async Task<List<(IReadOnlySet<string> LibraryKeys, HashSet<(string Provider, string Value)> Values, HashSet<string> Paths)>> SearchValuesAsync(
        SnugshelfDbContext db, SourceScope scope, HashSet<Guid> itemIds, CancellationToken cancellationToken)
    {
        var rows = new List<(Guid Id, Guid LibraryId, ItemKindRole? Role, Guid? ParentId, int? Index, int? ParentIndex)>();
        var ids = new List<(Guid ItemId, string Provider, string Value)>();
        var files = new List<(Guid ItemId, string Path)>();
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            rows.AddRange((await db.Items.AsNoTracking().Where(i => list.Contains(i.Id) && i.RemovedAt == null)
                .Select(i => new { i.Id, i.LibraryId, i.Kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(i => (i.Id, i.LibraryId, kinds.RoleOf(i.Kind), i.ParentId, i.IndexNumber, i.ParentIndexNumber)));
            ids.AddRange((await db.ExternalIds.AsNoTracking().Where(e => list.Contains(e.ItemId)).Select(e => new { e.ItemId, e.Provider, e.Value })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(e => (e.ItemId, e.Provider.ToLowerInvariant(), e.Value)));
            files.AddRange((await (from v in db.MediaVersions.AsNoTracking()
                                   join f in db.MediaFiles.AsNoTracking() on v.Id equals f.MediaVersionId
                                   where list.Contains(v.ItemId) && v.RemovedAt == null
                                   select new { v.ItemId, f.Path }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(f => (f.ItemId, f.Path)));
        }

        // Episoden: Serie über Staffel (bis zwei Ebenen), Nummern aus dem Item oder der Staffel.
        var episodes = rows.Where(r => r.Role == ItemKindRole.SeriesEntry).ToList();
        var parents = new Dictionary<Guid, (ItemKindRole? Role, Guid? ParentId, int? Index)>();
        var pending = episodes.Select(e => e.ParentId).OfType<Guid>().Distinct().ToList();
        for (var depth = 0; depth < 2 && pending.Count > 0; depth++)
        {
            var next = new List<Guid>();
            foreach (var chunk in pending.Where(p => !parents.ContainsKey(p)).Chunk(Chunk))
            {
                var list = chunk.ToList();
                foreach (var p in await db.Items.AsNoTracking().Where(i => list.Contains(i.Id)).Select(i => new { i.Id, i.Kind, i.ParentId, i.IndexNumber })
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    parents[p.Id] = (kinds.RoleOf(p.Kind), p.ParentId, p.IndexNumber);
                    if (p.ParentId is { } grand)
                        next.Add(grand);
                }
            }
            pending = next;
        }
        var shows = new Dictionary<Guid, Guid>();
        foreach (var episode in episodes)
        {
            var current = episode.ParentId;
            for (var depth = 0; depth < 2 && current is { } c && parents.TryGetValue(c, out var parent); depth++)
            {
                if (parent.Role == ItemKindRole.Series)
                {
                    shows[episode.Id] = c;
                    break;
                }
                current = parent.ParentId;
            }
        }
        var showIds = new List<(Guid ItemId, string Provider, string Value)>();
        foreach (var chunk in shows.Values.Distinct().Where(s => !itemIds.Contains(s)).Chunk(Chunk))
        {
            var list = chunk.ToList();
            showIds.AddRange((await db.ExternalIds.AsNoTracking().Where(e => list.Contains(e.ItemId)).Select(e => new { e.ItemId, e.Provider, e.Value })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(e => (e.ItemId, e.Provider.ToLowerInvariant(), e.Value)));
        }
        showIds.AddRange(ids.Where(i => shows.ContainsValue(i.ItemId)));

        var result = new List<(IReadOnlySet<string>, HashSet<(string, string)>, HashSet<string>)>();
        foreach (var group in rows.GroupBy(r => r.LibraryId))
        {
            var keys = scope.KeysOf(group.Key);
            if (keys.Count == 0)
                continue;
            var fileNumbering = scope.FileNumberingOf(group.Key);
            var values = new HashSet<(string, string)>();
            var pathKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in group)
            {
                foreach (var id in ids.Where(i => i.ItemId == row.Id))
                    values.Add((id.Provider, id.Value));
                if (row.Role == ItemKindRole.SeriesEntry && shows.TryGetValue(row.Id, out var show))
                {
                    var season = row.ParentIndex ?? (row.ParentId is { } p && parents.TryGetValue(p, out var parent) && parent.Role == ItemKindRole.SeriesGroup ? parent.Index : null);
                    if (season is { } s && row.Index is { } e)
                    {
                        foreach (var id in showIds.Where(i => i.ItemId == show).Distinct())
                        {
                            foreach (var numbering in new[] { EpisodeOrderingRules.File, fileNumbering }.Distinct(StringComparer.Ordinal))
                                values.Add(("show-" + id.Provider, $"{id.Value}:{SourcePaths.Invariant(s)}:{SourcePaths.Invariant(e)}:{numbering}"));
                        }
                    }
                }
                foreach (var file in files.Where(f => f.ItemId == row.Id))
                {
                    if (paths.ToForeign(file.Path, scope.PathMappings) is { Length: > 0 } foreign)
                        pathKeys.Add(SourcePaths.Key(foreign, scope.Platform));
                }
            }
            result.Add((keys, values, pathKeys));
        }
        return result;
    }

    private static async Task<List<StoredSourceItem>> LoadRowsAsync(SnugshelfDbContext db, Guid sourceId, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = new List<StoredSourceItem>();
        foreach (var chunk in ids.Chunk(Chunk))
        {
            var list = chunk.ToList();
            rows.AddRange(await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == sourceId && list.Contains(s.Id))
                .Select(StoredSourceItem.Projection)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        return [.. rows.OrderBy(r => r.Id)];
    }

    private sealed record Decision(StoredSourceItem Row, MatchOutcome Outcome, ImportMatchedBy? MatchedBy);

    /// <summary>
    /// Pläne für den Updater: Doppelfolgen (D97) über alle Treffer derselben Episoden (auch schon gespeicherte, deren Rolle sich
    /// dadurch ändern kann), Zustände aus den Records.
    /// </summary>
    private static async Task<List<SourceItemWork>> PlanAsync(SnugshelfDbContext db, SourceScope scope, List<Decision> decisions, Tally tally,
        CancellationToken cancellationToken)
    {
        var byRow = decisions.ToDictionary(d => d.Row.Id);
        var episodeTargets = decisions.Where(d => d.Row.Kind == ImportItemKind.Episode && d.Outcome.Status == ImportMatchStatus.Matched)
            .Select(d => d.Outcome.ItemId!.Value).Distinct().ToList();
        var others = new List<StoredSourceItem>();
        var numbers = new Dictionary<Guid, (int Season, int Episode)>();
        foreach (var chunk in episodeTargets.Chunk(Chunk))
        {
            var list = chunk.ToList();
            others.AddRange((await db.ImportSourceItems.AsNoTracking()
                .Where(s => s.ImportSourceId == scope.SourceId && s.Status == ImportMatchStatus.Matched && s.ItemId != null && list.Contains(s.ItemId.Value))
                .Select(StoredSourceItem.Projection)
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Where(s => !byRow.ContainsKey(s.Id)));
            foreach (var n in await db.Items.AsNoTracking().Where(i => list.Contains(i.Id)).Select(i => new { i.Id, i.ParentIndexNumber, i.IndexNumber })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (n.ParentIndexNumber is { } s && n.IndexNumber is { } e)
                    numbers[n.Id] = (s, e);
            }
        }
        var all = decisions.Concat(others.Select(o => new Decision(o, new MatchOutcome(ImportMatchStatus.Matched, o.ItemId, [], null), null))).ToList();
        var parts = PartEpisodeRule.Parts(all.Where(d => d.Row.Kind == ImportItemKind.Episode && d.Outcome.Status == ImportMatchStatus.Matched).Select(d =>
        {
            var own = PartEpisodeRule.NumbersOf(d.Row.SourceExternalIds);
            return new PartCandidate(d.Row.SourceItemKey, d.Row.SourceLibraryKey, d.Outcome.ItemId!.Value,
                own is { } o && numbers.TryGetValue(d.Outcome.ItemId!.Value, out var n) && n == o, own?.Episode);
        }));

        var records = new Dictionary<Guid, List<UserStatePlan>>();
        var keyOf = all.ToDictionary(d => d.Row.Id, d => d.Row.SourceItemKey);
        foreach (var chunk in all.Select(d => d.Row.Id).Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var r in await db.ImportRecords.AsNoTracking().Where(r => list.Contains(r.ImportSourceItemId))
                .Select(r => new { r.ImportSourceItemId, r.UserId, r.SourceState }).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = keyOf[r.ImportSourceItemId];
                if (RematchJson.StateOf(key, r.SourceState) is not { } state)
                    continue;
                if (!records.TryGetValue(r.ImportSourceItemId, out var states))
                    records[r.ImportSourceItemId] = states = [];
                states.Add(new UserStatePlan(r.UserId, "", state));
            }
        }

        var work = new List<SourceItemWork>();
        foreach (var d in all)
        {
            var isDecision = byRow.ContainsKey(d.Row.Id);
            if (isDecision)
                tally.Count(d.Row, d.Outcome, d.MatchedBy);
            var plan = new SourceItemPlan(d.Row.SourceItemKey, d.Outcome.Status, d.Outcome.ItemId, parts.Contains(d.Row.SourceItemKey), MatchedBy: d.MatchedBy);
            work.Add(new SourceItemWork(plan, records.GetValueOrDefault(d.Row.Id) ?? []));
        }
        return work;
    }

    /// <summary>Zähler des Jobs.</summary>
    private sealed class Tally
    {
        public long Candidates { get; set; }

        public long Rematched { get; set; }

        public long SameItem { get; set; }

        public long Unmatched { get; set; }

        public long Conflicts { get; set; }

        public long Imported { get; set; }

        public long AssignmentsApplied { get; set; }

        public long AssignmentsSkipped { get; set; }

        public Dictionary<string, long> Skipped { get; } = new(StringComparer.Ordinal);

        public void Count(StoredSourceItem row, MatchOutcome outcome, ImportMatchedBy? matchedBy)
        {
            if (matchedBy == ImportMatchedBy.Manual)
                return;
            switch (outcome.Status)
            {
                case ImportMatchStatus.Matched when outcome.ItemId == row.ItemId && row.Status == ImportMatchStatus.Matched:
                    SameItem++;
                    break;
                case ImportMatchStatus.Matched:
                    Rematched++;
                    break;
                case ImportMatchStatus.Conflict:
                    Conflicts++;
                    break;
                default:
                    Unmatched++;
                    break;
            }
        }

        public Dictionary<string, long> Result()
        {
            var result = Counters();
            foreach (var (key, value) in Skipped)
                result[key] = value;
            return result;
        }

        private Dictionary<string, long> Counters() => new(StringComparer.Ordinal)
        {
            [RematchResults.Candidates] = Candidates,
            [RematchResults.Rematched] = Rematched,
            [RematchResults.SameItem] = SameItem,
            [RematchResults.Unmatched] = Unmatched,
            [RematchResults.Conflicts] = Conflicts,
            [RematchResults.Imported] = Imported,
            [RematchResults.AssignmentsApplied] = AssignmentsApplied,
            [RematchResults.AssignmentsSkipped] = AssignmentsSkipped,
        };
    }

    /// <summary>Fortschritt in <c>Job.Progress</c> und als <c>import-progress</c> (ohne Lauf, D98).</summary>
    private sealed class Progress(IJobContext context, IEventBus bus)
    {
        public void Report(Guid? sourceId, string phase, double value, IReadOnlyDictionary<string, long> counters)
        {
            var clamped = Math.Clamp(value, 0, 1);
            bus.Publish(new ImportProgressEvent(context.JobId, null, sourceId, phase, clamped, counters));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Manual match of source item {SourceItemId} skipped: {Code}")]
    private static partial void LogSkipped(ILogger logger, Guid sourceItemId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import rematch over {Sources} sources: {Candidates} candidates, {Rematched} rematched, {Unmatched} unmatched")]
    private static partial void LogFinished(ILogger logger, int sources, long candidates, long rematched, long unmatched);
}

/// <summary>Abbildungen einer Quelle für den Neuabgleich: Bibliotheken, <c>FileNumbering</c>, Pfad-Mapping, Plattform.</summary>
internal sealed class SourceScope
{
    private readonly Dictionary<string, MatchScope> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, HashSet<string>> _keysOf = [];
    private readonly Dictionary<Guid, string> _fileNumbering = [];

    private SourceScope(Guid sourceId, IReadOnlyList<PathMapping> mappings, SourcePlatform platform)
    {
        SourceId = sourceId;
        PathMappings = mappings;
        Platform = platform;
    }

    public Guid SourceId { get; }

    public IReadOnlyList<PathMapping> PathMappings { get; }

    public SourcePlatform Platform { get; }

    public MatchScope? LibraryOf(string sourceLibraryKey) => _byKey.GetValueOrDefault(sourceLibraryKey);

    public IReadOnlySet<string> KeysOf(Guid libraryId) => _keysOf.TryGetValue(libraryId, out var keys) ? keys : new HashSet<string>();

    public string FileNumberingOf(Guid libraryId) => _fileNumbering.GetValueOrDefault(libraryId) ?? EpisodeOrderingRules.DefaultFileNumbering;

    public static async Task<SourceScope?> LoadAsync(SnugshelfDbContext db, Guid sourceId, CancellationToken cancellationToken)
    {
        var source = await db.ImportSources.AsNoTracking().Where(s => s.Id == sourceId).Select(s => new { s.PathMappings, s.Platform })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (source is null)
            return null;
        var mappings = SourcePaths.NormalizeMappings(ImportRunJob.ReadMappings(source.PathMappings), source.Platform);
        var scope = new SourceScope(sourceId, mappings, source.Platform);
        var libraries = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == sourceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = libraries.Select(l => l.LibraryId).Distinct().ToList();
        var settings = (await db.Libraries.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => new { l.Id, l.Settings })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(l => l.Id, l => EpisodeOrderingRules.FileNumberingOf(RematchJson.ParseObject(l.Settings)));
        foreach (var library in libraries)
        {
            var fileNumbering = settings.GetValueOrDefault(library.LibraryId) ?? EpisodeOrderingRules.DefaultFileNumbering;
            scope._fileNumbering[library.LibraryId] = fileNumbering;
            scope._byKey[library.SourceLibraryKey] = new MatchScope(library.LibraryId, fileNumbering, mappings, source.Platform);
            if (!scope._keysOf.TryGetValue(library.LibraryId, out var keys))
                scope._keysOf[library.LibraryId] = keys = new HashSet<string>(StringComparer.Ordinal);
            keys.Add(library.SourceLibraryKey);
        }
        return scope;
    }
}
