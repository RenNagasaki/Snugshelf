using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Core.Items;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Collections (D155 (k), (s)): <c>/collections</c>, <c>GET /libraries/{id}/collections</c> and the person search of the
/// person filter <c>GET /libraries/{id}/people</c>. Logic in <see cref="CollectionService"/> and
/// <see cref="LibraryPeopleService"/>, the caller's view through <c>ItemService.ViewerAsync</c> like <c>/items</c>.
/// </summary>
public static class CollectionEndpoints
{
    public static RouteGroupBuilder MapCollectionEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/libraries/{id:guid}/collections", ListAsync)
            .WithTags("Collections")
            .WithName("listLibraryCollections")
            .WithSummary("Collections of a library, by name: provider collections (kind provider: from the metadata provider, field provider, or an NFO set with provider null) with a title the user sees there, the library's shared collections and the user's own personal ones (manual or smart). itemCount and preview (up to 4 cards) count only titles the user sees.")
            .WithDescription("itemId: manual collections report containsItem for that title. 404 library.not_found (unknown, not accessible or being deleted).")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("/libraries/{id:guid}/people", PeopleAsync)
            .WithTags("Collections")
            .WithName("listLibraryPeople")
            .WithSummary("People credited on movies and shows of the library the user sees, for the person filter (D155): query (2 to 100 characters, every word starts a word of the name) or ids (up to 10, the people of chosen filter chips). role = cast|director (none = either). itemCount = titles in that role, most first; limit 1 to 50 (default 20).")
            .WithDescription("400 item.field_invalid (no query and no ids, query length, unknown role, too many ids). 404 library.not_found.")
            .AddOpenApiOperationTransformer(IdsOptional)
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var collections = api.MapGroup("/collections").WithTags("Collections")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        collections.MapGet("/{id:guid}", GetAsync)
            .WithName("getCollection")
            .WithSummary("A collection with a page of the titles the user sees, in the collection's order (manual: as arranged, provider: by year, smart: by title, its filter evaluated now). cursor from nextCursor, limit 1 to 500 (default 100). libraryId narrows a provider collection to one library.")
            .WithDescription("400 item.cursor_invalid. 404 collection.not_found (unknown, another user's personal collection, a library without access, or a provider collection without a visible title).")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        collections.MapPost("/", CreateAsync)
            .WithName("createCollection")
            .WithSummary("Create a manual or smart collection in a movie or show library. shared = true (admins only) makes it visible to everyone with access to the library, else it is personal and only its owner sees it. name 1 to 300 characters after trimming. A smart collection needs filter (genre, yearFrom, yearTo, resolution, personIds with role; at least one); a manual one takes optional itemIds as first titles.")
            .WithDescription("400 collection.name_invalid, collection.kind_invalid, collection.filter_invalid, collection.library_invalid, collection.wrong_library, collection.item_invalid, collection.too_large (more than 1000 titles). 403 collection.forbidden (shared without admin, guests). 404 library.not_found, item.not_found.")
            .Produces<CollectionView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        collections.MapPatch("/{id:guid}", PatchAsync)
            .WithName("updateCollection")
            .WithSummary("Rename a collection or replace the filter of a smart one; missing fields stay. Personal collections by their owner, shared ones by admins.")
            .WithDescription("400 collection.name_invalid, collection.filter_invalid, collection.kind_invalid (filter on a manual collection). 403 collection.forbidden. 404 collection.not_found. 409 collection.read_only (kind provider).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        collections.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteCollection")
            .WithSummary("Delete a manual or smart collection; the titles stay on the shelf.")
            .WithDescription("403 collection.forbidden. 404 collection.not_found. 409 collection.read_only (kind provider).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        collections.MapPut("/{id:guid}/items", ChangeItemsAsync)
            .WithName("changeCollectionItems")
            .WithSummary("Change the titles of a manual collection, in this order: remove takes titles out (unknown ones ignored), add appends movies and shows of the collection's library (present ones stay), order is the new order of every title you see afterwards (titles you cannot see keep their places). Returns the collection.")
            .WithDescription("400 collection.wrong_library (a title of another library), collection.item_invalid (not a movie or show), collection.order_invalid, collection.too_large. 403 collection.forbidden. 404 collection.not_found, item.not_found. 409 collection.read_only (kind provider), collection.not_manual (smart), collection.conflict (concurrent change).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<CollectionView>>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        Guid id, Guid? itemId, HttpContext context, ClaimsPrincipal user, ItemService items, CollectionService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? CachedOrProblem(context, await service.ListAsync(viewer, id, itemId, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<IReadOnlyList<PersonHit>>, StatusCodeHttpResult, ProblemHttpResult>> PeopleAsync(
        Guid id, string? query, [FromQuery] Guid[]? ids, string? role, int? limit, HttpContext context, ClaimsPrincipal user, ItemService items,
        LibraryPeopleService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? CachedOrProblem(context, await service.SearchAsync(viewer, id, query, ids is { Length: > 0 } ? ids : null, role, limit, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<CollectionPage>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, Guid? libraryId, string? cursor, int? limit, HttpContext context, ClaimsPrincipal user, ItemService items, CollectionService service,
        CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? CachedOrProblem(context, await service.GetAsync(viewer, id, libraryId, cursor, limit, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Created<CollectionView>, ProblemHttpResult>> CreateAsync(
        CollectionCreate input, ClaimsPrincipal user, ItemService items, CollectionService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.CreateAsync(viewer, input, cancellationToken);
        return result.Value is { } collection ? TypedResults.Created($"collections/{collection.Id}", collection) : Problem(result);
    }

    private static async Task<Results<Ok<CollectionView>, ProblemHttpResult>> PatchAsync(
        Guid id, CollectionPatch input, ClaimsPrincipal user, ItemService items, CollectionService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await service.PatchAsync(viewer, id, input, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, ItemService items, CollectionService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.DeleteAsync(viewer, id, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<CollectionView>, ProblemHttpResult>> ChangeItemsAsync(
        Guid id, CollectionItemsChange input, ClaimsPrincipal user, ItemService items, CollectionService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await service.ChangeItemsAsync(viewer, id, input, cancellationToken))
            : ApiProblem.NotSignedIn();

    // The request delegate generator marks a nullable array query parameter as required; binding still accepts it absent.
    private static Task IdsOptional(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Parameters?.FirstOrDefault(p => p.Name == "ids") is OpenApiParameter ids)
            ids.Required = false;
        return Task.CompletedTask;
    }

    private static Results<Ok<T>, ProblemHttpResult> OkOrProblem<T>(ItemResult<T> result) =>
        result.Code is null ? TypedResults.Ok(result.Value!) : Problem(result);

    private static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> CachedOrProblem<T>(HttpContext context, ItemResult<T> result) =>
        result.Code is null ? ImageEtag.Cached(context, result.Value!) : Problem(result);

    private static ProblemHttpResult Problem<T>(ItemResult<T> result) => ApiProblem.Create(result.Status, result.Code!, result.Message!);

    private static async ValueTask<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;
}
