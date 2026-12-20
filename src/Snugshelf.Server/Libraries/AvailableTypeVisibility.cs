using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Server.Libraries;

/// <summary>
/// The host's <see cref="IItemVisibilityCache"/>: <see cref="ItemVisibilityCache"/> without the libraries whose type is not
/// registered at this start for every non-admin view (ADDONS.md 9.2), so <c>VisibleItemsFor</c>, events and images hide
/// them like a library without access. The set is read once after the freeze: library types never change while the
/// server runs and a new library always has a registered type.
/// </summary>
public sealed class AvailableTypeVisibility(
    ItemVisibilityCache inner,
    ItemVisibilityIndex items,
    ILibraryTypeRegistry libraryTypes,
    IDbContextFactory<SnugshelfDbContext> contexts) : IItemVisibilityCache
{
    private IReadOnlySet<Guid>? _unavailable;

    public async ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken) =>
        await FilterAsync(await inner.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    public async ValueTask<ItemViewer?> GetViewerAsync(Guid userId, bool allowAdmin, CancellationToken cancellationToken) =>
        await FilterAsync(await inner.GetViewerAsync(userId, allowAdmin, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    public ItemViewer? GetViewer(Guid userId) => Filter(inner.GetViewer(userId), Unavailable());

    public async ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        if (await GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return false;
        var entry = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        return entry.VisibleTo(viewer);
    }

    public void InvalidateUser(Guid userId) => inner.InvalidateUser(userId);

    public void InvalidateItems(IReadOnlyCollection<Guid> itemIds) => inner.InvalidateItems(itemIds);

    public void InvalidateAll() => inner.InvalidateAll();

    private async ValueTask<ItemViewer?> FilterAsync(ItemViewer? viewer, CancellationToken cancellationToken)
    {
        if (viewer is null or { IsAdmin: true } || !libraryTypes.IsFrozen)
            return viewer;
        if (Volatile.Read(ref _unavailable) is not { } unavailable)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var rows = await db.Libraries.AsNoTracking().Select(l => new { l.Id, l.Type }).ToListAsync(cancellationToken).ConfigureAwait(false);
            unavailable = Store(rows.Select(l => (l.Id, l.Type)));
        }
        return Filter(viewer, unavailable);
    }

    private IReadOnlySet<Guid>? Unavailable()
    {
        if (!libraryTypes.IsFrozen)
            return null;
        if (Volatile.Read(ref _unavailable) is { } unavailable)
            return unavailable;
        using var db = contexts.CreateDbContext();
        return Store(db.Libraries.AsNoTracking().Select(l => new { l.Id, l.Type }).AsEnumerable().Select(l => (l.Id, l.Type)));
    }

    private IReadOnlySet<Guid> Store(IEnumerable<(Guid Id, string Type)> libraries)
    {
        var unavailable = libraries.Where(l => !libraryTypes.IsRegistered(l.Type)).Select(l => l.Id).ToHashSet();
        Interlocked.CompareExchange(ref _unavailable, unavailable, null);
        return Volatile.Read(ref _unavailable)!;
    }

    private static ItemViewer? Filter(ItemViewer? viewer, IReadOnlySet<Guid>? unavailable) =>
        viewer is null or { IsAdmin: true } || unavailable is not { Count: > 0 } || !viewer.LibraryIds.Overlaps(unavailable)
            ? viewer
            : viewer with { LibraryIds = viewer.LibraryIds.Where(id => !unavailable.Contains(id)).ToHashSet() };
}
