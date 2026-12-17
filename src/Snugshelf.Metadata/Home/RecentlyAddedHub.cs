using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Hub „Zuletzt hinzugefügt“ je sichtbarer Bibliothek (Plan <c>m2-browse</c>): Filme nach <c>AddedAt</c>, Serien nach dem
/// jüngsten <c>AddedAt</c> ihrer sichtbaren Episoden (eine gruppierte Abfrage je Bibliothek), beide gemischt, neueste
/// zuerst, bei Gleichstand nach Id. Bibliotheken nach Name und Id, leere fallen weg. With
/// <see cref="HomeContext.LibraryId"/> only the row of that library.
/// </summary>
public sealed class RecentlyAddedHub(IItemKinds kinds) : IHomeHub
{
    public const string Key = "recently-added";

    /// <summary>Platz 10 und 20 bleiben für „Weiterschauen“ und „Nächste Folge“ (M3).</summary>
    public int Order => 30;

    /// <summary>Ein Film oder eine Serie mit dem Zeitpunkt, der für „neu“ zählt.</summary>
    public sealed record Entry(Guid Id, DateTimeOffset AddedAt);

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var results = new List<HomeHubResult>();
        foreach (var libraryId in await VisibleLibrariesAsync(db, kinds, viewer, cancellationToken).ConfigureAwait(false))
        {
            if (context.LibraryId is { } only && only != libraryId)
                continue;
            var items = await NewestAsync(db, kinds, viewer, libraryId, context.Limit, cancellationToken).ConfigureAwait(false);
            if (items.Count > 0)
                results.Add(new HomeHubResult(Key, libraryId, [.. items.Select(e => e.Id)]));
        }
        return results;
    }

    /// <summary>
    /// Libraries <paramref name="viewer"/> sees, without those being deleted and without types that register no kind with
    /// <see cref="ItemKindFlags.Listed"/> (clips, YouTube), by name and id.
    /// </summary>
    public static async Task<List<Guid>> VisibleLibrariesAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        var types = kinds.LibraryTypesWith(ItemKindFlags.Listed).ToList();
        var libraries = db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null && types.Contains(l.Type));
        if (!viewer.IsAdmin)
        {
            var ids = viewer.LibraryIds.ToList();
            libraries = libraries.Where(l => ids.Contains(l.Id));
        }
        return await libraries.OrderBy(l => l.Name).ThenBy(l => l.Id).Select(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Die neuesten Filme und Serien einer Bibliothek, neueste zuerst, höchstens <paramref name="limit"/>.</summary>
    public static async Task<List<Entry>> NewestAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, Guid libraryId, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        var standalone = kinds.ListedWithRole(ItemKindRole.Standalone);
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var visible = db.VisibleItemsFor(viewer).Where(i => i.LibraryId == libraryId);
        var movies = await visible.Where(i => standalone.Contains(i.Kind))
            .OrderByDescending(i => i.AddedAt).ThenByDescending(i => i.Id).Take(limit)
            .Select(i => new Entry(i.Id, i.AddedAt)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var shows = await (from e in visible
                           join s in visible on e.ParentId equals s.Id
                           join show in visible on s.ParentId equals show.Id
                           where entries.Contains(e.Kind) && groups.Contains(s.Kind) && series.Contains(show.Kind)
                           group e by show.Id into g
                           select new { Id = g.Key, AddedAt = g.Max(e => e.AddedAt) })
            .OrderByDescending(x => x.AddedAt).ThenByDescending(x => x.Id).Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. NewestFirst(movies.Concat(shows.Select(s => new Entry(s.Id, s.AddedAt)))).Take(limit)];
    }

    public static IOrderedEnumerable<Entry> NewestFirst(IEnumerable<Entry> entries) =>
        entries.OrderByDescending(e => e.AddedAt).ThenByDescending(e => e.Id);
}
