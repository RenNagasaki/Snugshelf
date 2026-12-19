using System.Security.Claims;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine;

/// <summary>A matched route with the request it builds from.</summary>
public sealed record ViewCall(IViewRoute Route, ViewRequest Request);

/// <summary>
/// The view pipeline (VIEWS.md 6.4, 7.3, 10): match the route, build the document with the user's viewer, apply the
/// a11y and <c>staleOn</c> defaults and the server accent, resolve it for the client (<see cref="ViewResolver"/> with the
/// enrichment's data transform), remove every URL that is no operation of this server (<see cref="ViewUrlGuard"/>) and
/// make WebUI hand-off targets absolute (<see cref="WebUiLinks"/>). Serializing and the <c>ETag</c> are the endpoint's.
/// </summary>
public sealed class ViewPipeline(
    ViewRouteTable routes,
    ItemService items,
    IDocumentDataTransform transform,
    ViewUrlGuard guard,
    AppearanceService appearance)
{
    /// <summary>The call for <paramref name="route"/>, or <c>null</c> for an unknown or malformed route (404).</summary>
    /// <exception cref="InvalidOperationException">The principal has no user id (the endpoint checks this first).</exception>
    public async Task<ViewCall?> PrepareAsync(ClaimsPrincipal user, string? route, ResolveContext context, int format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(context);
        var userId = SnugshelfClaims.UserId(user) ?? throw new InvalidOperationException("A view request needs a signed-in user.");
        if (RouteString.Parse(route) is not { } parsed || routes.Match(parsed) is not { } match)
            return null;
        var isAdmin = SnugshelfClaims.IsAdmin(user);
        if (await items.ViewerAsync(userId, isAdmin, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return null;
        return new ViewCall(match.Route, new ViewRequest(user, userId, isAdmin, viewer, context.Language, context, format, parsed, match.Values));
    }

    /// <summary>The unresolved document with the engine defaults, or <c>null</c> (404).</summary>
    public async Task<ViewDocument?> BuildAsync(ViewCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (await call.Route.BuildAsync(call.Request, cancellationToken).ConfigureAwait(false) is not { } document)
            return null;
        document = A11yDefaults.Apply(document);
        if (document.Appearance.Accent is null)
        {
            var accent = (await appearance.GetAsync(cancellationToken).ConfigureAwait(false)).Accent;
            document = document with { Appearance = document.Appearance with { Accent = accent } };
        }

        return document;
    }

    /// <summary>The unresolved section with the engine defaults, or <c>null</c> (404).</summary>
    public async Task<ViewSection?> BuildSectionAsync(ViewCall call, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        return await call.Route.BuildSectionAsync(call.Request, sectionId, cancellationToken).ConfigureAwait(false) is { } section
            ? A11yDefaults.Apply(section)
            : null;
    }

    /// <summary>Resolves, guards and links a built document for the client of <paramref name="context"/>.</summary>
    public ViewDocument Finish(ViewDocument document, ResolveContext context, string webUiOrigin) =>
        WebUiLinks.Apply(guard.Apply(ViewResolver.Resolve(document, context, transform)), webUiOrigin);

    /// <summary>The same for one section; <c>null</c> when the resolver drops it (no entries and no <c>empty</c>).</summary>
    public ViewSection? FinishSection(ViewCall call, ViewSection section, ResolveContext context, string webUiOrigin)
    {
        ArgumentNullException.ThrowIfNull(call);
        var wrapper = call.Request.Document(null, ViewKind.Page, [section]);
        return Finish(wrapper, context, webUiOrigin).Sections.FirstOrDefault();
    }
}
