using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Refresh;

/// <summary>Ein Hinweis aus dem Refresh, den der Job nach dem Commit anlegt (D67 Punkt 7).</summary>
public sealed record RefreshNotice(AdminNoticeSeverity Severity, string Code, string Scope, string Message);

/// <summary>
/// Wie der Job den Refresh eines Items aufruft: <see cref="Explicit"/> bei <c>TargetType=Item</c> (manueller Refresh,
/// Fix-Match), <see cref="HeldLocks"/> = die schon gehaltenen Lock-Schlüssel (immer <c>scan:{lib}</c>).
/// </summary>
public sealed record RefreshRequest(bool Explicit, IReadOnlySet<string> HeldLocks)
{
    /// <summary>
    /// Set while the refresh runs in the caller's transaction: what the caller runs once that transaction ended, committed
    /// or rolled back (<see cref="IDefersFailureNotices"/>).
    /// </summary>
    public ICollection<Action>? AfterTransaction { get; init; }
}

/// <summary>
/// Zusammenführen beim Match (D67, DATA_MODEL „Entfernte Items“): Das neue Item (Quelle) geht im entfernten oder
/// fehlenden Item (Ziel) mit derselben sicheren externen ID auf. Läuft im Refresh, nach <c>RemoteAsync</c> und vor dem
/// Schreiben der Metadaten, je Item in dessen Transaktion. Danach refresht der Lauf das Ziel neu.
/// </summary>
public sealed partial class MetadataRefresher
{
    /// <summary>
    /// Umzugsfenster (D67 Punkt 3): Die Quelle darf bis zu 24 h vor dem Fehlen des Ziels entstanden sein („erst kopieren,
    /// dann löschen“ über zwei Scans). Keine Einstellung (neue Einstellungen gehören in eine Welle 0).
    /// </summary>
    public static readonly TimeSpan MoveWindow = TimeSpan.FromHours(24);

    public const string ReactivatedNotice = "metadata.reactivated";
    public const string AmbiguousNotice = "metadata.reactivate_ambiguous";

    /// <summary>Zustand der Dateien eines Items samt Nachkommen (nur Versionen ohne <c>RemovedAt</c>).</summary>
    private sealed record TreeFiles(bool HasFiles, bool AnyPresent, DateTimeOffset? LatestMissing);

    private sealed record Candidate(Item Item, TreeFiles Files, Dictionary<string, string> Ids, Dictionary<string, string> Safe);

    /// <summary>
    /// Sichere IDs aus den eigenen Dateien (D67 Punkt 2): NFO (<paramref name="local"/>, vor TMDB) und die Pfad-Tags der
    /// obersten Ebene vorhandener Dateien. Pfad-Tags ergänzen zugleich <paramref name="local"/> (NFO gewinnt), damit der
    /// Match sie wie NFO-IDs nutzt.
    /// </summary>
    private async Task<(Dictionary<string, string> Safe, ParsedItem? Parsed)> SafeIdsAsync(
        Run run, Item item, Dictionary<string, string> fileIds, CancellationToken cancellationToken)
    {
        var safe = new Dictionary<string, string>(StringComparer.Ordinal);
        AddIdentityIds(run.IdentityKeys, safe, fileIds);
        var path = await PathTagsAsync(run, item.Id, cancellationToken).ConfigureAwait(false);
        foreach (var (provider, value) in path.Tags)
        {
            safe.TryAdd(provider, value);
            fileIds.TryAdd(provider, value);
        }
        return (safe, path.Parsed);
    }

    /// <summary>
    /// IDs aus Tags wie <c>{tmdb-603}</c> über <c>ILibraryTypeHandler.ParsePath</c> der Bibliothek, Ebene 0, je vorhandener
    /// Datei des Items samt Nachkommen (nach Pfad, der erste Wert je Anbieter gilt). Dazu Ebene 0 der ersten Datei, nach
    /// deren Titel und Jahr der Refresh sucht (D119).
    /// </summary>
    private async Task<(Dictionary<string, string> Tags, ParsedItem? Parsed)> PathTagsAsync(Run run, Guid itemId, CancellationToken cancellationToken)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        ParsedItem? first = null;
        if (handlers.FirstOrDefault(h => h.LibraryType == run.Library.Type) is not { } handler)
            return (tags, first);
        var db = run.Db;
        var tree = await TreeIdsAsync(db, itemId, cancellationToken).ConfigureAwait(false);
        var files = await (from f in db.MediaFiles.AsNoTracking()
                           join v in db.MediaVersions on f.MediaVersionId equals v.Id
                           join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                           where tree.Contains(v.ItemId) && v.RemovedAt == null && f.MissingSince == null
                           orderby f.Path
                           select new { f.Path, Folder = folder.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(file.Folder, file.Path).Replace(Path.DirectorySeparatorChar, '/');
            if (handler.ParsePath(relative) is not { Hierarchy.Count: > 0 } parsed)
                continue;
            first ??= parsed.Hierarchy[0];
            if (parsed.Hierarchy[0].ExternalIds is not { } ids)
                continue;
            foreach (var (provider, value) in ids)
            {
                if (run.IdentityKeys.Contains(provider, StringComparer.Ordinal))
                    tags.TryAdd(provider, value);
            }
        }
        return (tags, first);
    }

    /// <summary>
    /// Sucht nach D67 Punkt 3 genau ein Gegenstück und führt zusammen. <c>true</c>: zusammengeführt, das Ziel ist schon neu
    /// refresht, der Aufrufer schreibt nichts mehr (oder <see cref="Run.LocksRequired"/> ist gesetzt, dann rollt der Job zurück).
    /// </summary>
    private async Task<bool> TryMergeAsync(
        Run run, Item item, IReadOnlyDictionary<string, string> stored, IReadOnlyDictionary<string, string> wanted, Dictionary<string, string> safe,
        IReadOnlySet<string> locked, CancellationToken cancellationToken)
    {
        if (run.Prefetch || run.Merging || item.ParentId is not null || kinds.DiscoverKindOf(item.Kind) is null)
            return false;
        var db = run.Db;
        AddLockedIds(run.IdentityKeys, safe, wanted, locked);
        var files = await TreeFilesAsync(db, item.Id, cancellationToken).ConfigureAwait(false);
        var isSource = item.RemovedAt is null && files.AnyPresent;
        var isTarget = IsTarget(item, files);
        if (!isSource && !isTarget)
            return false;
        var own = Overlay(run.IdentityKeys, stored, safe);

        foreach (var provider in run.IdentityKeys)
        {
            if (!wanted.TryGetValue(provider, out var value))
                continue;
            var libraryId = run.Library.Id;
            var kind = item.Kind;
            var itemId = item.Id;
            var found = await db.Items.AsNoTracking()
                .Where(i => i.LibraryId == libraryId && i.ParentId == null && i.Kind == kind && i.Id != itemId
                    && db.ExternalIds.Any(e => e.ItemId == i.Id && e.Provider == provider && e.Value == value))
                .OrderBy(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var matching = new List<Candidate>();
            foreach (var other in found)
            {
                var otherFiles = await TreeFilesAsync(db, other.Id, cancellationToken).ConfigureAwait(false);
                if (isSource ? !IsTarget(other, otherFiles) : !(other.RemovedAt is null && otherFiles.AnyPresent))
                    continue;
                var otherIds = await IdsAsync(db, other.Id, cancellationToken).ConfigureAwait(false);
                var otherSafe = await OtherSafeIdsAsync(run, other, otherIds, cancellationToken).ConfigureAwait(false);
                // Die gemeinsame ID muss auf mindestens einer Seite sicher sein (D67 Punkt 2).
                if (safe.GetValueOrDefault(provider) != value && otherSafe.GetValueOrDefault(provider) != value)
                    continue;
                matching.Add(new Candidate(other, otherFiles, otherIds, otherSafe));
            }
            if (matching.Count == 0)
                continue;
            if (matching.Count > 1)
            {
                Ambiguous(run, item.Id, notify: true, string.Create(CultureInfo.InvariantCulture,
                    $"'{item.Title}' ({item.Id}) shares {provider} {value} with {matching.Count} items, nothing was merged: {string.Join(", ", matching.Select(m => m.Item.Id))}."));
                return false;
            }

            var match = matching[0];
            var (source, target, targetFiles) = isSource ? (item, match.Item, match.Files) : (match.Item, item, files);
            if (Contradiction(own, Overlay(run.IdentityKeys, match.Ids, match.Safe)) is { } different)
            {
                Ambiguous(run, source.Id, notify: true, string.Create(CultureInfo.InvariantCulture,
                    $"'{source.Title}' ({source.Id}) and '{target.Title}' ({target.Id}) share {provider} {value} but differ in {different}, nothing was merged."));
                return false;
            }
            var missingSince = targetFiles.LatestMissing ?? target.RemovedAt!.Value;
            if (source.CreatedAt < missingSince - MoveWindow)
            {
                // Lagen beide länger nebeneinander, ist es „Versionen zusammenführen“ (M2). Nach einem Scan nur im Zähler.
                Ambiguous(run, source.Id, notify: run.Request.Explicit, string.Create(CultureInfo.InvariantCulture,
                    $"'{source.Title}' ({source.Id}) was created more than 24 h before '{target.Title}' ({target.Id}) went missing, nothing was merged."));
                return false;
            }
            var sourceSafe = isSource ? safe : match.Safe;
            var sourceLocked = LockedFields.Read(source.LockedFields).Contains(LockedFields.ExternalIds);
            return await MergeAsync(run, MergeMode.Reactivate, source.Id, target.Id, sourceSafe, sourceLocked, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>Fix-Match: alle gespeicherten IDs zählen als sicher, auch die TMDB-Querverweise, die der Refresh dazu ergänzt hat.</summary>
    private static void AddLockedIds(
        IReadOnlyList<string> identity, Dictionary<string, string> safe, IReadOnlyDictionary<string, string> wanted, IReadOnlySet<string> locked)
    {
        if (locked.Contains(LockedFields.ExternalIds))
            AddIdentityIds(identity, safe, wanted);
    }

    private static bool IsTarget(Item item, TreeFiles files) => item.RemovedAt is not null || (files.HasFiles && !files.AnyPresent);

    private static void Ambiguous(Run run, Guid scopeItemId, bool notify, string message)
    {
        run.Ambiguous++;
        if (notify)
            run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Warning, AmbiguousNotice, ItemScope(scopeItemId), message));
    }

    private static string ItemScope(Guid itemId) => "item:" + itemId.ToString("D");

    /// <summary>Übernimmt aus <paramref name="ids"/> nur die Identitäts-Anbieter nach <paramref name="safe"/> (überschreibt).</summary>
    private static void AddIdentityIds(IReadOnlyList<string> identity, Dictionary<string, string> safe, IEnumerable<KeyValuePair<string, string>> ids)
    {
        foreach (var (provider, value) in ids)
        {
            if (identity.Contains(provider, StringComparer.Ordinal))
                safe[provider] = value;
        }
    }

    private static Dictionary<string, string> Overlay(
        IReadOnlyList<string> identity, IReadOnlyDictionary<string, string> ids, IReadOnlyDictionary<string, string> safe)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (provider, value) in ids)
        {
            if (identity.Contains(provider, StringComparer.Ordinal))
                result[provider] = value;
        }
        foreach (var (provider, value) in safe)
            result[provider] = value;
        return result;
    }

    /// <summary>Ein Anbieter, für den beide Seiten eine ID haben, aber verschiedene.</summary>
    private static string? Contradiction(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.FirstOrDefault(x => b.TryGetValue(x.Key, out var other) && other != x.Value).Key;

    /// <summary>
    /// Sichere IDs der Gegenseite: alle gespeicherten bei gesperrtem <c>externalIds</c>, dazu NFO und Pfad-Tags ihrer
    /// vorhandenen Dateien (beim Rückweg prüft die Quelle so ihre eigenen Dateien).
    /// </summary>
    private async Task<Dictionary<string, string>> OtherSafeIdsAsync(Run run, Item other, Dictionary<string, string> ids, CancellationToken cancellationToken)
    {
        var safe = new Dictionary<string, string>(StringComparer.Ordinal);
        var db = run.Db;
        var tree = await TreeIdsAsync(db, other.Id, cancellationToken).ConfigureAwait(false);
        var present = await ActiveVersions(db, tree).SelectMany(v => v.Files)
            .Where(f => f.MissingSince == null)
            .OrderBy(f => f.Path).Select(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (present.Count > 0)
        {
            var isSeries = kinds.Is(other.Kind, ItemKindRole.Series);
            var folder = isSeries ? ShowFolders.ShowFolder(present) : null;
            foreach (var entry in run.Entries.Where(e => e.ReadsFiles && e.Info.Serves(other.Kind.Value)))
            {
                if (isSeries && folder is null)
                    break;
                if (await FileItemAsync(run, entry, other, isSeries ? [] : [present[0]], folder is null ? [] : [folder], cancellationToken).ConfigureAwait(false) is { } record)
                    AddIdentityIds(run.IdentityKeys, safe, record.ExternalIds.Where(i => !safe.ContainsKey(i.Key)));
            }
            foreach (var (provider, value) in (await PathTagsAsync(run, other.Id, cancellationToken).ConfigureAwait(false)).Tags)
                safe.TryAdd(provider, value);
        }
        if (LockedFields.Read(other.LockedFields).Contains(LockedFields.ExternalIds))
            AddIdentityIds(run.IdentityKeys, safe, ids);
        return safe;
    }

    /// <summary>Wozu zusammengeführt wird: Reaktivierung beim Match (D67) oder zwei aktive Items als Versionen (D75).</summary>
    private enum MergeMode
    {
        Reactivate,
        Versions,
    }

    /// <summary>
    /// Gemeinsamer Kern von D67 und D75 (D67 Punkt 4 bis 6): Paare und <c>Reparented</c> bestimmen, Locks und
    /// <c>CheckAsync</c> der Teilnehmer, Versionen und Kinder ans Ziel, <c>ApplyAsync</c>, Speichern, Quell-Items von den
    /// Blättern zur Wurzel löschen, Grabsteine für lange fehlende Versionen des Ziels, Ziel neu refreshen. Unterschied je
    /// <paramref name="mode"/>: bei <see cref="MergeMode.Versions"/> gilt das frühere <c>AddedAt</c> je Paar, Hinweis und
    /// Zähler sind die der Versionen. Wurzeln ohne <c>RemovedAt</c> behalten <c>ReactivatedAt</c> in beiden Fällen.
    /// </summary>
    private async Task<bool> MergeAsync(
        Run run, MergeMode mode, Guid sourceId, Guid targetId, IReadOnlyDictionary<string, string> sourceSafe, bool sourceLocked,
        CancellationToken cancellationToken)
    {
        var db = run.Db;
        var sourceTree = await TreeAsync(db, sourceId, cancellationToken).ConfigureAwait(false);
        var targetTree = await TreeAsync(db, targetId, cancellationToken).ConfigureAwait(false);
        var source = sourceTree[0];
        var target = targetTree[0];

        // Paare (Wurzel, Staffeln, Episoden) und Kinder ohne Gegenstück, nur lesend.
        var pairs = new List<(Item From, Item Into)> { (source, target) };
        var reparented = new List<(Item Child, Item Parent)>();
        var seasonPairs = new List<(Item From, Item Into)>();
        var episodePairs = new List<(Item From, Item Into)>();
        foreach (var child in ChildrenOf(sourceTree, source))
        {
            var twin = kinds.Is(child.Kind, ItemKindRole.SeriesGroup) ? Twin(ChildrenOf(targetTree, target), child) : null;
            if (twin is null)
            {
                reparented.Add((child, target));
                continue;
            }
            seasonPairs.Add((child, twin));
            foreach (var episode in ChildrenOf(sourceTree, child))
            {
                if (Twin(ChildrenOf(targetTree, twin), episode) is { } episodeTwin)
                    episodePairs.Add((episode, episodeTwin));
                else
                    reparented.Add((episode, twin));
            }
        }
        pairs.AddRange(seasonPairs);
        pairs.AddRange(episodePairs);
        var merge = new ItemMerge(run.Library.Id, [.. pairs.Select(p => new ItemMergePair(p.From.Id, p.Into.Id))], [.. reparented.Select(r => r.Child.Id)]);

        // Locks der Teilnehmer vor BeginTransaction (D67 Punkt 6): Fehlt einer, rollt der Job zurück und wiederholt das Item.
        var keys = new List<string>();
        foreach (var participant in participants)
            keys.AddRange(await participant.LockKeysAsync(db, merge, cancellationToken).ConfigureAwait(false));
        var missing = keys.Distinct(StringComparer.Ordinal).Where(k => !run.Request.HeldLocks.Contains(k)).ToList();
        if (missing.Count > 0)
        {
            var scanRank = JobLockKeys.Rank(JobLockKeys.Scan(run.Library.Id));
            if (missing.Any(k => JobLockKeys.Rank(k) <= scanRank))
                throw new InvalidOperationException($"Merge participants may only ask for locks ranked above scan:{{lib}}: {string.Join(", ", missing)}.");
            run.LocksRequired.AddRange(missing);
            return true;
        }
        foreach (var participant in participants)
        {
            if (await participant.CheckAsync(db, merge, cancellationToken).ConfigureAwait(false) is { } refusal)
            {
                if (mode == MergeMode.Versions)
                    run.VersionsAmbiguous++;
                else
                    run.Ambiguous++;
                run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Warning, refusal.Code, ItemScope(source.Id), string.Create(CultureInfo.InvariantCulture,
                    $"'{source.Title}' ({source.Id}) was not merged into '{target.Title}' ({target.Id}): {refusal.Message}")));
                return false;
            }
        }

        // Versionen ans Ziel, Kinder ohne Gegenstück umhängen.
        var into = pairs.ToDictionary(p => p.From.Id, p => p.Into.Id);
        var fromIds = into.Keys.ToList();
        foreach (var version in await db.MediaVersions.Where(v => fromIds.Contains(v.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            version.ItemId = into[version.ItemId];
        foreach (var (child, parent) in reparented)
        {
            child.ParentId = parent.Id;
            if (kinds.Is(child.Kind, ItemKindRole.SeriesEntry))
                child.ParentIndexNumber = parent.IndexNumber;
        }
        foreach (var participant in participants)
            await participant.ApplyAsync(db, merge, cancellationToken).ConfigureAwait(false);

        // IDs des Ziels bleiben, die sichere Menge der Quelle ergänzt fehlende Anbieter, die Sperre geht mit (D67 Punkt 5).
        var targetIds = await IdsAsync(db, target.Id, cancellationToken).ConfigureAwait(false);
        foreach (var (provider, value) in sourceSafe.Where(s => !targetIds.ContainsKey(s.Key)))
            db.ExternalIds.Add(new ExternalId { ItemId = target.Id, Provider = provider, Value = value });
        if (sourceLocked)
        {
            var targetLocked = LockedFields.Read(target.LockedFields);
            if (targetLocked.Add(LockedFields.ExternalIds))
                target.LockedFields = LockedFields.Write(targetLocked);
        }
        if (mode == MergeMode.Versions)
        {
            // Beide bestanden: das frühere AddedAt je Paar (D75), samt Herkunft.
            foreach (var (from, intoItem) in pairs.Where(p => p.From.AddedAt < p.Into.AddedAt))
                (intoItem.AddedAt, intoItem.AddedAtSource, intoItem.AddedAtProvider) = (from.AddedAt, from.AddedAtSource, from.AddedAtProvider);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        run.Obsolete.AddRange(await db.ItemImages.AsNoTracking().Where(i => fromIds.Contains(i.ItemId)).Select(i => i.Path)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        foreach (var level in new List<(Item From, Item Into)>[] { episodePairs, seasonPairs, [(source, target)] })
        {
            var ids = level.Select(p => p.From.Id).ToList();
            if (ids.Count > 0)
                await db.Items.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var (from, _) in pairs)
            db.Entry(from).State = EntityState.Detached;

        // Ziel und Kinder mit vorhandener Datei verlieren RemovedAt, Eltern folgen. Umzug oder Reaktivierung je Item.
        var created = pairs.ToDictionary(p => p.Into.Id, p => p.From.CreatedAt);
        var tree = await TreeAsync(db, target.Id, cancellationToken).ConfigureAwait(false);
        var treeIds = tree.Select(i => i.Id).ToList();
        // Versionen des Ziels, deren Dateien alle länger als die Frist fehlen, werden Grabstein (D75, D79 Punkt 4).
        await MediaVersionTombstones.ApplyAsync(db, treeIds, run.Now - TimeSpan.FromDays(settings.Library.MissingGraceDays), run.Now, cancellationToken)
            .ConfigureAwait(false);
        var present = (await (from f in db.MediaFiles.AsNoTracking()
                              join v in db.MediaVersions on f.MediaVersionId equals v.Id
                              where treeIds.Contains(v.ItemId) && v.RemovedAt == null && f.MissingSince == null
                              select v.ItemId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        foreach (var node in tree.OrderByDescending(i => Depth(tree, i)))
        {
            var active = present.Contains(node.Id) || ChildrenOf(tree, node).Any(c => c.RemovedAt is null);
            if (!active || node.RemovedAt is not { } removedAt)
                continue;
            var since = created.GetValueOrDefault(node.Id, source.CreatedAt);
            if (since > removedAt)
                node.ReactivatedAt = since < run.Now ? since : run.Now;
            node.RemovedAt = null;
        }

        run.Merged.AddRange(fromIds);
        run.MergedPairs.AddRange(merge.Pairs.Select(p => new MergedItem(p.FromItemId, p.IntoItemId)));
        run.Reactivated.AddRange(treeIds);
        if (!run.Changed.Contains(target.Id))
            run.Changed.Add(target.Id);
        var via = string.Join(", ", sourceSafe.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + " " + s.Value));
        if (mode == MergeMode.Reactivate)
        {
            run.ReactivatedCount++;
            run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Info, ReactivatedNotice, ItemScope(source.Id), string.Create(CultureInfo.InvariantCulture,
                $"'{source.Title}' ({source.Id}) was merged into '{target.Title}' ({target.Id}) over {via}. The item keeps the id {target.Id}.")));
        }
        else
        {
            run.VersionsMerged++;
            run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Info, VersionsMergedNotice, ItemScope(source.Id), string.Create(CultureInfo.InvariantCulture,
                $"'{source.Title}' ({source.Id}) was merged into '{target.Title}' ({target.Id}) as another version over {via}. The item keeps the id {target.Id}.")));
        }

        // Neu mit dem Ziel: lädt Kinder, Dateien und IDs frisch, setzt EffectiveAgeRating aller Nachkommen (D67 Punkt 4).
        run.Merging = true;
        if (kinds.Is(target.Kind, ItemKindRole.Series))
            await RefreshShowAsync(run, target, cancellationToken).ConfigureAwait(false);
        else
            await RefreshMovieAsync(run, target, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Gegenstück gleicher Art und Nummer, vorhandene vor entfernten.</summary>
    private static Item? Twin(IEnumerable<Item> candidates, Item child) =>
        child.IndexNumber is not { } number ? null
            : candidates.Where(c => c.Kind == child.Kind && c.IndexNumber == number).OrderBy(c => c.RemovedAt is not null).ThenBy(c => c.Id).FirstOrDefault();

    private static IEnumerable<Item> ChildrenOf(List<Item> tree, Item parent) => tree.Where(i => i.ParentId == parent.Id).OrderBy(i => i.IndexNumber).ThenBy(i => i.Id);

    private static int Depth(List<Item> tree, Item item)
    {
        var depth = 0;
        for (var current = item; current.ParentId is { } parent && tree.FirstOrDefault(i => i.Id == parent) is { } next; current = next)
            depth++;
        return depth;
    }

    /// <summary>Das Item (zuerst) und seine Nachkommen, getrackt.</summary>
    private static async Task<List<Item>> TreeAsync(SnugshelfDbContext db, Guid rootId, CancellationToken cancellationToken)
    {
        var root = await db.Items.SingleAsync(i => i.Id == rootId, cancellationToken).ConfigureAwait(false);
        var tree = new List<Item> { root };
        var level = new List<Guid> { rootId };
        for (var depth = 0; depth < 4 && level.Count > 0; depth++)
        {
            var parents = level;
            var children = await db.Items.Where(i => i.ParentId != null && parents.Contains(i.ParentId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            tree.AddRange(children);
            level = [.. children.Select(c => c.Id)];
        }
        return tree;
    }

    private static async Task<List<Guid>> TreeIdsAsync(SnugshelfDbContext db, Guid rootId, CancellationToken cancellationToken)
    {
        var ids = new List<Guid> { rootId };
        var level = new List<Guid> { rootId };
        for (var depth = 0; depth < 4 && level.Count > 0; depth++)
        {
            var parents = level;
            level = await db.Items.AsNoTracking().Where(i => i.ParentId != null && parents.Contains(i.ParentId.Value)).Select(i => i.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            ids.AddRange(level);
        }
        return ids;
    }

    private static async Task<TreeFiles> TreeFilesAsync(SnugshelfDbContext db, Guid rootId, CancellationToken cancellationToken)
    {
        var tree = await TreeIdsAsync(db, rootId, cancellationToken).ConfigureAwait(false);
        var missing = await ActiveVersions(db, tree).SelectMany(v => v.Files)
            .Select(f => f.MissingSince).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new TreeFiles(missing.Count > 0, missing.Any(m => m is null), missing.Max());
    }
}
