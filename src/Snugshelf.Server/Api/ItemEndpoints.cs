using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Themes;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Trickplay;

namespace Snugshelf.Server.Api;

public sealed record ImageSignRequest(IReadOnlyList<Guid>? ImageIds);

/// <summary>
/// <c>/items</c> (lesen, bearbeiten, Refresh, Fix-Match, harte Löschung), <c>GET /libraries/{id}/unmatched</c> und
/// <c>/images</c> (ARCHITECTURE §5, §7, D48, D53, Plan <c>m1-metadata</c>). Lesen (<c>GET /items</c>, <c>/items/facets</c>,
/// <c>/items/{id}</c>, <c>/items/{id}/children</c>) für alle angemeldeten User mit <c>VisibleItemsFor</c> und <c>ETag</c>
/// (M2 Welle 0b), alles andere nur mit Policy <c>admin</c>. Bilder laden Browser und Player über das Bild-Token <c>st</c>.
/// </summary>
public static class ItemEndpoints
{
    public static RouteGroupBuilder MapItemEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var items = api.MapGroup("/items").WithTags("Items")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        items.MapGet("/", ListAsync)
            .WithName("listItems")
            .WithSummary("Item cards the user may see, sorted by sort key, cursor paging. kind = movie|show|season|episode. updatedSince for delta sync, ids for fetching known ids, header Snugshelf-Sync-Point. ETag over the content (signed image URLs, D17).")
            .AddOpenApiOperationTransformer(ArrayQueriesOptional)
            .AddOpenApiOperationTransformer(SyncPointHeaderDocumented)
            .WithDescription(DeltaSyncDescription + " ids (repeatable, at most 500 distinct): only these items, hidden or unknown ids are left out (400 request.invalid above 500). topLevel=true: only the listed top-level kinds (titles, no seasons or episodes), together with kind both filters apply. Filters yearFrom, yearTo, watched (own state; shows and seasons: no unwatched visible episode), resolution (sd|hd|uhd from the best version), favorite and watchlist (own state of the item itself). personId (repeatable, at most 10): titles credited with every listed person, role = cast|director (none = either; D155). collectionId: members of a collection the user sees (smart collections through their saved filter; unknown or hidden = no items). sort = title|addedAt|year|rating|userRating|releaseDate|watchlistAddedAt, desc, items without a value last in both directions. startAt = A-Z or # starts the title sort at that letter. A cursor is only valid for the same sort and direction. 400 item.cursor_invalid, item.field_invalid (unknown kind, sort, resolution or startAt), request.invalid (more than 500 ids).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status410Gone);
        items.MapGet("/ids", IdsAsync)
            .WithName("listItemIds")
            .WithSummary("Ids of every item the user may see (same visibility and clip rule as listItems, no removed items), sorted by id, no paging. ETag over the content, 304 while nothing changed.")
            .WithDescription("For an offline cache (D157 (5)): delete cached items of the requested scope (libraryId, kind) whose id is missing, fetch listed ids the cache does not have through listItems with ids. 400 item.field_invalid (unknown kind).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        items.MapGet("/facets", FacetsAsync)
            .WithName("getItemFacets")
            .WithSummary("Counts for the grid filters: total, genres, tags, collections, years and first letters (A-Z, #) of the sort key, same filters as listItems.")
            .WithDescription("topLevel=true: only the listed top-level kinds, as in listItems. collections lists TMDB/NFO collections, shared collections and the user's own personal ones (smart ones counted through their filter); scope=rules lists TMDB/NFO and shared ones only, the collections deletion rules act on (D155 (s)). 400 item.field_invalid.")
            .AddOpenApiOperationTransformer(ArrayQueriesOptional)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        items.MapGet("/{id:guid}", GetAsync)
            .WithName("getItem")
            .WithSummary("One item with external IDs, genres, tags, credits, versions, user state and signed image URLs. Admin fields only for admins. ETag over the content.")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/{id:guid}/children", ChildrenAsync)
            .WithName("getItemChildren")
            .WithSummary("Seasons of a show or episodes of a season as item cards, by number. includeRemoved only for admins. updatedSince for delta sync, header Snugshelf-Sync-Point. ETag over the content.")
            .WithDescription(DeltaSyncDescription + " 404 item.not_found.")
            .AddOpenApiOperationTransformer(SyncPointHeaderDocumented)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);
        items.MapGet("/{id:guid}/play-target", PlayTargetAsync)
            .WithName("getPlayTarget")
            .WithSummary("What Play starts (D122): a movie or episode itself, for a show or season the first unwatched episode with a file (specials only without other episodes), all watched = the first again.")
            .WithDescription("seasonId, seasonNumber and episodeNumber describe an episode target. resume = positionTicks > 0 and not watched; progress = positionTicks / (runtimeSeconds * 10^7) clamped to 0..1, none without resume. openSeasonId (show only): season of the last played visible episode, else the target's season, else the first season in getItemChildren order (season 0 only when it is the only one). 404 item.not_found. 409 item.nothing_to_play: no visible episode or file; for a show the problem carries openSeasonId.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapGet("/{id:guid}/theme", ThemeAsync)
            .WithName("getItemTheme")
            .WithSummary("Theme music of a movie or show (D125), audio/mpeg, audio/mp4 or audio/ogg with range requests. Use themeUrl from the item (seasons and episodes carry the show's), needs st, no header.")
            .WithDescription("401 media.token_invalid, media.token_expired. 404 theme.not_found (no theme, not visible, or theme music switched off on the server).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "audio/mpeg")
            .Produces(StatusCodes.Status206PartialContent, contentType: "audio/mpeg")
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/{id:guid}/previews", PreviewsAsync)
            .WithName("getItemPreviews")
            .WithSummary("Signed URLs of the preview frames (trickplay, D126) of a movie or episode in playback order, from the best version. Empty for shows, seasons and items without frames yet.")
            .WithDescription("404 item.not_found (unknown or not visible).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/{id:guid}/previews/{n:int}", PreviewAsync)
            .WithName("getItemPreview")
            .WithSummary("One preview frame (image/jpeg, 480 px wide). Use a URL from getItemPreviews, needs st, no header.")
            .WithDescription("401 media.token_invalid (also after the best version changed: fetch fresh URLs), media.token_expired. 404 item.not_found.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/{id:guid}/extras", ExtrasAsync)
            .WithName("getItemExtras")
            .WithSummary("Catalogue extras of a movie or show for its detail page (D155): trailers, gallery and the rating.")
            .WithDescription("trailers: YouTube trailers and teasers ranked by the viewer's trailer languages (audio language of the playback settings, server language, English, the original language; no language last), then official, then newest, at most 10; key is the YouTube video id. gallery: up to 20 backdrops (thumbUrl w300, url w1280) and 10 posters (w185, w780) as signed Snugshelf URLs. rating 0 to 100 and voteCount from the provider. From the catalogue provider of the item's catalogue id (D169 (10)). Empty (200) for seasons, episodes, items without a catalogue id, when that provider is not active or fails (logged). Data is cached for 30 minutes, shared with the Discover detail page. 404 item.not_found (unknown or not visible).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapPatch("/{id:guid}", PatchAsync)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("updateItem")
            .WithSummary("Edit metadata. Set fields become locked (refresh keeps them), unlock releases fields. episodeOrdering (shows, empty = library default) re-maps episodes by metadata-refresh (D48).")
            .WithDescription("400 item.field_invalid, item.setting_invalid, item.ordering_unavailable. 409 item.conflict (version), library.deleting.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/{id:guid}/refresh", RefreshAsync)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("refreshItem")
            .WithSummary("Refresh metadata of the item (its show for seasons and episodes) as job metadata-refresh, 202 { jobId }.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/{id:guid}/match", MatchAsync)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("matchItem")
            .WithSummary("Fix-match: replace the external IDs by the given one and lock them, then refresh. 202 { jobId }.")
            .WithDescription("provider is a metadata provider of the library's effective list (GET /metadata-providers) or one of its identity keys "
                + "(built-in tmdb: tmdb, imdb, tvdb); the provider validates the value. 400 item.match_invalid (unknown provider, invalid value, "
                + "season or episode). 409 library.deleting, metadata.no_provider (no metadata provider of the library is active).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapGet("/{id:guid}/match/candidates", MatchCandidatesAsync)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("listMatchCandidates")
            .WithSummary("Fix-match candidates from the search of a metadata provider of the library (top-level items), up to 20 in the provider's order, in the metadata language, with a signed posterUrl served by Snugshelf. Without query the item's title and year are used. Pick one with POST /items/{id}/match (provider, id).")
            .WithDescription("provider: a searching provider of the library's effective list (GET /metadata-providers), default the first active one. "
                + "400 item.match_invalid (season or episode, provider not in the list or without search), item.field_invalid. 409 metadata.no_provider "
                + "(no active searching provider, also TMDB without a key). 503 metadata.provider_unavailable (the provider is not reachable).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        items.MapDelete("/{id:guid}", PurgeAsync)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("purgeItem")
            .WithSummary("Hard delete a removed item with all descendants as job item-purge (D53), only with purge=true. 202 { jobId }.")
            .WithDescription("400 item.purge_required. 409 item.not_removed, item.protected, item.in_use, library.deleting.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("/libraries/{id:guid}/unmatched", UnmatchedAsync)
            .WithTags("Libraries")
            .WithName("listUnmatchedItems")
            .WithSummary("Top-level items of the library without an external id of an identity key of its metadata providers (built-in tmdb: tmdb, imdb, tvdb), for fix-match.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var images = api.MapGroup("/images").WithTags("Images");
        images.MapGet("/{id:guid}", ImageAsync)
            .WithName("getImage")
            .WithSummary("Image in a fixed width (160, 320, 640, 1280, 1920, others round up), format webp (default) or jpeg (avif is served as webp). Needs st from a signed URL, no header.")
            .WithDescription("400 image.width_invalid, image.format_invalid. 401 media.token_invalid, media.token_expired. 404 image.not_found.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "image/webp")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        images.MapGet("/tmdb/{name}", CandidatePosterAsync)
            .WithName("getCandidatePoster")
            .WithSummary("Image passed through from TMDB: poster of a fix-match candidate (admins only), photo of a person (D124) or a Discover image (D127, D149), any signed-in user with such a URL. Use posterUrl, photoUrl or the image URLs of Discover as given, needs st, no header.")
            .WithDescription("size = w185 (default), w300, w780 or w1280; the size is part of the signed URL, so a URL serves only the size it was signed for (Discover backdrops w300/w780/w1280, posters w185/w780, everything else w185). 400 image.path_invalid (file name or size). 401 media.token_invalid (also a token signed for another size), media.token_expired. 502 metadata.provider_unavailable.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        images.MapGet("/provider/{providerId}/{key}", ProviderImageAsync)
            .WithName("getProviderImage")
            .WithSummary("Image of a metadata or catalogue provider by its image key (D169): posters of fix-match candidates, person photos and Discover images of addon providers. Use the URLs as given, needs st, no header.")
            .WithDescription("key: 1 to 200 characters of A-Z, a-z, 0-9, '.', '_', '~', '-'. size: one of the provider's sizes, default its first; the size is "
                + "part of the signed URL. Answers JPEG, PNG or WebP with ETag (304 on If-None-Match) and Cache-Control private, max-age=600. "
                + "400 image.path_invalid (key or size). 401 media.token_invalid, media.token_expired. 404 image.not_found (unknown provider or image). "
                + "502 metadata.provider_unavailable (provider failed or answered no image).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        images.MapPost("/sign", SignAsync)
            .WithName("signImages")
            .WithSummary("Fresh signed URLs for image IDs the user may see (apps with offline cache). Unknown or hidden IDs are left out.")
            .WithDescription($"At most {ImageService.MaxSignIds} distinct imageIds per call (repeats count once). expiresAt of each entry is the end of "
                + "validity of its url (the end of the image window after the one it was signed in); sign again before it. 400 request.invalid: more than "
                + $"{ImageService.MaxSignIds} distinct ids.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<ItemCardPage>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, ItemService service, IItemKinds kinds, TimeProvider time, Guid? libraryId, string? kind, Guid? parentId,
        string? genre,
        DateTimeOffset? updatedSince, bool? includeRemoved, string? cursor, int? limit, int? yearFrom, int? yearTo, bool? watched,
        string? resolution, string? sort, bool? desc, string? startAt, bool? favorite, bool? watchlist, [FromQuery] Guid[]? personId, string? role,
        Guid? collectionId, [FromQuery] Guid[]? ids, bool? topLevel, CancellationToken cancellationToken)
    {
        var syncPoint = ItemService.SyncPoint(time.GetUtcNow());
        var wantedIds = ids is { Length: > 0 } ? ids.Distinct().ToList() : null;
        if (wantedIds is { Count: > ItemService.MaxLimit })
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, $"At most {ItemService.MaxLimit} ids.",
                text: ProblemText.Of("problems.request.invalid.items_too_many_ids", ("max", ItemService.MaxLimit)));
        if (!TryParseKind(kind, kinds, out var parsedKind))
            return UnknownKind(kind);
        if (!TryParseEnum<ItemSort>(sort, out var parsedSort))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"Unknown sort '{sort}'.",
                text: ProblemText.Of("problems.item.field_invalid.sort", ("value", sort)));
        if (await ViewerAsync(user, service, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var query = new ItemQuery(libraryId, parsedKind, parentId, genre, updatedSince, includeRemoved ?? false, cursor, limit,
            yearFrom, yearTo, watched, resolution, parsedSort ?? ItemSort.Title, desc ?? false, startAt, favorite, watchlist,
            personId is { Length: > 0 } ? personId : null, role, collectionId, Ids: wantedIds, TopLevel: topLevel ?? false);
        var result = await service.ListAsync(viewer, query, cancellationToken);
        return result.Value is { } page ? Synced(context, syncPoint, page) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<ItemIdList>, StatusCodeHttpResult, ProblemHttpResult>> IdsAsync(
        HttpContext context, ClaimsPrincipal user, ItemService service, IItemKinds kinds, Guid? libraryId, string? kind, CancellationToken cancellationToken)
    {
        if (!TryParseKind(kind, kinds, out var parsedKind))
            return UnknownKind(kind);
        if (await ViewerAsync(user, service, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Cached(context, await service.IdsAsync(viewer, libraryId, parsedKind, cancellationToken));
    }

    private static async Task<Results<Ok<ItemFacets>, ProblemHttpResult>> FacetsAsync(
        ClaimsPrincipal user, ItemService service, IItemKinds kinds, Guid? libraryId, string? kind, Guid? parentId, string? genre, bool? includeRemoved,
        int? yearFrom, int? yearTo, bool? watched, string? resolution, [FromQuery] Guid[]? personId, string? role, Guid? collectionId, string? scope,
        bool? topLevel, CancellationToken cancellationToken)
    {
        if (!TryParseKind(kind, kinds, out var parsedKind))
            return UnknownKind(kind);
        if (!TryParseEnum<ItemFacetScope>(scope, out var parsedScope))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"Unknown scope '{scope}' (grid, rules).",
                text: ProblemText.Of("problems.item.field_invalid.scope", ("value", scope)));
        if (await ViewerAsync(user, service, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var query = new ItemQuery(libraryId, parsedKind, parentId, genre, null, includeRemoved ?? false, null, null, yearFrom, yearTo, watched, resolution,
            PersonIds: personId is { Length: > 0 } ? personId : null, Role: role, CollectionId: collectionId, FacetScope: parsedScope ?? ItemFacetScope.Grid,
            TopLevel: topLevel ?? false);
        var result = await service.FacetsAsync(viewer, query, cancellationToken);
        return result.Value is { } facets ? TypedResults.Ok(facets) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<ItemPage>, StatusCodeHttpResult, ProblemHttpResult>> UnmatchedAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService service, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var result = await service.UnmatchedAsync(UserId(user), id, cursor, limit, cancellationToken);
        return result.Value is { } page ? Cached(context, page) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<ItemView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, service, cancellationToken) is { } viewer && await service.GetAsync(viewer, id, cancellationToken) is { } item
            ? Cached(context, item)
            : NotFound();

    private static async Task<Results<Ok<IReadOnlyList<ItemCard>>, StatusCodeHttpResult, ProblemHttpResult>> ChildrenAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService service, TimeProvider time, bool? includeRemoved, DateTimeOffset? updatedSince,
        CancellationToken cancellationToken)
    {
        var syncPoint = ItemService.SyncPoint(time.GetUtcNow());
        if (await ViewerAsync(user, service, cancellationToken) is not { } viewer)
            return NotFound();
        var result = await service.ChildrenAsync(viewer, id, includeRemoved ?? false, updatedSince, cancellationToken);
        return result.Value is { } children ? Synced(context, syncPoint, children) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<PlayTargetView>, ProblemHttpResult>> PlayTargetAsync(
        Guid id, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, service, cancellationToken) is not { } viewer)
            return NotFound();
        var result = await service.PlayTargetAsync(viewer, id, cancellationToken);
        if (result.Target is { } target)
            return TypedResults.Ok(target);
        var problem = ApiProblem.From(result);
        if (result.OpenSeasonId is { } openSeason)
            problem.ProblemDetails.Extensions[PlayTargetRules.OpenSeasonIdExtension] = openSeason;
        return problem;
    }

    private static async ValueTask<Snugshelf.Core.Items.ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await service.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    /// <summary>Antwort mit <c>ETag</c> über <see cref="ImageEtag"/> (304 bei gleichem Stand).</summary>
    private static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> Cached<T>(HttpContext context, T value) =>
        ImageEtag.OkOrNotModified(context, value).Result switch
        {
            Ok<T> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };

    /// <summary>
    /// Like <see cref="Cached{T}"/> with the header <see cref="SyncPointHeader"/> (D157 (3)), set first so a 304 carries it too.
    /// Body and <c>ETag</c> stay independent of the clock.
    /// </summary>
    private static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> Synced<T>(HttpContext context, DateTimeOffset syncPoint, T value)
    {
        context.Response.Headers[SyncPointHeader] = syncPoint.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        return Cached(context, value);
    }

    /// <summary>Response header of the delta-sync endpoints: server time before the query minus the overlap (RFC 3339, UTC).</summary>
    public const string SyncPointHeader = "Snugshelf-Sync-Point";

    private const string DeltaSyncDescription = "Delta sync (D157): updatedSince returns every item whose card may have changed for the caller since then (the item, its images, the caller's state, for seasons and shows the items below them, the show of a season or episode, the cleanup data behind deleteAt). Store the Snugshelf-Sync-Point header of the first page of a complete walk and send it as updatedSince of the next walk; repeated items are harmless. 410 sync.reset_required when the caller's library access, age limit or role changed or the database was restored after the walk that issued it started: walk again without updatedSince.";

    private static Task SyncPointHeaderDocumented(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        foreach (var status in new[] { "200", "304" })
        {
            if (operation.Responses?.TryGetValue(status, out var response) == true && response is OpenApiResponse concrete)
            {
                concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
                concrete.Headers[SyncPointHeader] = new OpenApiHeader
                {
                    Description = "Server time before the query minus 60 s (RFC 3339, UTC). Send it as updatedSince of the next walk.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
                };
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Leer = <c>null</c>, sonst nur bekannte Namen (ohne Zahlen, die <c>Enum.TryParse</c> auch nähme).</summary>
    // The request delegate generator marks a nullable array query parameter as required; binding still accepts it absent.
    private static Task ArrayQueriesOptional(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        foreach (var parameter in operation.Parameters ?? [])
        {
            if (parameter is OpenApiParameter { Name: "personId" or "ids" } optional)
                optional.Required = false;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// A <c>kind</c> query value: empty = none, else a registered kind by its API name, case-insensitive (<c>Movie</c> as today);
    /// anything else is refused (400 <c>item.field_invalid</c>).
    /// </summary>
    private static bool TryParseKind(string? value, IItemKinds kinds, out ItemKind? parsed)
    {
        parsed = null;
        if (string.IsNullOrEmpty(value))
            return true;
        if (!ItemKind.TryParse(value.ToLowerInvariant(), out var kind) || kinds.Describe(kind) is null)
            return false;
        parsed = kind;
        return true;
    }

    private static bool TryParseEnum<T>(string? value, out T? parsed)
        where T : struct, Enum
    {
        parsed = null;
        if (string.IsNullOrEmpty(value))
            return true;
        if (!Enum.TryParse<T>(value, ignoreCase: true, out var result) || int.TryParse(value, CultureInfo.InvariantCulture, out _))
            return false;
        parsed = result;
        return true;
    }

    private static async Task<Results<Ok<ItemView>, ProblemHttpResult>> PatchAsync(
        Guid id, ItemPatch patch, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken)
    {
        var result = await service.PatchAsync(UserId(user), id, patch, cancellationToken);
        return result.Value is { } item ? TypedResults.Ok(item) : ApiProblem.From(result);
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> RefreshAsync(
        Guid id, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.RefreshAsync(id, cancellationToken));

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> MatchAsync(
        Guid id, ItemMatchInput input, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.MatchAsync(id, input, cancellationToken));

    private static async Task<Results<Ok<IReadOnlyList<MatchCandidate>>, StatusCodeHttpResult, ProblemHttpResult>> MatchCandidatesAsync(
        Guid id, string? query, int? year, string? provider, HttpContext context, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken)
    {
        var result = await service.MatchCandidatesAsync(id, UserId(user), query, year, provider, cancellationToken);
        return result.Value is { } candidates ? Cached(context, candidates) : ApiProblem.From(result);
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> PurgeAsync(
        Guid id, bool? purge, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.PurgeAsync(id, purge ?? false, UserId(user), cancellationToken));

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> ImageAsync(
        Guid id, int? w, string? format, string? st, HttpContext context, ImageService images, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await images.GetAsync(id, st, w, format, cancellationToken);
        if (result.File is not { } file)
            return ApiProblem.From(result);
        // Nur so lange cachen, wie das Token gilt (ARCHITECTURE §7 „Caching“), das Token steckt in der URL.
        var seconds = Math.Max(0, (long)(file.ExpiresAt - time.GetUtcNow()).TotalSeconds);
        context.Response.Headers.CacheControl = $"private, max-age={seconds.ToString(CultureInfo.InvariantCulture)}";
        return TypedResults.PhysicalFile(file.Path, file.ContentType, entityTag: new EntityTagHeaderValue(file.ETag));
    }

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> ThemeAsync(
        Guid id, string? st, HttpContext context, ThemeService themes, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await themes.GetAsync(id, st, cancellationToken);
        if (result.File is not { } file)
            return ApiProblem.From(result);
        var seconds = Math.Max(0, (long)(file.ExpiresAt - time.GetUtcNow()).TotalSeconds);
        context.Response.Headers.CacheControl = $"private, max-age={seconds.ToString(CultureInfo.InvariantCulture)}";
        return TypedResults.PhysicalFile(file.Path, file.ContentType, enableRangeProcessing: true);
    }

    private static async Task<Results<Ok<ItemExtrasView>, StatusCodeHttpResult, ProblemHttpResult>> ExtrasAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService service, ItemExtrasService extras, CancellationToken cancellationToken) =>
        await ViewerAsync(user, service, cancellationToken) is { } viewer && await extras.GetAsync(viewer, id, cancellationToken) is { } view
            ? Cached(context, view)
            : NotFound();

    private static async Task<Results<Ok<Core.Playback.PreviewsView>, StatusCodeHttpResult, ProblemHttpResult>> PreviewsAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, TrickplayService previews, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId
            && await previews.ListAsync(userId, SnugshelfClaims.IsAdmin(user), id, cancellationToken) is { } view
            ? Cached(context, view)
            : NotFound();

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> PreviewAsync(
        Guid id, int n, string? st, HttpContext context, TrickplayService previews, TimeProvider time, CancellationToken cancellationToken)
    {
        var frame = await previews.GetAsync(id, n, st, cancellationToken);
        switch (frame.Outcome)
        {
            case PreviewOutcome.Ok:
                var seconds = Math.Max(0, (long)(frame.ExpiresAt - time.GetUtcNow()).TotalSeconds);
                context.Response.Headers.CacheControl = $"private, max-age={seconds.ToString(CultureInfo.InvariantCulture)}";
                return TypedResults.PhysicalFile(frame.Path!, "image/jpeg");
            case PreviewOutcome.TokenExpired:
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, ImageService.TokenExpiredCode, "The token has expired, fetch fresh URLs.");
            case PreviewOutcome.TokenInvalid:
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid token.");
            default:
                return NotFound();
        }
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> CandidatePosterAsync(
        string name, string? st, string? size, HttpContext context, CandidatePosters posters, CancellationToken cancellationToken)
    {
        var result = await posters.GetAsync(name, size, st, cancellationToken);
        if (result.Poster is not { } poster)
            return ApiProblem.From(result);
        context.Response.Headers.CacheControl = "private, max-age=600";
        return TypedResults.File(poster.Bytes, poster.ContentType);
    }

    private static async Task<Results<FileContentHttpResult, StatusCodeHttpResult, ProblemHttpResult>> ProviderImageAsync(
        string providerId, string key, string? st, string? size, HttpContext context, ProviderImageService images, CancellationToken cancellationToken)
    {
        var result = await images.GetAsync(providerId, key, size, st, cancellationToken);
        if (result.Bytes is not { } bytes)
            return ApiProblem.From(result);
        context.Response.Headers.CacheControl = "private, max-age=600";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.ETag = result.ETag;
        if (context.Request.Headers.IfNoneMatch.Any(v => v == result.ETag || v == "*"))
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        return TypedResults.File(bytes, result.ContentType);
    }

    private static async Task<Results<Ok<IReadOnlyList<SignedImage>>, ProblemHttpResult>> SignAsync(
        ImageSignRequest request, ClaimsPrincipal user, ImageService images, CancellationToken cancellationToken)
    {
        var ids = request.ImageIds ?? [];
        if (ImageService.TooManyToSign(ids))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, $"At most {ImageService.MaxSignIds} distinct image ids.",
                text: ProblemText.Of("problems.request.invalid.images_too_many_ids", ("max", ImageService.MaxSignIds)));
        return TypedResults.Ok(await images.SignAsync(UserId(user), SnugshelfClaims.IsAdmin(user), ids, cancellationToken));
    }

    private static Guid UserId(ClaimsPrincipal user) => SnugshelfClaims.UserId(user) ?? Guid.Empty;

    private static Results<Accepted<JobAccepted>, ProblemHttpResult> Accepted(ItemResult<Core.Jobs.JobEnqueueResult> result) =>
        result.Value is { } job
            ? TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId))
            : ApiProblem.From(result);

    private static ProblemHttpResult UnknownKind(string? kind) =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"Unknown kind '{kind}'.",
            text: ProblemText.Of("problems.item.field_invalid.kind", ("value", kind)));

    private static ProblemHttpResult NotFound() => ApiProblem.Create(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
}
