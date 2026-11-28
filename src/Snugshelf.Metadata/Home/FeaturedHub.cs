using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Hub „Neu auf deinem Regal“ (D121): die <see cref="Limit"/> neuesten Filme und Serien über alle sichtbaren
/// Bibliotheken, ein Ergebnis ohne Bibliothek. Die Startseite zeigt sie als Karussell. Ist die Server-Einstellung
/// <c>FeaturedLibraryIds</c> nicht leer, nur aus diesen Bibliotheken, weiter nur aus den sichtbaren (D125).
/// </summary>
public sealed class FeaturedHub : IHomeHub
{
    public const string Key = "featured";

    public const int Limit = 5;

    public int Order => 5;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        var featured = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.FeaturedLibraryIds)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await RecentlyAddedHub.VisibleLibrariesAsync(db, viewer, cancellationToken).ConfigureAwait(false);
        var entries = new List<RecentlyAddedHub.Entry>();
        foreach (var libraryId in featured.Count == 0 ? libraries : libraries.Where(featured.Contains))
            entries.AddRange(await RecentlyAddedHub.NewestAsync(db, viewer, libraryId, Limit, cancellationToken).ConfigureAwait(false));
        var items = RecentlyAddedHub.NewestFirst(entries).Take(Limit).Select(e => e.Id).ToList();
        return items.Count == 0 ? [] : [new HomeHubResult(Key, null, items)];
    }
}
