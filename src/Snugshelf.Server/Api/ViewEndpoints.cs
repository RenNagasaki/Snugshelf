using System.Security.Claims;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>GET /views/root</c> (<c>getRootView</c>), <c>GET /views?route=</c> (<c>getView</c>) and
/// <c>GET /views/sections/{sectionId}?route=</c> (<c>getViewSection</c>), VIEWS.md 3 as amended by D163. Every request
/// carries the <c>Snugshelf-Catalogue</c> header; the answer is the document (or section) resolved for that catalogue,
/// serialized once with <see cref="ViewJson"/>, with an <c>ETag</c> over the bytes, the language and the catalogue hash.
/// </summary>
public static class ViewEndpoints
{
    public const string RouteParameter = "route";

    private const string Errors = "400 view.catalogue_required: no Snugshelf-Catalogue header. 400 request.invalid: route missing or a query "
        + "parameter other than route (the route's own query belongs inside the route value, URL-encoded as one value). 404 view.not_found: "
        + "unknown or malformed route, or a resource you may not see (never 403). 406 view.format_unsupported with minClientVersion: no served "
        + "format major is in the catalogue. 409 catalogue.unknown: register the catalogue again (registerCatalogue) and retry once. "
        + "ETag over the resolved document, the request language and the catalogue hash (image window included through the signed URLs); "
        + "304 on If-None-Match; Vary: Accept-Language, Snugshelf-Catalogue; Cache-Control: private, no-cache.";

    public static RouteGroupBuilder MapViewEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var views = api.MapGroup("/views").WithTags("Views").RequireAuthorization();
        views.MapGet("/root", RootAsync)
            .WithName("getRootView")
            .WithSummary("The root navigation of the signed-in user (VIEWS.md 8.1) as a view document resolved for the client's catalogue.")
            .WithDescription(Errors)
            .Documented<ViewDocument>();
        views.MapGet("", ViewAsync)
            .WithName("getView")
            .WithSummary("One view document resolved for the client's catalogue. route is the whole route of a navigate action including its own query (surprise?seed=1).")
            .WithDescription(Errors)
            .Documented<ViewDocument>();
        views.MapGet("/sections/{sectionId}", SectionAsync)
            .WithName("getViewSection")
            .WithSummary("One section of the view of route again (refresh after an action or a stale event), with the same document rules. "
                + "404 view.not_found also when the view has no such section or the section has no entries and no empty block any more.")
            .WithDescription(Errors)
            .Documented<ViewSection>();
        return api;
    }

    private static RouteHandlerBuilder Documented<T>(this RouteHandlerBuilder builder) =>
        builder
            .Produces<T>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status406NotAcceptable)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .AddOpenApiOperationTransformer(ViewSchemaTransformer.DocumentViewOperation);

    private static Task<IResult> RootAsync(HttpContext context, ClaimsPrincipal user, ViewPipeline engine, IClientCatalogueContext catalogue,
        IViewFormats formats, IRequestLanguage language, SettingsLoadResult settings, CancellationToken cancellationToken) =>
        RenderAsync(new Call(context, user, engine, catalogue, formats, language, settings), RootViewRoute.Route, sectionId: null, routeInQuery: false, cancellationToken);

    private static Task<IResult> ViewAsync(HttpContext context, ClaimsPrincipal user, ViewPipeline engine, IClientCatalogueContext catalogue,
        IViewFormats formats, IRequestLanguage language, SettingsLoadResult settings, CancellationToken cancellationToken, string? route = null) =>
        RenderAsync(new Call(context, user, engine, catalogue, formats, language, settings), route, sectionId: null, routeInQuery: true, cancellationToken);

    private static Task<IResult> SectionAsync(string sectionId, HttpContext context, ClaimsPrincipal user, ViewPipeline engine,
        IClientCatalogueContext catalogue, IViewFormats formats, IRequestLanguage language, SettingsLoadResult settings,
        CancellationToken cancellationToken, string? route = null) =>
        RenderAsync(new Call(context, user, engine, catalogue, formats, language, settings), route, sectionId, routeInQuery: true, cancellationToken);

    private sealed record Call(HttpContext Http, ClaimsPrincipal User, ViewPipeline Engine, IClientCatalogueContext Catalogue, IViewFormats Formats,
        IRequestLanguage Language, SettingsLoadResult Settings);

    private static async Task<IResult> RenderAsync(Call call, string? route, string? sectionId, bool routeInQuery, CancellationToken cancellationToken)
    {
        var http = call.Http;
        if (SnugshelfClaims.UserId(call.User) is null)
            return ApiProblem.NotSignedIn();
        if (QueryError(http.Request.Query, routeInQuery) is { } error)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The view request is invalid.", text: error);

        var state = await call.Catalogue.GetAsync(cancellationToken);
        if (state.Status == ClientCatalogueStatus.None)
            return ClientCatalogueProblems.Required();
        if (state is not { Status: ClientCatalogueStatus.Known, Catalogue: { } document, Hash: { } hash })
            return ClientCatalogueProblems.Unknown();
        if (call.Formats.Choose(document.Formats) is not { } format)
            return ClientCatalogueProblems.Unsupported(call.Formats.MinClientVersion(document.Client.Platform));

        var language = await call.Language.GetAsync(cancellationToken);
        var context = new ResolveContext(document, hash, SnugshelfClaims.IsAdmin(call.User), language);
        if (await call.Engine.PrepareAsync(call.User, route, context, format, cancellationToken) is not { } prepared)
            return ViewErrors.NotFoundProblem();
        var origin = WebUiLinks.Origin(http.Request, call.Settings.Settings?.Http.BaseUrl);

        byte[] body;
        if (sectionId is null)
        {
            if (await call.Engine.BuildAsync(prepared, cancellationToken) is not { } built)
                return ViewErrors.NotFoundProblem();
            body = JsonSerializer.SerializeToUtf8Bytes(call.Engine.Finish(built, context, origin), ViewJson.Options);
        }
        else
        {
            if (await call.Engine.BuildSectionAsync(prepared, sectionId, cancellationToken) is not { } built
                || call.Engine.FinishSection(prepared, built, context, origin) is not { } resolved)
                return ViewErrors.NotFoundProblem();
            body = JsonSerializer.SerializeToUtf8Bytes(resolved, ViewJson.Options);
        }

        http.Response.Headers.Vary = ModelEnrichmentFilter.Vary;
        return ImageEtag.OkOrNotModified(http, body, language + "\n" + hash);
    }

    /// <summary>The refusal text for a query other than one <c>route</c> value (none at all on <c>getRootView</c>).</summary>
    internal static ProblemText? QueryError(IQueryCollection query, bool routeAllowed)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Keys.Any(k => !routeAllowed || !string.Equals(k, RouteParameter, StringComparison.Ordinal)))
            return ProblemText.Of("problems.request.invalid.views_query_unknown");
        if (!routeAllowed)
            return null;
        return query.TryGetValue(RouteParameter, out var values) && values.Count == 1 && !string.IsNullOrEmpty(values[0])
            ? null
            : ProblemText.Of("problems.request.invalid.views_route_required");
    }
}
