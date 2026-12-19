using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Items;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/playlists</c> (D123): eigene Playlists jedes angemeldeten Users, fremde sind 404. Logik in
/// <see cref="PlaylistService"/>, Sicht des Aufrufers wie bei <c>/items</c> über <c>ItemService.ViewerAsync</c>.
/// </summary>
public static class PlaylistEndpoints
{
    public static RouteGroupBuilder MapPlaylistEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var playlists = api.MapGroup("/playlists").WithTags("Playlists")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        playlists.MapGet("/", ListAsync)
            .WithName("listPlaylists")
            .WithSummary("Own playlists, last changed first. entryCount counts only entries the user can currently see.");
        playlists.MapPost("/", CreateAsync)
            .WithName("createPlaylist")
            .WithSummary("Create a playlist (D123). name 1-100 characters after trimming. itemIds optional: movies and episodes as they are, a show or season becomes its visible episodes with a file in (season, episode) order, specials last; items already in the list are skipped.")
            .WithDescription("400 request.invalid (name), playlist.too_large (more than 1000 entries). 404 item.not_found (unknown or invisible item).")
            .Produces<PlaylistView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        playlists.MapGet("/{id:guid}", GetAsync)
            .WithName("getPlaylist")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("A playlist with its entries as item cards in order. Entries the user cannot see right now are left out, not deleted.")
            .WithDescription("404 playlist.not_found (also for playlists of other users).")
            .ProducesProblem(StatusCodes.Status404NotFound);
        playlists.MapPut("/{id:guid}", RenameAsync)
            .WithName("renamePlaylist")
            .WithSummary("Rename a playlist with the version last read.")
            .WithDescription("400 request.invalid (name). 404 playlist.not_found. 409 playlist.conflict (stale version or a concurrent change).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        playlists.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deletePlaylist")
            .WithSummary("Delete a playlist with all its entries.")
            .WithDescription("404 playlist.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        playlists.MapPost("/{id:guid}/items", AddItemsAsync)
            .WithName("addPlaylistItems")
            .WithSummary("Append items to a playlist, expanded and deduplicated like createPlaylist. Returns the playlist.")
            .WithDescription("400 request.invalid (itemIds missing), playlist.too_large. 404 playlist.not_found, item.not_found. 409 playlist.conflict (concurrent change).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        playlists.MapDelete("/{id:guid}/items/{entryId:guid}", RemoveEntryAsync)
            .WithName("removePlaylistEntry")
            .WithSummary("Remove one entry from a playlist.")
            .WithDescription("404 playlist.not_found, playlist.entry_not_found. 409 playlist.conflict (concurrent change).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        playlists.MapPut("/{id:guid}/order", ReorderAsync)
            .WithName("reorderPlaylist")
            .WithSummary("New order of the playlist: entryIds lists every entry of getPlaylist exactly once. Hidden entries keep their place between them. Returns the playlist.")
            .WithDescription("400 playlist.order_invalid. 404 playlist.not_found. 409 playlist.conflict (concurrent change).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<PlaylistSummary>>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? TypedResults.Ok(await service.ListAsync(viewer, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Created<PlaylistView>, ProblemHttpResult>> CreateAsync(
        PlaylistCreate input, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.CreateAsync(viewer, input, cancellationToken);
        return result.Value is { } playlist ? TypedResults.Created($"playlists/{playlist.Id}", playlist) : Problem(result);
    }

    private static async Task<Results<Ok<PlaylistView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.GetAsync(viewer, id, cancellationToken);
        return result.Value is { } playlist ? ImageEtag.Cached(context, playlist) : Problem(result);
    }

    private static async Task<Results<Ok<PlaylistView>, ProblemHttpResult>> RenameAsync(
        Guid id, PlaylistRename input, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await service.RenameAsync(viewer, id, input, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.DeleteAsync(viewer, id, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<PlaylistView>, ProblemHttpResult>> AddItemsAsync(
        Guid id, PlaylistItemsAdd input, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await service.AddItemsAsync(viewer, id, input, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> RemoveEntryAsync(
        Guid id, Guid entryId, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await service.RemoveEntryAsync(viewer, id, entryId, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<PlaylistView>, ProblemHttpResult>> ReorderAsync(
        Guid id, PlaylistOrder input, ClaimsPrincipal user, ItemService items, PlaylistService service, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await service.ReorderAsync(viewer, id, input, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static Results<Ok<PlaylistView>, ProblemHttpResult> OkOrProblem(ItemResult<PlaylistView> result) =>
        result.Value is { } playlist ? TypedResults.Ok(playlist) : Problem(result);

    private static ProblemHttpResult Problem<T>(ItemResult<T> result) => ApiProblem.Create(result.Status, result.Code!, result.Message!);

    private static async ValueTask<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;
}
