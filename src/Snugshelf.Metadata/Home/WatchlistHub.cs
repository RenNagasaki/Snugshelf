using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Hub „Merkliste“ (D122): die Items auf der Merkliste des Users, die er sieht, zuletzt gemerkte zuerst, bei Gleichstand
/// nach Id. Ein Ergebnis ohne Bibliothek. It is not part of a library Start tab and ignores
/// <see cref="HomeContext.LibraryId"/> (D155).
/// </summary>
public sealed class WatchlistHub : IHomeHub
{
    public const string Key = "watchlist";

    public int Order => 15;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var userId = viewer.UserId;
        var items = await (from s in db.UserItemStates.AsNoTracking()
                           where s.UserId == userId && s.WatchlistAddedAt != null
                           join i in db.VisibleItemsFor(viewer) on s.ItemId equals i.Id
                           orderby s.WatchlistAddedAt descending, i.Id descending
                           select i.Id)
            .Take(context.Limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return items.Count == 0 ? [] : [new HomeHubResult(Key, null, items)];
    }
}
