using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Views.Engine;

/// <summary>The view request and the item as <c>getItem</c> answers it to this viewer.</summary>
public sealed record ItemViewRequest(ViewRequest View, ItemView Item);

/// <summary>
/// The view request, the library as <c>getLibrary</c> answers it to this user, and the sub-route below
/// <c>library/{id}/</c> (<c>shelf</c>, <c>collections</c>, ...; <c>null</c> for the library route itself).
/// </summary>
public sealed record LibraryViewRequest(ViewRequest View, LibraryView Library, string? SubRoute);

/// <summary>
/// The host side of a contract view request (D168 (2)): the dispatch builds one <see cref="AddonViewRequest"/> for every
/// contribution, built-in or addon, and attaches the typed host request to it, so the built-in contributions read the
/// typed item, library and viewer instead of the JSON an addon gets. An addon cannot reach it; the host services of the
/// contract find it through the request an addon hands back (a changed copy has none).
/// </summary>
public static class HostViewRequests
{
    private static readonly ConditionalWeakTable<AddonViewRequest, object> Table = new();

    public static AddonViewRequest Attach(AddonViewRequest request, object host)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(host);
        Table.AddOrUpdate(request, host);
        return request;
    }

    public static T Of<T>(AddonViewRequest request)
        where T : class
    {
        return Find<T>(request)
            ?? throw new InvalidOperationException($"A built-in view contribution got a request without its {typeof(T).Name}; only the host dispatch calls it.");
    }

    /// <summary>The attached host request, <c>null</c> for another view's request or one the host did not build.</summary>
    public static T? Find<T>(AddonViewRequest request)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        return Table.TryGetValue(request, out var host) ? host as T : null;
    }
}

/// <summary>
/// A built-in <c>item/{id}</c> contribution (VIEWS.md 8.2, ADDONS.md 5.2): implements the contract's
/// <see cref="IViewContributor"/> over the typed <see cref="ItemViewRequest"/> the dispatch attached.
/// </summary>
public abstract class ItemViewContributor : IViewContributor
{
    /// <summary>The document, or <c>null</c> for 404 <c>view.not_found</c>.</summary>
    public abstract Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section for <c>getViewSection</c>. Default: build the whole document and take the section by id.</summary>
    public virtual async Task<ViewSection?> BuildSectionAsync(ItemViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }

    Task<ViewDocument?> IViewContributor.BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        BuildAsync(HostViewRequests.Of<ItemViewRequest>(request), cancellationToken);

    Task<ViewSection?> IViewContributor.BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        BuildSectionAsync(HostViewRequests.Of<ItemViewRequest>(request), sectionId, cancellationToken);
}

/// <summary>
/// A built-in <c>library/{id}</c> contribution with its sub-routes (VIEWS.md 8.2): <see cref="LibraryViewRequest.SubRoute"/>
/// is <c>null</c> for the library itself; answer <c>null</c> for a sub-route it does not know (404).
/// </summary>
public abstract class LibraryViewContributor : IViewContributor
{
    /// <summary>The document, or <c>null</c> for 404 <c>view.not_found</c> (also for a sub-route the builder does not know).</summary>
    public abstract Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section for <c>getViewSection</c>. Default: build the whole document and take the section by id.</summary>
    public virtual async Task<ViewSection?> BuildSectionAsync(LibraryViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }

    Task<ViewDocument?> IViewContributor.BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        BuildAsync(HostViewRequests.Of<LibraryViewRequest>(request), cancellationToken);

    Task<ViewSection?> IViewContributor.BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        BuildSectionAsync(HostViewRequests.Of<LibraryViewRequest>(request), sectionId, cancellationToken);
}

/// <summary>A built-in route contribution (the built-in settings tabs): implements the contract over the typed <see cref="ViewRequest"/>.</summary>
public abstract class RouteViewContributor : IViewContributor
{
    public abstract Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken);

    public virtual async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }

    Task<ViewDocument?> IViewContributor.BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        BuildAsync(HostViewRequests.Of<ViewRequest>(request), cancellationToken);

    Task<ViewSection?> IViewContributor.BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        BuildSectionAsync(HostViewRequests.Of<ViewRequest>(request), sectionId, cancellationToken);
}
