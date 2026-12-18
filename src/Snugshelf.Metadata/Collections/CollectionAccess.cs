using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// Who sees and edits which collection (D155 (k), (s)). TMDB/NFO collections are read-only and seen through their visible
/// members. Manual and smart collections belong to one library: shared ones (<c>OwnerUserId</c> null) are seen by everyone
/// with access to that library and edited by admins, personal ones are seen and edited only by their owner, never by
/// anybody else (admins included).
/// </summary>
public static class CollectionAccess
{
    /// <summary>
    /// Collections a viewer may see listed (facets, item view). <paramref name="rulesScope"/>: only TMDB/NFO and shared ones,
    /// the ones deletion rules act on. Library access comes from the items they are joined with.
    /// </summary>
    public static IQueryable<Collection> Listed(SnugshelfDbContext db, ItemViewer viewer, bool rulesScope)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        var userId = viewer.UserId;
        var collections = db.Collections.AsNoTracking();
        return rulesScope
            ? collections.Where(c => c.Kind == CollectionKind.Provider || c.OwnerUserId == null)
            : collections.Where(c => c.Kind == CollectionKind.Provider || c.OwnerUserId == null || c.OwnerUserId == userId);
    }

    /// <summary>A manual or smart collection is visible: its library is accessible and not being deleted, and it is shared or the viewer's own.</summary>
    public static bool CanSee(ItemViewer viewer, Collection collection, bool libraryLive)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Kind == CollectionKind.Provider)
            return true;
        if (collection.LibraryId is not { } libraryId || !libraryLive)
            return false;
        if (collection.OwnerUserId is { } owner && owner != viewer.UserId)
            return false;
        return viewer.IsAdmin || viewer.LibraryIds.Contains(libraryId);
    }

    /// <summary>The viewer may rename, delete and change the members or filter: personal ones by the owner, shared ones by admins.</summary>
    public static bool CanEdit(ItemViewer viewer, Collection collection)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Kind == CollectionKind.Provider)
            return false;
        return collection.OwnerUserId is { } owner ? owner == viewer.UserId : viewer.IsAdmin;
    }

    /// <summary>
    /// The manual or smart collection <paramref name="collectionId"/> when the viewer sees it, a TMDB/NFO collection as it is
    /// (its visibility follows its members), else <c>null</c>.
    /// </summary>
    public static async Task<Collection?> FindAsync(SnugshelfDbContext db, ItemViewer viewer, Guid collectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var collection = await db.Collections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == collectionId, cancellationToken).ConfigureAwait(false);
        if (collection is null)
            return null;
        if (collection.Kind == CollectionKind.Provider)
            return collection;
        var live = collection.LibraryId is { } libraryId
            && await db.Libraries.AnyAsync(l => l.Id == libraryId && l.DeletingAt == null, cancellationToken).ConfigureAwait(false);
        return CanSee(viewer, collection, live) ? collection : null;
    }
}
