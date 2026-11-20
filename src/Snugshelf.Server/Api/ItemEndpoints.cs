using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

public sealed record ImageSignRequest(IReadOnlyList<Guid>? ImageIds);

/// <summary>
/// <c>/items</c> (lesen, bearbeiten, Refresh, Fix-Match, harte Löschung), <c>GET /libraries/{id}/unmatched</c> und
/// <c>/images</c> (ARCHITECTURE §5, §7, D48, D53, Plan <c>m1-metadata</c>). Items in M1 nur für Admins, die User-Sicht mit
/// <c>VisibleItemsFor</c> und Altersfreigabe folgt in Welle 2. Bilder laden Browser und Player über das Bild-Token <c>st</c>.
/// </summary>
public static class ItemEndpoints
{
    public static RouteGroupBuilder MapItemEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var items = api.MapGroup("/items").WithTags("Items")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        items.MapGet("/", ListAsync)
            .WithName("listItems")
            .WithSummary("Items sorted by sort title, cursor paging. kind = movie|show|season|episode, updatedSince for delta sync.")
            .WithDescription("400 item.cursor_invalid, item.field_invalid (unknown kind).")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        items.MapGet("/{id:guid}", GetAsync)
            .WithName("getItem")
            .WithSummary("One item with external IDs, genres, tags, credits and signed image URLs.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/{id:guid}/children", ChildrenAsync)
            .WithName("getItemChildren")
            .WithSummary("Seasons of a show or episodes of a season, by number.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapPatch("/{id:guid}", PatchAsync)
            .WithName("updateItem")
            .WithSummary("Edit metadata. Set fields become locked (refresh keeps them), unlock releases fields. episodeOrdering (shows, empty = library default) re-maps episodes by metadata-refresh (D48).")
            .WithDescription("400 item.field_invalid, item.setting_invalid, item.ordering_unavailable. 409 item.conflict (version), library.deleting.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/{id:guid}/refresh", RefreshAsync)
            .WithName("refreshItem")
            .WithSummary("Refresh metadata of the item (its show for seasons and episodes) as job metadata-refresh, 202 { jobId }.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/{id:guid}/match", MatchAsync)
            .WithName("matchItem")
            .WithSummary("Fix-match: replace the external IDs by the given one (tmdb, imdb, tvdb) and lock them, then refresh. 202 { jobId }.")
            .WithDescription("400 item.match_invalid. 409 library.deleting.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapGet("/{id:guid}/match/candidates", MatchCandidatesAsync)
            .WithName("listMatchCandidates")
            .WithSummary("Fix-match candidates from a TMDB search (movies and shows), up to 20 in TMDB order, without image URLs. Without query the item's title and year are used. Pick one with POST /items/{id}/match (provider, id).")
            .WithDescription("400 item.match_invalid (season or episode), item.field_invalid. 503 metadata.provider_unavailable (no TMDB key or TMDB not reachable).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        items.MapDelete("/{id:guid}", PurgeAsync)
            .WithName("purgeItem")
            .WithSummary("Hard delete a removed item with all descendants as job item-purge (D53), only with purge=true. 202 { jobId }.")
            .WithDescription("400 item.purge_required. 409 item.not_removed, item.protected, item.in_use, library.deleting.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("/libraries/{id:guid}/unmatched", UnmatchedAsync)
            .WithTags("Libraries")
            .WithName("listUnmatchedItems")
            .WithSummary("Top-level items of the library without tmdb, imdb or tvdb ID, for fix-match.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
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
        images.MapPost("/sign", SignAsync)
            .WithName("signImages")
            .WithSummary("Fresh signed URLs for image IDs the user may see (apps with offline cache). Unknown or hidden IDs are left out.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<ItemPage>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, ItemService service, Guid? libraryId, string? kind, Guid? parentId, string? genre,
        DateTimeOffset? updatedSince, bool? includeRemoved, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        ItemKind? parsedKind = null;
        if (!string.IsNullOrEmpty(kind))
        {
            if (!Enum.TryParse<ItemKind>(kind, ignoreCase: true, out var k) || int.TryParse(kind, CultureInfo.InvariantCulture, out _))
                return ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"Unknown kind '{kind}'.");
            parsedKind = k;
        }
        var result = await service.ListAsync(UserId(user), new ItemQuery(libraryId, parsedKind, parentId, genre, updatedSince, includeRemoved ?? false, cursor, limit),
            unmatchedOnly: false, cancellationToken);
        return Page(result);
    }

    private static async Task<Results<Ok<ItemPage>, ProblemHttpResult>> UnmatchedAsync(
        Guid id, ClaimsPrincipal user, ItemService service, string? cursor, int? limit, CancellationToken cancellationToken) =>
        Page(await service.UnmatchedAsync(UserId(user), id, cursor, limit, cancellationToken));

    private static async Task<Results<Ok<ItemView>, ProblemHttpResult>> GetAsync(
        Guid id, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken) =>
        await service.GetAsync(UserId(user), id, cancellationToken) is { } item ? TypedResults.Ok(item) : NotFound();

    private static async Task<Results<Ok<IReadOnlyList<ItemView>>, ProblemHttpResult>> ChildrenAsync(
        Guid id, ClaimsPrincipal user, ItemService service, bool? includeRemoved, CancellationToken cancellationToken) =>
        await service.ChildrenAsync(UserId(user), id, includeRemoved ?? false, cancellationToken) is { } children ? TypedResults.Ok(children) : NotFound();

    private static async Task<Results<Ok<ItemView>, ProblemHttpResult>> PatchAsync(
        Guid id, ItemPatch patch, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken)
    {
        var result = await service.PatchAsync(UserId(user), id, patch, cancellationToken);
        return result.Value is { } item ? TypedResults.Ok(item) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> RefreshAsync(
        Guid id, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.RefreshAsync(id, cancellationToken));

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> MatchAsync(
        Guid id, ItemMatchInput input, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.MatchAsync(id, input, cancellationToken));

    private static async Task<Results<Ok<IReadOnlyList<MatchCandidate>>, ProblemHttpResult>> MatchCandidatesAsync(
        Guid id, string? query, int? year, ItemService service, CancellationToken cancellationToken)
    {
        var result = await service.MatchCandidatesAsync(id, query, year, cancellationToken);
        return result.Value is { } candidates ? TypedResults.Ok(candidates) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> PurgeAsync(
        Guid id, bool? purge, ClaimsPrincipal user, ItemService service, CancellationToken cancellationToken) =>
        Accepted(await service.PurgeAsync(id, purge ?? false, UserId(user), cancellationToken));

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> ImageAsync(
        Guid id, int? w, string? format, string? st, HttpContext context, ImageService images, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await images.GetAsync(id, st, w, format, cancellationToken);
        if (result.File is not { } file)
            return ApiProblem.Create(result.Status, result.Code!, result.Message!);
        // Nur so lange cachen, wie das Token gilt (ARCHITECTURE §7 „Caching“), das Token steckt in der URL.
        var seconds = Math.Max(0, (long)(file.ExpiresAt - time.GetUtcNow()).TotalSeconds);
        context.Response.Headers.CacheControl = $"private, max-age={seconds.ToString(CultureInfo.InvariantCulture)}";
        return TypedResults.PhysicalFile(file.Path, file.ContentType, entityTag: new EntityTagHeaderValue(file.ETag));
    }

    private static async Task<Ok<IReadOnlyList<SignedImage>>> SignAsync(
        ImageSignRequest request, ClaimsPrincipal user, ImageService images, CancellationToken cancellationToken) =>
        TypedResults.Ok(await images.SignAsync(UserId(user), SnugshelfClaims.IsAdmin(user), request.ImageIds ?? [], cancellationToken));

    private static Guid UserId(ClaimsPrincipal user) => SnugshelfClaims.UserId(user) ?? Guid.Empty;

    private static Results<Ok<ItemPage>, ProblemHttpResult> Page(ItemResult<ItemPage> result) =>
        result.Value is { } page ? TypedResults.Ok(page) : ApiProblem.Create(result.Status, result.Code!, result.Message!);

    private static Results<Accepted<JobAccepted>, ProblemHttpResult> Accepted(ItemResult<Core.Jobs.JobEnqueueResult> result) =>
        result.Value is { } job
            ? TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);

    private static ProblemHttpResult NotFound() => ApiProblem.Create(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
}
