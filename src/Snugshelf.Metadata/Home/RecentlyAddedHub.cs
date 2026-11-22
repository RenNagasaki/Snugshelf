using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Hub „Zuletzt hinzugefügt“ je sichtbarer Bibliothek (Plan <c>m2-browse</c>): Filme nach <c>AddedAt</c>, Serien nach dem
/// jüngsten <c>AddedAt</c> ihrer sichtbaren Episoden (eine gruppierte Abfrage je Bibliothek), beide gemischt, neueste
/// zuerst, bei Gleichstand nach Id. Bibliotheken nach Name und Id, leere fallen weg.
/// </summary>
public sealed class RecentlyAddedHub : IHomeHub
{
    public const string Key = "recently-added";

    /// <summary>Platz 10 und 20 bleiben für „Weiterschauen“ und „Nächste Folge“ (M3).</summary>
    public int Order => 30;

    private sealed record Entry(Guid Id, DateTimeOffset AddedAt);

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var libraries = db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null);
        if (!viewer.IsAdmin)
        {
            var ids = viewer.LibraryIds.ToList();
            libraries = libraries.Where(l => ids.Contains(l.Id));
        }
        var libraryIds = await libraries.OrderBy(l => l.Name).ThenBy(l => l.Id).Select(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var limit = context.Limit;
        var results = new List<HomeHubResult>();
        foreach (var libraryId in libraryIds)
        {
            var visible = db.VisibleItemsFor(viewer).Where(i => i.LibraryId == libraryId);
            var movies = await visible.Where(i => i.Kind == ItemKind.Movie)
                .OrderByDescending(i => i.AddedAt).ThenByDescending(i => i.Id).Take(limit)
                .Select(i => new Entry(i.Id, i.AddedAt)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var shows = await (from e in visible
                               join s in visible on e.ParentId equals s.Id
                               join show in visible on s.ParentId equals show.Id
                               where e.Kind == ItemKind.Episode && s.Kind == ItemKind.Season && show.Kind == ItemKind.Show
                               group e by show.Id into g
                               select new { Id = g.Key, AddedAt = g.Max(e => e.AddedAt) })
                .OrderByDescending(x => x.AddedAt).ThenByDescending(x => x.Id).Take(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var items = movies.Concat(shows.Select(s => new Entry(s.Id, s.AddedAt)))
                .OrderByDescending(e => e.AddedAt).ThenByDescending(e => e.Id).Take(limit).Select(e => e.Id).ToList();
            if (items.Count > 0)
                results.Add(new HomeHubResult(Key, libraryId, items));
        }
        return results;
    }
}
