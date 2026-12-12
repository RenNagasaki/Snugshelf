using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Collections;

namespace Snugshelf.Cleanup.Rules;

/// <summary>Eine Regel, wie der Matcher sie auswertet: gespeichert oder als Entwurf (Vorschau), mit Bibliotheken und Usern.</summary>
public sealed record CleanupRuleShape(CleanupRule Rule, CleanupConditionNode Conditions, IReadOnlyList<Guid> LibraryIds, IReadOnlyList<CleanupRuleUser> Users);

/// <summary>Eine ausgewertete Einheit.</summary>
public sealed record CleanupEvaluated(CleanupUnit Unit, CleanupVerdict Verdict)
{
    public CleanupMatch ToMatch() => new(Unit.Item.Id, Unit.Version?.Id, Unit.Item.LibraryId, Unit.Item.Title, Unit.Bytes, Verdict.Reasons, Verdict.WaitingFor);
}

/// <summary>
/// <see cref="ICleanupMatcher"/> (Plan <c>m4-rules</c>): lädt die Einheiten der Regel-Bibliotheken in Batches (nicht
/// entfernte Items, Bibliothek nicht im Löschen, Versionen mit Dateigrößen, Historie der Zählmenge, Ausnahmen über
/// <see cref="IKeepExceptions"/>) und wertet sie mit <see cref="CleanupEvaluator"/> aus. Liest <c>Item</c> direkt (Zeile in
/// <c>ItemVisibilityTests</c>), die Sicht je User kommt aus <see cref="IItemVisibilityCache"/>, nie je User eine Abfrage
/// auf die Items. Abfragen wachsen mit der Zahl der Batches, nicht der Items (Lasttest). *arr (D145): one ownership snapshot
/// per kind and call (movie and show monitored from its bulk call), Episoden über <c>GetEpisodesAsync</c>
/// einmal je Serie, Staffeln über <c>GetMonitoredAsync</c> einmal je Instanz und Batch (Re-Review R-M5). The
/// <c>collection</c> condition (D155 (s)) sees TMDB/NFO and shared collections, never personal ones; shared smart
/// collections named in the rule are evaluated once per call through <see cref="ISmartCollectionMembership"/>.
/// </summary>
public sealed class CleanupMatcher(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    IKeepExceptions keeps,
    IActiveSessions sessions,
    IArrClient arr,
    IArrOwnership ownership,
    ArrDependentRules arrRules,
    ILibraryVolumes volumes,
    SnugshelfSettings settings,
    TimeProvider time,
    ISmartCollectionMembership smartCollections) : ICleanupMatcher
{
    /// <summary>Einheiten je Batch der obersten Abfrage, zugleich Blockgröße jeder <c>Contains</c>-Liste (SQLite-Variablen).</summary>
    public const int BatchSize = 500;

    public async Task<IReadOnlyList<CleanupMatch>> MatchAsync(CleanupRule rule, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var conditions = CleanupConditions.Parse(rule.Conditions);
        if (CleanupConditions.Validate(conditions) is not null)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await db.CleanupRuleLibraries.AsNoTracking().Where(l => l.RuleId == rule.Id).Select(l => l.LibraryId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var users = await db.CleanupRuleUsers.AsNoTracking().Where(u => u.RuleId == rule.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var evaluated = await EvaluateAsync(db, new CleanupRuleShape(rule, conditions, libraries, users), itemIds, v => v.Matched, cancellationToken)
            .ConfigureAwait(false);
        return [.. evaluated.Select(e => e.ToMatch())];
    }

    /// <summary>Wertet die Regel aus und behält die Einheiten, für die <paramref name="keep"/> gilt (Vorschau: auch gehaltene und unbekannte).</summary>
    public async Task<IReadOnlyList<CleanupEvaluated>> EvaluateAsync(CleanupRuleShape shape, IReadOnlyCollection<Guid>? itemIds, Func<CleanupVerdict, bool> keep,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await EvaluateAsync(db, shape, itemIds, keep, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<CleanupEvaluated>> EvaluateAsync(SnugshelfDbContext db, CleanupRuleShape shape, IReadOnlyCollection<Guid>? itemIds,
        Func<CleanupVerdict, bool> keep, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(keep);
        var now = time.GetUtcNow();
        var rule = shape.Rule;
        var libraryIds = shape.LibraryIds.Distinct().ToList();
        if (libraryIds.Count == 0 || (shape.Conditions.Children is { Count: 0 } && shape.Conditions.Field is null))
            return [];
        var libraries = await db.Libraries.AsNoTracking().Where(l => libraryIds.Contains(l.Id) && l.DeletingAt == null)
            .Select(l => new { l.Id, l.Type }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var liveLibraries = libraries.Select(l => l.Id).ToList();
        if (liveLibraries.Count == 0)
            return [];
        var kindByLibrary = libraries.ToDictionary(l => l.Id, l => arrRules.KindOf(l.Type));

        var users = await CountedUsersAsync(db, shape, liveLibraries, now, cancellationToken).ConfigureAwait(false);
        var fields = CleanupConditions.Fields(shape.Conditions).ToHashSet(StringComparer.Ordinal);
        Dictionary<Guid, double?>? free = null;
        if (fields.Contains(CleanupConditionFields.DiskFreePercent))
        {
            var folders = await db.LibraryFolders.AsNoTracking().Where(f => liveLibraries.Contains(f.LibraryId)).Select(f => new { f.Id, f.Path })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            free = folders.ToDictionary(f => f.Id, f => volumes.FreePercent(f.Path));
        }
        var context = new CleanupEvaluationContext(rule, shape.Conditions, users, now, free);
        var active = sessions.Snapshot().Where(s => s.State == SessionState.Active).Select(s => s.ItemId).ToHashSet();
        var arrLookup = fields.Contains(CleanupConditionFields.InArrMonitored) ? new ArrLookup(ownership, arr, kindByLibrary) : null;
        var smart = fields.Contains(CleanupConditionFields.Collection)
            ? await SmartMembersAsync(db, shape.Conditions, liveLibraries, cancellationToken).ConfigureAwait(false)
            : null;

        var result = new List<CleanupEvaluated>();
        await foreach (var batch in UnitBatchesAsync(db, rule.Scope, liveLibraries, itemIds, cancellationToken).ConfigureAwait(false))
        {
            var loaded = await LoadBatchAsync(db, rule.Scope, batch, fields, users, now, rule.ActivePlaybackDays, smart, cancellationToken).ConfigureAwait(false);
            var keepExceptions = await keeps.FindAsync(db, [.. loaded.Units.Select(u => u.Item.Id).Distinct()], now, cancellationToken).ConfigureAwait(false);
            var arrStates = arrLookup is null
                ? null
                : await arrLookup.ResolveAsync(db, loaded, cancellationToken).ConfigureAwait(false);
            foreach (var unit in loaded.Units)
            {
                var keepException = keepExceptions.GetValueOrDefault(unit.Item.Id);
                var playing = active.Contains(unit.Item.Id) || loaded.Recent.Contains(unit.Item.Id)
                    || unit.Leaves.Any(l => active.Contains(l.Id) || loaded.Recent.Contains(l.Id));
                var facts = new CleanupUnitFacts(loaded.States,
                    keepException is null ? null : new CleanupKeep(keepException.Locked, keepException.UserIds),
                    playing,
                    arrStates?.GetValueOrDefault(ArrLookup.Key(unit)) ?? CleanupArrState.Unknown);
                var verdict = CleanupEvaluator.Evaluate(context, unit, facts);
                if (keep(verdict))
                    result.Add(new CleanupEvaluated(unit, verdict));
            }
        }
        return result;
    }

    /// <summary>Zählmenge (D27) mit der Sicht je User aus dem Cache. Gesperrte und Systemuser nie.</summary>
    private async Task<IReadOnlyList<CleanupCountedUser>> CountedUsersAsync(SnugshelfDbContext db, CleanupRuleShape shape, List<Guid> libraryIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var users = await db.Users.AsNoTracking().Where(u => !u.IsSystem && !u.Disabled)
            .Select(u => new CleanupUserFacts(u.Id, u.Name, u.IsGuest, u.Disabled, u.LastActivityAt)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var parallel = shape.Rule.UserSet == CleanupUserSet.Automatic
            ? await (from map in db.ImportAccountMaps.AsNoTracking()
                     join source in db.ImportSources on map.ImportSourceId equals source.Id
                     join library in db.ImportSourceLibraries on source.Id equals library.ImportSourceId
                     where map.UserId != null && source.ParallelMode && source.ArchivedAt == null && libraryIds.Contains(library.LibraryId)
                     select new { library.LibraryId, UserId = map.UserId!.Value }).ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];
        var parallelByLibrary = parallel.GroupBy(p => p.LibraryId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(p => p.UserId).ToHashSet());
        var counted = CleanupUserSetBuilder.Build(shape.Rule, libraryIds, users, shape.Users, parallelByLibrary, now, settings.Cleanup.ActiveUserDays);
        var result = new List<CleanupCountedUser>(counted.Count);
        foreach (var (userId, libraries) in counted)
        {
            if (await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is { } viewer)
                result.Add(new CleanupCountedUser(userId, viewer, libraries));
        }
        return result;
    }

    private static ItemKind[] KindsFor(CleanupScope scope) => scope switch
    {
        CleanupScope.Movie => [ItemKind.Movie],
        CleanupScope.Show => [ItemKind.Show],
        CleanupScope.Season => [ItemKind.Season],
        CleanupScope.Episode => [ItemKind.Episode],
        CleanupScope.MediaVersion => [ItemKind.Movie, ItemKind.Episode],
        _ => [],
    };

    private sealed record ItemRow(Guid Id, Guid LibraryId, Guid? ParentId, ItemKind Kind, string Title, DateTimeOffset AddedAt, DateTimeOffset? ReactivatedAt,
        int? Year, int? Rating, int? EffectiveAgeRating, SeriesStatus? SeriesStatus, int? IndexNumber, int? ParentIndexNumber);

    private static IQueryable<ItemRow> Rows(IQueryable<Item> items) => items.Select(i => new ItemRow(i.Id, i.LibraryId, i.ParentId, i.Kind, i.Title, i.AddedAt,
        i.ReactivatedAt, i.Year, i.Rating, i.EffectiveAgeRating, i.SeriesStatus, i.IndexNumber, i.ParentIndexNumber));

    private static async IAsyncEnumerable<List<ItemRow>> UnitBatchesAsync(SnugshelfDbContext db, CleanupScope scope, List<Guid> libraryIds,
        IReadOnlyCollection<Guid>? itemIds, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var kinds = KindsFor(scope);
        var units = db.Items.AsNoTracking().Where(i => libraryIds.Contains(i.LibraryId) && i.RemovedAt == null && kinds.Contains(i.Kind));
        if (itemIds is not null)
        {
            foreach (var chunk in itemIds.Distinct().Chunk(BatchSize))
            {
                var ids = chunk.ToList();
                var rows = await Rows(units.Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (rows.Count > 0)
                    yield return rows;
            }
            yield break;
        }
        Guid? last = null;
        while (true)
        {
            var page = last is { } after ? units.Where(i => i.Id.CompareTo(after) > 0) : units;
            var rows = await Rows(page.OrderBy(i => i.Id).Take(BatchSize)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (rows.Count == 0)
                yield break;
            yield return rows;
            if (rows.Count < BatchSize)
                yield break;
            last = rows[^1].Id;
        }
    }

    /// <summary>Was ein Batch geladen hat: Einheiten, Historie, kürzlicher Fortschritt (beliebiger User), Zeilen für *arr.</summary>
    private sealed record Batch(
        IReadOnlyList<CleanupUnit> Units,
        IReadOnlyDictionary<(Guid ItemId, Guid UserId), CleanupUserState> States,
        IReadOnlySet<Guid> Recent,
        IReadOnlyDictionary<Guid, ItemRow> Rows);

    /// <summary>
    /// Members of the shared smart collections of <paramref name="libraryIds"/> whose name a <c>collection</c> condition
    /// names, as item id to the name keys (D155 (s)). Personal collections never take part.
    /// </summary>
    private async Task<Dictionary<Guid, HashSet<string>>> SmartMembersAsync(SnugshelfDbContext db, CleanupConditionNode conditions, List<Guid> libraryIds,
        CancellationToken cancellationToken)
    {
        var keys = CollectionKeys(conditions).Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<Guid, HashSet<string>>();
        if (keys.Count == 0)
            return result;
        var named = await db.Collections.AsNoTracking()
            .Where(c => c.Kind == CollectionKind.Smart && c.OwnerUserId == null && c.LibraryId != null && libraryIds.Contains(c.LibraryId.Value) && keys.Contains(c.NameKey))
            .Select(c => new { c.Id, c.NameKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var collection in named)
        {
            foreach (var itemId in await smartCollections.MemberItemIdsAsync(db, collection.Id, cancellationToken).ConfigureAwait(false))
            {
                if (!result.TryGetValue(itemId, out var set))
                    result[itemId] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(collection.NameKey);
            }
        }
        return result;
    }

    private static IEnumerable<string> CollectionKeys(CleanupConditionNode node)
    {
        if (node.Children is { } children)
            return children.SelectMany(CollectionKeys);
        if (node.Field != CleanupConditionFields.Collection || node.Value is not { ValueKind: System.Text.Json.JsonValueKind.Array } value)
            return [];
        return [.. value.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => TextKeys.NameKey(e.GetString()!))];
    }

    private static async Task<Batch> LoadBatchAsync(SnugshelfDbContext db, CleanupScope scope, List<ItemRow> unitRows, HashSet<string> fields,
        IReadOnlyList<CleanupCountedUser> users, DateTimeOffset now, int activePlaybackDays, Dictionary<Guid, HashSet<string>>? smart,
        CancellationToken cancellationToken)
    {
        var rows = unitRows.ToDictionary(r => r.Id);
        // Vorfahren (Staffel → Serie), höchstens zwei Ebenen.
        var up = unitRows.Where(r => r.ParentId is not null).Select(r => r.ParentId!.Value).Distinct().ToList();
        for (var level = 0; level < 2 && up.Count > 0; level++)
        {
            var parents = await ChunkedAsync(up, ids => Rows(db.Items.AsNoTracking().Where(i => ids.Contains(i.Id))), cancellationToken).ConfigureAwait(false);
            foreach (var parent in parents)
                rows.TryAdd(parent.Id, parent);
            up = [.. parents.Where(p => p.ParentId is { } id && !rows.ContainsKey(id)).Select(p => p.ParentId!.Value).Distinct()];
        }
        // Nachkommen (Serie → Staffel → Episode), nur nicht entfernte.
        var children = new Dictionary<Guid, List<ItemRow>>();
        if (scope is CleanupScope.Show or CleanupScope.Season)
        {
            var down = unitRows.Select(r => r.Id).ToList();
            for (var level = 0; level < 2 && down.Count > 0; level++)
            {
                var found = await ChunkedAsync(down, ids => Rows(db.Items.AsNoTracking().Where(i => i.ParentId != null && ids.Contains(i.ParentId.Value) && i.RemovedAt == null)),
                    cancellationToken).ConfigureAwait(false);
                foreach (var child in found)
                {
                    rows.TryAdd(child.Id, child);
                    if (!children.TryGetValue(child.ParentId!.Value, out var list))
                        children[child.ParentId.Value] = list = [];
                    list.Add(child);
                }
                down = [.. found.Select(f => f.Id)];
            }
        }
        List<ItemRow> LeavesOf(ItemRow unit) => scope switch
        {
            CleanupScope.Show => [.. children.GetValueOrDefault(unit.Id, []).SelectMany(s => s.Kind == ItemKind.Episode ? [s] : children.GetValueOrDefault(s.Id, []))
                .Where(e => e.Kind == ItemKind.Episode)],
            CleanupScope.Season => [.. children.GetValueOrDefault(unit.Id, []).Where(e => e.Kind == ItemKind.Episode)],
            _ => [unit],
        };
        var leafRows = unitRows.ToDictionary(u => u.Id, LeavesOf);
        var leafIds = leafRows.Values.SelectMany(l => l).Select(l => l.Id).Distinct().ToList();

        // Versionen der Blätter mit Dateien.
        var versionRows = await ChunkedAsync(leafIds, ids => db.MediaVersions.AsNoTracking().Where(v => ids.Contains(v.ItemId) && v.RemovedAt == null)
            .Select(v => new { v.Id, v.ItemId, v.Width, v.Height, v.Bitrate, Files = v.Files.Select(f => new { f.Size, f.LibraryFolderId }).ToList() }),
            cancellationToken).ConfigureAwait(false);
        var versions = versionRows.GroupBy(v => v.ItemId).ToDictionary(g => g.Key, g => g.Select(v => new CleanupVersionSnapshot(v.Id, v.ItemId,
            v.Files.Sum(f => f.Size), v.Width, v.Height, v.Bitrate,
            [.. v.Files.Where(f => f.LibraryFolderId is not null).Select(f => f.LibraryFolderId!.Value).Distinct()])).ToList());

        // Namen nur, wenn eine Bedingung sie braucht (Einheiten und Vorfahren).
        var named = rows.Keys.ToList();
        var genres = fields.Contains(CleanupConditionFields.Genre)
            ? await NamesAsync(named, ids => from l in db.ItemGenres where ids.Contains(l.ItemId) join g in db.Genres on l.GenreId equals g.Id select new NameRow(l.ItemId, g.NameKey), cancellationToken).ConfigureAwait(false)
            : null;
        var tags = fields.Contains(CleanupConditionFields.Tag)
            ? await NamesAsync(named, ids => from l in db.ItemTags where ids.Contains(l.ItemId) join t in db.Tags on l.TagId equals t.Id select new NameRow(l.ItemId, t.NameKey), cancellationToken).ConfigureAwait(false)
            : null;
        var collections = fields.Contains(CleanupConditionFields.Collection)
            ? await NamesAsync(named, ids => from l in db.ItemCollections
                                             where ids.Contains(l.ItemId)
                                             join c in db.Collections on l.CollectionId equals c.Id
                                             where c.Kind == CollectionKind.Tmdb || c.OwnerUserId == null
                                             select new NameRow(l.ItemId, c.NameKey), cancellationToken).ConfigureAwait(false)
            : null;
        if (collections is not null && smart is { Count: > 0 })
        {
            foreach (var id in named)
            {
                if (!smart.TryGetValue(id, out var keys))
                    continue;
                var merged = new HashSet<string>(keys, StringComparer.Ordinal);
                if (collections.TryGetValue(id, out var linked))
                    merged.UnionWith(linked);
                collections[id] = merged;
            }
        }

        DateTimeOffset? Reactivated(Guid id)
        {
            DateTimeOffset? max = null;
            for (Guid? current = id; current is { } c && rows.TryGetValue(c, out var row); current = row.ParentId)
            {
                if (row.ReactivatedAt is { } at && (max is null || at > max))
                    max = at;
            }
            return max;
        }

        var snapshots = new Dictionary<Guid, CleanupItemSnapshot>();
        CleanupItemSnapshot Snapshot(ItemRow row)
        {
            if (snapshots.TryGetValue(row.Id, out var known))
                return known;
            return snapshots[row.Id] = new CleanupItemSnapshot(row.Id, row.LibraryId, row.Kind, row.Title, row.AddedAt, Reactivated(row.Id), row.Year,
                row.Rating, row.EffectiveAgeRating, row.SeriesStatus, genres?.GetValueOrDefault(row.Id), tags?.GetValueOrDefault(row.Id),
                collections?.GetValueOrDefault(row.Id), versions.GetValueOrDefault(row.Id));
        }

        var units = new List<CleanupUnit>();
        foreach (var unitRow in unitRows)
        {
            var item = Snapshot(unitRow);
            var ancestors = new List<CleanupItemSnapshot>();
            for (var parent = unitRow.ParentId; parent is { } p && rows.TryGetValue(p, out var parentRow); parent = parentRow.ParentId)
                ancestors.Add(Snapshot(parentRow));
            var leaves = leafRows[unitRow.Id].Select(Snapshot).ToList();
            if (scope == CleanupScope.MediaVersion)
            {
                foreach (var version in item.ActiveVersions)
                    units.Add(new CleanupUnit(item, leaves, ancestors, version));
            }
            else
            {
                units.Add(new CleanupUnit(item, leaves, ancestors));
            }
        }

        // Historie der Zählmenge an Blättern und Einheiten (eigene Bewertung), Events nach einer Reaktivierung.
        var stateIds = leafIds.Concat(unitRows.Select(u => u.Id)).Distinct().ToList();
        var userIds = users.Select(u => u.UserId).ToList();
        var states = new Dictionary<(Guid, Guid), CleanupUserState>();
        if (userIds.Count > 0)
        {
            var stateRows = await ChunkedAsync(stateIds, ids => db.UserItemStates.AsNoTracking().Where(s => ids.Contains(s.ItemId) && userIds.Contains(s.UserId))
                .Select(s => new { s.ItemId, s.UserId, s.Watched, s.WatchedChangedAt, s.LastPlayedAt, s.PlayCount, s.Rating }), cancellationToken).ConfigureAwait(false);
            var reactivatedLeaves = leafIds.Where(id => snapshots[id].ReactivatedAt is not null).ToList();
            var plays = new Dictionary<(Guid, Guid), int>();
            if (reactivatedLeaves.Count > 0 && fields.Contains(CleanupConditionFields.PlayCount))
            {
                var events = await ChunkedAsync(reactivatedLeaves, ids => db.PlayEvents.AsNoTracking()
                    .Where(e => e.ItemId != null && ids.Contains(e.ItemId.Value) && userIds.Contains(e.UserId))
                    .Select(e => new { ItemId = e.ItemId!.Value, e.UserId, e.PlayedAt }), cancellationToken).ConfigureAwait(false);
                foreach (var e in events.Where(e => e.PlayedAt > snapshots[e.ItemId].ReactivatedAt))
                    plays[(e.ItemId, e.UserId)] = plays.GetValueOrDefault((e.ItemId, e.UserId)) + 1;
            }
            foreach (var s in stateRows)
            {
                int? after = snapshots.TryGetValue(s.ItemId, out var snap) && snap.ReactivatedAt is not null ? plays.GetValueOrDefault((s.ItemId, s.UserId)) : null;
                states[(s.ItemId, s.UserId)] = new CleanupUserState(s.Watched, s.WatchedChangedAt, s.LastPlayedAt, s.PlayCount, s.Rating, after);
            }
        }

        // „Aktiv in Wiedergabe“: Fortschritt eines beliebigen Users in den letzten ActivePlaybackDays (D30, ruhende Sessions zählen nicht).
        var cutoff = now.AddDays(-activePlaybackDays);
        var recent = (await ChunkedAsync(stateIds, ids => db.UserItemStates.AsNoTracking()
            .Where(s => ids.Contains(s.ItemId) && s.LastPlayedAt != null && s.LastPlayedAt >= cutoff).Select(s => s.ItemId), cancellationToken).ConfigureAwait(false))
            .ToHashSet();

        return new Batch(units, states, recent, rows);
    }

    private sealed record NameRow(Guid ItemId, string Key);

    private static async Task<Dictionary<Guid, IReadOnlySet<string>>> NamesAsync(List<Guid> itemIds, Func<List<Guid>, IQueryable<NameRow>> query,
        CancellationToken cancellationToken)
    {
        var rows = await ChunkedAsync(itemIds, query, cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(r => r.Key).ToHashSet(StringComparer.Ordinal));
    }

    private static async Task<List<T>> ChunkedAsync<T>(IReadOnlyCollection<Guid> ids, Func<List<Guid>, IQueryable<T>> query, CancellationToken cancellationToken)
    {
        var result = new List<T>();
        foreach (var chunk in ids.Chunk(BatchSize))
            result.AddRange(await query([.. chunk]).ToListAsync(cancellationToken).ConfigureAwait(false));
        return result;
    }

    /// <summary>
    /// <c>inArrMonitored</c> per unit by owner (D145): one ownership snapshot per kind and call, queries = the present files of
    /// the unit with the external ids of its top item. Monitored when any owning entry is monitored at the unit's level:
    /// movie and show from the snapshot's bulk call (no further request), season via <c>GetMonitoredAsync</c>
    /// once per instance and batch, episode via <c>GetEpisodesAsync</c> once per series. No file owned (all <c>None</c>, or
    /// no file) = not monitored; no owner monitored while a file is <c>Unknown</c>/<c>Ambiguous</c> or an owner cannot be
    /// asked = unknown (trifft nicht).
    /// </summary>
    private sealed class ArrLookup(IArrOwnership ownership, IArrClient arr, IReadOnlyDictionary<Guid, ArrKind?> kindByLibrary)
    {
        private readonly Dictionary<ArrKind, IArrOwnershipSnapshot> _snapshots = [];
        private readonly Dictionary<Guid, IArrOwnershipSnapshot> _snapshotOf = [];
        private readonly Dictionary<(Guid Instance, int Series), Dictionary<(int Season, int Episode), bool>?> _episodes = [];

        public async Task<Dictionary<(Guid ItemId, Guid? VersionId), CleanupArrState>> ResolveAsync(SnugshelfDbContext db, Batch batch,
            CancellationToken cancellationToken)
        {
            Guid TopOf(Guid id)
            {
                var current = batch.Rows[id];
                while (current.ParentId is { } parent && batch.Rows.TryGetValue(parent, out var row))
                    current = row;
                return current.Id;
            }
            var tops = batch.Units.Select(u => TopOf(u.Item.Id)).Distinct().ToList();
            var external = (await ChunkedAsync(tops, ids => db.ExternalIds.AsNoTracking().Where(e => ids.Contains(e.ItemId)).Select(e => new { e.ItemId, e.Provider, e.Value }),
                cancellationToken).ConfigureAwait(false)).ToLookup(e => e.ItemId);
            var versionIds = batch.Units.SelectMany(u => u.Versions).Select(v => v.Id).Distinct().ToList();
            var paths = (await ChunkedAsync(versionIds, ids => db.MediaFiles.AsNoTracking().Where(f => ids.Contains(f.MediaVersionId) && f.MissingSince == null)
                .Select(f => new { f.MediaVersionId, f.Path }), cancellationToken).ConfigureAwait(false)).ToLookup(f => f.MediaVersionId, f => f.Path);

            var owners = new Dictionary<(Guid, Guid?), List<(Guid Instance, int Entry)>>();
            var unclear = new HashSet<(Guid, Guid?)>();
            foreach (var unit in batch.Units)
                owners[Key(unit)] = [];
            foreach (var byKind in batch.Units.GroupBy(u => kindByLibrary.GetValueOrDefault(u.Item.LibraryId)))
            {
                if (byKind.Key is not { } kind)
                    continue;
                var queries = new List<ArrOwnershipQuery>();
                var unitOf = new List<(Guid, Guid?)>();
                foreach (var unit in byKind)
                {
                    var ids = external[TopOf(unit.Item.Id)].ToDictionary(e => e.Provider, e => e.Value, StringComparer.Ordinal);
                    foreach (var path in unit.Versions.SelectMany(v => paths[v.Id]))
                    {
                        queries.Add(new ArrOwnershipQuery(path, ids));
                        unitOf.Add(Key(unit));
                    }
                }
                if (queries.Count == 0)
                    continue;
                if (!_snapshots.TryGetValue(kind, out var snapshot))
                {
                    _snapshots[kind] = snapshot = await ownership.LoadAsync(kind, cancellationToken).ConfigureAwait(false);
                    foreach (var info in snapshot.Instances)
                        _snapshotOf[info.InstanceId] = snapshot;
                }
                var resolved = await snapshot.ResolveAsync(queries, cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < resolved.Count; i++)
                {
                    if (resolved[i] is { Status: ArrOwnershipStatus.Owned, InstanceId: { } instance, EntryId: { } entry })
                        owners[unitOf[i]].Add((instance, entry));
                    else if (resolved[i].Status is ArrOwnershipStatus.Unknown or ArrOwnershipStatus.Ambiguous)
                        unclear.Add(unitOf[i]);
                }
            }

            // Seasons first, one GetMonitoredAsync per instance for the whole batch.
            var seasonRefs = new Dictionary<Guid, HashSet<ArrEntryRef>>();
            foreach (var unit in batch.Units.Where(u => u.Item.Kind == ItemKind.Season))
            {
                if (batch.Rows[unit.Item.Id].IndexNumber is not { } season)
                    continue;
                foreach (var (instance, entry) in owners[Key(unit)].Distinct())
                {
                    if (!seasonRefs.TryGetValue(instance, out var refs))
                        seasonRefs[instance] = refs = [];
                    refs.Add(new ArrEntryRef(ArrEntryKind.Season, entry, season));
                }
            }
            var seasonStates = new Dictionary<(Guid Instance, int Series, int Season), bool?>();
            foreach (var (instance, refs) in seasonRefs)
            {
                var answer = await arr.GetMonitoredAsync(instance, [.. refs], cancellationToken).ConfigureAwait(false);
                foreach (var entry in refs)
                {
                    seasonStates[(instance, entry.Id, entry.SeasonNumber!.Value)] = answer.IsOk
                        ? answer.Value!.FirstOrDefault(s => s.Entry.Id == entry.Id && s.Entry.SeasonNumber == entry.SeasonNumber)?.Monitored == true
                        : answer.Status == ArrCallStatus.NotFound ? false : null;
                }
            }

            var result = new Dictionary<(Guid, Guid?), CleanupArrState>();
            foreach (var unit in batch.Units)
            {
                var states = new List<bool?>();
                var row = batch.Rows[unit.Item.Id];
                foreach (var (instance, entry) in owners[Key(unit)].Distinct())
                {
                    switch (unit.Item.Kind)
                    {
                        case ItemKind.Movie or ItemKind.Show:
                            states.Add(_snapshotOf.TryGetValue(instance, out var owning) ? owning.IsMonitored(instance, entry) : null);
                            break;
                        case ItemKind.Season when row.IndexNumber is { } season:
                            states.Add(seasonStates.GetValueOrDefault((instance, entry, season)));
                            break;
                        case ItemKind.Episode when row.IndexNumber is { } episode && (row.ParentIndexNumber ?? SeasonOf(batch, row)) is { } season:
                            var episodes = await EpisodesAsync(instance, entry, cancellationToken).ConfigureAwait(false);
                            states.Add(episodes is null ? null : episodes.GetValueOrDefault((season, episode)));
                            break;
                        default:
                            states.Add(false);
                            break;
                    }
                }
                result[Key(unit)] = states.Contains(true) ? CleanupArrState.Of(true)
                    : states.Contains(null) || unclear.Contains(Key(unit)) ? CleanupArrState.Unknown
                    : CleanupArrState.Of(false);
            }
            return result;
        }

        public static (Guid ItemId, Guid? VersionId) Key(CleanupUnit unit) => (unit.Item.Id, unit.Version?.Id);

        private static int? SeasonOf(Batch batch, ItemRow episode) =>
            episode.ParentId is { } parent && batch.Rows.TryGetValue(parent, out var season) && season.Kind == ItemKind.Season ? season.IndexNumber : null;

        private async Task<Dictionary<(int Season, int Episode), bool>?> EpisodesAsync(Guid instance, int series, CancellationToken cancellationToken)
        {
            if (_episodes.TryGetValue((instance, series), out var known))
                return known;
            var listed = await arr.GetEpisodesAsync(instance, series, cancellationToken).ConfigureAwait(false);
            Dictionary<(int, int), bool>? map = listed.IsOk
                ? listed.Value!.GroupBy(e => (e.SeasonNumber, e.EpisodeNumber)).ToDictionary(g => g.Key, g => g.Any(e => e.Monitored))
                : listed.Status == ArrCallStatus.NotFound ? [] : null;
            return _episodes[(instance, series)] = map;
        }
    }
}
