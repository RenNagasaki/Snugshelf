using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// Members of a collection as a query over items the caller already filtered (D155 (k)): TMDB/NFO and manual ones through
/// <c>ItemCollection</c>, smart ones through their saved filter (<see cref="SmartCollectionFilter"/>) with the grid query of
/// their library. Members are movies and shows; a manual collection only counts members of its own library.
/// </summary>
public static class CollectionMembers
{
    /// <summary>Restricts <paramref name="items"/> to the members of a collection the viewer sees; an unknown or hidden one matches nothing.</summary>
    public static async Task<IQueryable<Item>> RestrictAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> items, Guid collectionId,
        Guid? libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var collection = await CollectionAccess.FindAsync(db, viewer, collectionId, cancellationToken).ConfigureAwait(false);
        return collection is null
            ? items.Where(i => false)
            : await RestrictAsync(db, kinds, viewer, items, collection, libraryId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Restricts <paramref name="items"/> to the members of <paramref name="collection"/> (no visibility check of the collection).</summary>
    public static async Task<IQueryable<Item>> RestrictAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> items, Collection collection,
        Guid? libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(collection);
        var titles = kinds.ListedTopLevel();
        items = items.Where(i => titles.Contains(i.Kind));
        if (libraryId is { } library)
            items = items.Where(i => i.LibraryId == library);
        var id = collection.Id;
        switch (collection.Kind)
        {
            case CollectionKind.Smart:
                var query = await SmartQueryAsync(db, collection, cancellationToken).ConfigureAwait(false);
                return query is null ? items.Where(i => false) : ItemQueries.Filter(db, kinds, viewer, items, query);
            case CollectionKind.Manual:
                var own = collection.LibraryId;
                return items.Where(i => i.LibraryId == own && db.ItemCollections.Any(l => l.ItemId == i.Id && l.CollectionId == id));
            default:
                return items.Where(i => db.ItemCollections.Any(l => l.ItemId == i.Id && l.CollectionId == id));
        }
    }

    /// <summary>
    /// The grid query of a smart collection: its library plus the saved filter. A genre no title carries and people that do
    /// not exist are ignored; when nothing of the filter is left (or it is unreadable) the result is <c>null</c> and the
    /// collection has no members, so a deletion rule never widens to the whole library.
    /// </summary>
    public static async Task<ItemQuery?> SmartQueryAsync(SnugshelfDbContext db, Collection collection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Kind != CollectionKind.Smart || collection.LibraryId is not { } libraryId || SmartCollectionFilter.Parse(collection.FilterJson) is not { } filter)
            return null;
        string? genre = null;
        if (!string.IsNullOrWhiteSpace(filter.Genre))
        {
            var key = MetadataLinks.Key(filter.Genre);
            if (await db.Genres.AnyAsync(g => g.NameKey == key, cancellationToken).ConfigureAwait(false))
                genre = filter.Genre;
        }
        List<Guid>? people = null;
        if (filter.PersonIds is { Count: > 0 } ids)
        {
            var wanted = ids.Distinct().Take(ItemQueries.MaxPersonFilters).ToList();
            people = await db.People.AsNoTracking().Where(p => wanted.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (people.Count == 0)
                people = null;
        }
        var resolution = filter.Resolution is { } r && ItemResolutions.IsKnown(r) ? r : null;
        var role = filter.Role is { } known && PersonRoles.IsKnown(known) ? known : null;
        if (genre is null && filter.YearFrom is null && filter.YearTo is null && resolution is null && people is null)
            return null;
        return new ItemQuery(libraryId, null, null, genre, null, false, null, null, filter.YearFrom, filter.YearTo, null, resolution,
            PersonIds: people, Role: role);
    }

    /// <summary>
    /// Smart collections the viewer sees (shared ones, and own personal ones unless <paramref name="rulesScope"/>) with the
    /// number of <paramref name="filtered"/> items they hold, only those with at least one.
    /// </summary>
    public static async Task<IReadOnlyList<FacetCount>> SmartCountsAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> filtered,
        Guid? libraryId, bool rulesScope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        var smart = await SmartCollectionsAsync(db, viewer, libraryId is { } id ? [id] : null, rulesScope, cancellationToken).ConfigureAwait(false);
        var counts = new List<FacetCount>();
        var titles = kinds.ListedTopLevel();
        var top = filtered.Where(i => titles.Contains(i.Kind));
        foreach (var collection in smart)
        {
            if (await SmartQueryAsync(db, collection, cancellationToken).ConfigureAwait(false) is not { } query)
                continue;
            var count = await ItemQueries.Filter(db, kinds, viewer, top, query).CountAsync(cancellationToken).ConfigureAwait(false);
            if (count > 0)
                counts.Add(new FacetCount(collection.Name, count));
        }
        return counts;
    }

    /// <summary>
    /// Names of the collections each item belongs to as the viewer sees them (D155 (s)): TMDB/NFO, shared ones and the
    /// viewer's own personal ones, smart ones included.
    /// </summary>
    public static async Task<ILookup<Guid, string>> NamesOfAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyList<Item> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(items);
        var ids = items.Select(i => i.Id).ToList();
        var rows = await (from l in db.ItemCollections
                          join c in CollectionAccess.Listed(db, viewer, rulesScope: false) on l.CollectionId equals c.Id
                          where ids.Contains(l.ItemId)
                          select new { l.ItemId, c.Name })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var names = rows.Select(r => (r.ItemId, r.Name)).ToList();
        var top = items.Where(i => kinds.Has(i.Kind, ItemKindFlags.Listed) && kinds.RoleOf(i.Kind)?.IsTopLevel() == true).ToList();
        if (top.Count > 0)
        {
            var libraries = top.Select(i => i.LibraryId).Distinct().ToList();
            var topIds = top.Select(i => i.Id).ToList();
            foreach (var collection in await SmartCollectionsAsync(db, viewer, libraries, rulesScope: false, cancellationToken).ConfigureAwait(false))
            {
                if (await SmartQueryAsync(db, collection, cancellationToken).ConfigureAwait(false) is not { } query)
                    continue;
                var candidates = db.VisibleItemsFor(viewer).Where(i => topIds.Contains(i.Id));
                var members = await ItemQueries.Filter(db, kinds, viewer, candidates, query).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                names.AddRange(members.Select(m => (m, collection.Name)));
            }
        }
        return names.Distinct().ToLookup(n => n.Item1, n => n.Item2);
    }

    /// <summary>Smart collections in <paramref name="libraryIds"/> (all the viewer may see when <c>null</c>): shared ones, own personal ones unless <paramref name="rulesScope"/>.</summary>
    private static async Task<List<Collection>> SmartCollectionsAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<Guid>? libraryIds, bool rulesScope,
        CancellationToken cancellationToken)
    {
        var userId = viewer.UserId;
        var smart = db.Collections.AsNoTracking().Where(c => c.Kind == CollectionKind.Smart && c.LibraryId != null
            && (c.OwnerUserId == null || (!rulesScope && c.OwnerUserId == userId))
            && db.Libraries.Any(l => l.Id == c.LibraryId && l.DeletingAt == null));
        if (libraryIds is not null)
        {
            var wanted = libraryIds.ToList();
            smart = smart.Where(c => wanted.Contains(c.LibraryId!.Value));
        }
        if (!viewer.IsAdmin)
        {
            var allowed = viewer.LibraryIds.ToList();
            smart = smart.Where(c => allowed.Contains(c.LibraryId!.Value));
        }
        return await smart.OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
