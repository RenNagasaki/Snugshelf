using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>PUT /items/{id}/state</c> (ARCHITECTURE §7 „Benutzerstatus“, D28, D31, Plan <c>m2-state</c>): Gesehen/Ungesehen,
/// Favorit, Bewertung über <c>IUserItemStateService</c>. Sicht des Aufrufers wie bei <c>/items</c> über
/// <c>ItemService.ViewerAsync</c>.
/// </summary>
public static class ItemStateEndpoints
{
    public static RouteGroupBuilder MapItemStateEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPut("/items/{id:guid}/state", SetStateAsync)
            .WithTags("Items")
            .WithName("setItemState")
            .WithSummary("Set watched, favorite or rating (0-100, clearRating removes it) of an item for the signed-in user. Watched on a show or season applies to its visible episodes. Returns the new user state.")
            .WithDescription("400 item.state_invalid, item.state_too_large (more than 5000 episodes). 404 item.not_found (also for items the user may not see).")
            .RequireAuthorization()
            .Produces<UserStateView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<UserStateView>, ProblemHttpResult>> SetStateAsync(
        Guid id, StatePatch patch, ClaimsPrincipal user, ItemService items, IUserItemStateService states, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await states.SetAsync(viewer, id, patch, cancellationToken);
        return result.State is { } state ? TypedResults.Ok(state) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }
}
