using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Views.Engine;

/// <summary><c>item/{id}</c>: loads the item for the viewer and dispatches to the <see cref="IItemViewBuilder"/> of its kind.</summary>
public sealed class ItemViewRoute(ItemService items, IEnumerable<IItemViewBuilder> builders, DefaultItemViewBuilder fallback) : IViewRoute
{
    public string Pattern => "item/{id:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken) =>
        await RequestAsync(request, cancellationToken).ConfigureAwait(false) is { } item
            ? await Builder(item).BuildAsync(item, cancellationToken).ConfigureAwait(false)
            : null;

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        await RequestAsync(request, cancellationToken).ConfigureAwait(false) is { } item
            ? await Builder(item).BuildSectionAsync(item, sectionId, cancellationToken).ConfigureAwait(false)
            : null;

    private async Task<ItemViewRequest?> RequestAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await items.GetAsync(request.Viewer, request.Id(), cancellationToken).ConfigureAwait(false) is { } item
            ? new ItemViewRequest(request, item)
            : null;
    }

    private IItemViewBuilder Builder(ItemViewRequest request) => builders.FirstOrDefault(b => b.CanBuild(request.Item.Kind)) ?? fallback;
}

/// <summary>
/// <c>library/{id}</c> and <c>library/{id}/{*sub}</c>: load the library for the user and dispatch to the
/// <see cref="ILibraryViewBuilder"/> of its type; a library without views (<see cref="LibraryPages"/>) is 404.
/// </summary>
public abstract class LibraryViewRouteBase(
    LibraryService libraries, IEnumerable<ILibraryViewBuilder> builders, DefaultLibraryViewBuilder fallback, IItemKinds kinds) : IViewRoute
{
    public abstract string Pattern { get; }

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken) =>
        await RequestAsync(request, cancellationToken).ConfigureAwait(false) is { } library
            ? await Builder(library).BuildAsync(library, cancellationToken).ConfigureAwait(false)
            : null;

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        await RequestAsync(request, cancellationToken).ConfigureAwait(false) is { } library
            ? await Builder(library).BuildSectionAsync(library, sectionId, cancellationToken).ConfigureAwait(false)
            : null;

    private async Task<LibraryViewRequest?> RequestAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var library = await libraries.GetAsync(request.Id(), request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false);
        return library is null || !LibraryPages.Has(library.Type, kinds) ? null : new LibraryViewRequest(request, library, request.Values.GetValueOrDefault("sub"));
    }

    private ILibraryViewBuilder Builder(LibraryViewRequest request) => builders.FirstOrDefault(b => b.CanBuild(request.Library.Type)) ?? fallback;
}

public sealed class LibraryViewRoute(LibraryService libraries, IEnumerable<ILibraryViewBuilder> builders, DefaultLibraryViewBuilder fallback, IItemKinds kinds)
    : LibraryViewRouteBase(libraries, builders, fallback, kinds)
{
    public override string Pattern => "library/{id:guid}";
}

public sealed class LibrarySubViewRoute(LibraryService libraries, IEnumerable<ILibraryViewBuilder> builders, DefaultLibraryViewBuilder fallback, IItemKinds kinds)
    : LibraryViewRouteBase(libraries, builders, fallback, kinds)
{
    public override string Pattern => "library/{id:guid}/{*sub}";
}
