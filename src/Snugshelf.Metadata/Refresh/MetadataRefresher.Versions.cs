using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Versionen zusammenführen (D75, D67 Punkt 3 „was länger nebeneinander bestand“): Zwei aktive Items derselben Bibliothek,
/// oberste Ebene, gleiche <c>Kind</c>, mit derselben externen ID, die auf <b>beiden</b> Seiten sicher ist, werden ein Item
/// mit mehreren Versionen (1080p und 4K in zwei Ordnern, eine Serie über zwei Platten). Läuft im Refresh direkt nach der
/// Prüfung aus D67 und nur, wenn die nicht zusammengeführt hat, über denselben Kern <c>MergeAsync</c>.
/// </summary>
public sealed partial class MetadataRefresher
{
    public const string VersionsMergedNotice = "metadata.versions_merged";
    public const string VersionsAmbiguousNotice = "metadata.versions_ambiguous";
    public const string VersionsUnconfirmedNotice = "metadata.versions_unconfirmed";

    /// <summary>
    /// Sucht genau ein anderes aktives Item mit derselben ID (erster Anbieter mit Treffern in der Reihenfolge <c>tmdb</c>,
    /// <c>imdb</c>, <c>tvdb</c>, über die gespeicherten IDs der Gegenseite) und führt zusammen, wenn beide Seiten eine
    /// gemeinsame sichere ID haben und keine ID widerspricht. Ziel nach V-2: per Fix-Match gesperrt, sonst das frühere
    /// <c>CreatedAt</c>, dann die kleinere Id. <c>true</c> wie bei <see cref="TryMergeAsync"/>.
    /// </summary>
    private async Task<bool> TryMergeVersionsAsync(
        Run run, Item item, IReadOnlyDictionary<string, string> stored, IReadOnlyDictionary<string, string> wanted, Dictionary<string, string> safe,
        IReadOnlySet<string> locked, CancellationToken cancellationToken)
    {
        if (run.Prefetch || run.Merging || item.ParentId is not null || kinds.DiscoverKindOf(item.Kind) is null || item.RemovedAt is not null)
            return false;
        var db = run.Db;
        AddLockedIds(run.IdentityKeys, safe, wanted, locked);
        if (!(await TreeFilesAsync(db, item.Id, cancellationToken).ConfigureAwait(false)).AnyPresent)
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
                .Where(i => i.LibraryId == libraryId && i.ParentId == null && i.Kind == kind && i.Id != itemId && i.RemovedAt == null
                    && db.ExternalIds.Any(e => e.ItemId == i.Id && e.Provider == provider && e.Value == value))
                .OrderBy(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var active = new List<Candidate>();
            foreach (var other in found)
            {
                // Ganz fehlende Items sind Ziel nach D67, nicht Version.
                var otherFiles = await TreeFilesAsync(db, other.Id, cancellationToken).ConfigureAwait(false);
                if (!otherFiles.AnyPresent)
                    continue;
                var otherIds = await IdsAsync(db, other.Id, cancellationToken).ConfigureAwait(false);
                active.Add(new Candidate(other, otherFiles, otherIds, await OtherSafeIdsAsync(run, other, otherIds, cancellationToken).ConfigureAwait(false)));
            }
            if (active.Count == 0)
                continue;
            var match = active[0];
            if (active.Count > 1)
            {
                // D79: Mehrere Kandidaten gehen nur zusammen, wenn alle gleich sicher sind (jede Seite teilt eine sichere ID
                // mit diesem Item) und sich keine zwei IDs widersprechen. Dann ein Ziel über alle nach V-2, je Refresh ein
                // Paar: Der Lauf über die Bibliothek erreicht die übrigen danach mit genau einem Kandidaten.
                if (!AllEquallySafe(run.IdentityKeys, own, safe, active))
                {
                    VersionsAmbiguous(run, item.Id, string.Create(CultureInfo.InvariantCulture,
                        $"'{item.Title}' ({item.Id}) shares {provider} {value} with {active.Count} other items, no versions were merged: {string.Join(", ", active.Select(m => m.Item.Id))}."));
                    return false;
                }
                var overall = active.Select(a => a.Item).Aggregate(item, (a, b) => VersionTarget(a, b).Target);
                match = overall.Id == item.Id ? active[0] : active.Single(a => a.Item.Id == overall.Id);
            }

            var (target, source) = VersionTarget(item, match.Item);
            if (Contradiction(own, Overlay(run.IdentityKeys, match.Ids, match.Safe)) is { } different)
            {
                VersionsAmbiguous(run, source.Id, string.Create(CultureInfo.InvariantCulture,
                    $"'{source.Title}' ({source.Id}) and '{target.Title}' ({target.Id}) share {provider} {value} but differ in {different}, no versions were merged."));
                return false;
            }
            if (SharedSafe(run.IdentityKeys, safe, match.Safe) is null)
            {
                // V-1: Es gibt kein Trennen, ein Fehlmatch verschmölze zwei Filme dauerhaft. Auflösen per Fix-Match einer Seite.
                run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Info, VersionsUnconfirmedNotice, ItemScope(source.Id), string.Create(CultureInfo.InvariantCulture,
                    $"'{source.Title}' ({source.Id}) and '{target.Title}' ({target.Id}) share {provider} {value}, but the id is not confirmed on both sides (nfo, path tag or fix match). Fix-match one of them to merge them as versions.")));
                return false;
            }
            var sourceSafe = source.Id == item.Id ? safe : match.Safe;
            var sourceLocked = LockedFields.Read(source.LockedFields).Contains(LockedFields.ExternalIds);
            return await MergeAsync(run, MergeMode.Versions, source.Id, target.Id, sourceSafe, sourceLocked, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>V-2: das per Fix-Match gesperrte Item, sonst das frühere <c>CreatedAt</c>, bei Gleichheit die kleinere Id.</summary>
    private static (Item Target, Item Source) VersionTarget(Item a, Item b)
    {
        var lockedA = LockedFields.Read(a.LockedFields).Contains(LockedFields.ExternalIds);
        var lockedB = LockedFields.Read(b.LockedFields).Contains(LockedFields.ExternalIds);
        var aWins = lockedA != lockedB ? lockedA
            : a.CreatedAt != b.CreatedAt ? a.CreatedAt < b.CreatedAt
            : a.Id.CompareTo(b.Id) < 0;
        return aWins ? (a, b) : (b, a);
    }

    /// <summary>
    /// D79: Jeder Kandidat teilt eine sichere ID mit dem Item und widerspricht ihm nicht, und keine zwei Kandidaten
    /// widersprechen sich (sonst bekäme das Ziel nach dem ersten Paar eine ID, an der das nächste scheitert).
    /// </summary>
    private static bool AllEquallySafe(
        IReadOnlyList<string> identity, Dictionary<string, string> own, Dictionary<string, string> safe, List<Candidate> candidates)
    {
        var overlays = candidates.Select(c => Overlay(identity, c.Ids, c.Safe)).ToList();
        for (var i = 0; i < candidates.Count; i++)
        {
            if (SharedSafe(identity, safe, candidates[i].Safe) is null || Contradiction(own, overlays[i]) is not null)
                return false;
            for (var j = i + 1; j < candidates.Count; j++)
            {
                if (Contradiction(overlays[i], overlays[j]) is not null)
                    return false;
            }
        }
        return true;
    }

    /// <summary>Ein Anbieter, für den beide Seiten dieselbe sichere ID haben.</summary>
    private static string? SharedSafe(IReadOnlyList<string> identity, Dictionary<string, string> a, Dictionary<string, string> b) =>
        identity.FirstOrDefault(p => a.TryGetValue(p, out var x) && b.TryGetValue(p, out var y) && x == y);

    private static void VersionsAmbiguous(Run run, Guid scopeItemId, string message)
    {
        run.VersionsAmbiguous++;
        run.Notices.Add(new RefreshNotice(AdminNoticeSeverity.Warning, VersionsAmbiguousNotice, ItemScope(scopeItemId), message));
    }
}
