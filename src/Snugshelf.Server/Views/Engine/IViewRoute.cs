using System.Security.Claims;
using Microsoft.Extensions.Primitives;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Items;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// One entry of the view route table (VIEWS.md 8, 10): <see cref="Pattern"/> is matched against the path of the
/// <c>route</c> value (<see cref="ViewRoutePattern"/>). A route builds the unresolved document; the engine resolves it for
/// the client, guards its URLs and serializes it. Answer <c>null</c> for a resource the viewer may not see or that does
/// not exist (404 <c>view.not_found</c>, never 403). Register as a singleton <c>IViewRoute</c>; two routes with the same
/// shape refuse the start.
/// </summary>
public interface IViewRoute
{
    string Pattern { get; }

    Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section for <c>getViewSection</c>. Default: build the whole document and take the section by id.</summary>
    async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }
}

/// <summary>
/// Everything a route builds from: the signed-in user and the viewer every data source filters with
/// (<c>ItemService.ViewerAsync</c>, <c>VisibleItemsFor</c>), the request language, the client's
/// <see cref="ResolveContext"/>, the chosen format, the route's parameter values and its own query.
/// </summary>
public sealed record ViewRequest(
    ClaimsPrincipal User,
    Guid UserId,
    bool IsAdmin,
    ItemViewer Viewer,
    string Language,
    ResolveContext Context,
    int Format,
    RouteString Route,
    IReadOnlyDictionary<string, string> Values)
{
    public IReadOnlyDictionary<string, StringValues> Query => Route.Query;

    /// <summary>The one availability snapshot of this request (D168 (5)), read on first use.</summary>
    public ViewAddons Addons { get; init; } = ViewAddons.None;

    /// <summary>The route parameter <paramref name="name"/> as a GUID (patterns with <c>{name:guid}</c> always have one).</summary>
    public Guid Id(string name = "id") => Guid.ParseExact(Values[name], "D");

    /// <summary>The single value of the route query parameter <paramref name="name"/>, <c>null</c> when absent or repeated.</summary>
    public string? QueryValue(string name) => Query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    /// <summary>A new document for this request: format, route and language set, <c>redirect</c> empty.</summary>
    public ViewDocument Document(string? title, ViewKind kind, IReadOnlyList<ViewSection> sections, IReadOnlyList<Block>? toolbar = null) =>
        new()
        {
            Format = Format,
            Route = Route.Value,
            Lang = Language,
            Title = title,
            Kind = kind,
            Sections = sections,
            Toolbar = toolbar ?? [],
        };

    /// <summary>A document that sends the client to <paramref name="route"/> (VIEWS.md 4.1): no sections.</summary>
    public ViewDocument Redirect(string route) =>
        new() { Format = Format, Route = Route.Value, Lang = Language, Kind = ViewKind.Page, Redirect = route };
}

/// <summary>
/// The addon availability of one view request: read once on first use (no database read while no loaded addon
/// contributes views), so every contribution of the request sees the same addons. The import sources likewise, only for a
/// view that asks for them.
/// </summary>
public sealed class ViewAddons(IAddonAvailability? availability, IImportSourceSnapshots? importSources)
{
    public static ViewAddons None { get; } = new(null, null);

    private Task<AddonAvailabilitySnapshot>? _snapshot;
    private Task<ImportSourceSnapshot>? _importSources;

    public Task<AddonAvailabilitySnapshot> GetAsync(CancellationToken cancellationToken) =>
        availability is null
            ? Task.FromResult(AddonAvailabilitySnapshot.None)
            : _snapshot ??= availability.SnapshotAsync(ContractViews.Keys, cancellationToken);

    public Task<ImportSourceSnapshot> ImportSourcesAsync(CancellationToken cancellationToken) =>
        importSources is null
            ? Task.FromResult(ImportSourceSnapshot.None)
            : _importSources ??= importSources.TakeAsync(cancellationToken);
}
