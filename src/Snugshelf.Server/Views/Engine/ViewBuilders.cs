using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// Builds <c>item/{id}</c> for the item kinds it claims (VIEWS.md 8.2; wave 2 moves the video builders into the library
/// type addons, ADDONS.md 5.2). The engine owns the route: it loads the item through <c>ItemService.GetAsync</c> with the
/// request's viewer (a hidden, unknown or merged-away id answers 404 before any builder runs) and asks the first
/// registered builder whose <see cref="CanBuild"/> is true; without one the core default
/// (<see cref="DefaultItemViewBuilder"/>) builds. Register as a singleton <c>IItemViewBuilder</c>.
/// </summary>
public interface IItemViewBuilder
{
    bool CanBuild(ItemKind kind);

    /// <summary>The document, or <c>null</c> for 404 <c>view.not_found</c>.</summary>
    Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section for <c>getViewSection</c>. Default: build the whole document and take the section by id.</summary>
    async Task<ViewSection?> BuildSectionAsync(ItemViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }
}

/// <summary>The view request and the item as <c>getItem</c> answers it to this viewer.</summary>
public sealed record ItemViewRequest(ViewRequest View, ItemView Item);

/// <summary>
/// Builds <c>library/{id}</c> and every sub-route below it (<c>library/{id}/shelf</c>, ...) for the library types it
/// claims (VIEWS.md 8.2; ADDONS.md 5.2). The engine owns both routes: it loads the library through
/// <c>LibraryService.GetAsync</c> for the signed-in user (a hidden or unknown library answers 404 before any builder
/// runs) and asks the first registered builder whose <see cref="CanBuild"/> is true; without one the core default
/// (<see cref="DefaultLibraryViewBuilder"/>) builds. Register as a singleton <c>ILibraryViewBuilder</c>.
/// </summary>
public interface ILibraryViewBuilder
{
    bool CanBuild(string libraryType);

    /// <summary>The document, or <c>null</c> for 404 <c>view.not_found</c> (also for a sub-route the builder does not know).</summary>
    Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section for <c>getViewSection</c>. Default: build the whole document and take the section by id.</summary>
    async Task<ViewSection?> BuildSectionAsync(LibraryViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }
}

/// <summary>
/// The view request, the library as <c>getLibrary</c> answers it to this user, and the sub-route below
/// <c>library/{id}/</c> (<c>shelf</c>, <c>collections</c>, ...; <c>null</c> for the library route itself).
/// </summary>
public sealed record LibraryViewRequest(ViewRequest View, LibraryView Library, string? SubRoute);
