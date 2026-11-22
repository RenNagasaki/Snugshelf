using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Data.Items;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>PUT /items/{id}/state</c> (ARCHITECTURE §7 „Benutzerstatus“, D28, D31, M2 Welle 0b): Gesehen/Ungesehen, Favorit,
/// Bewertung über <c>IUserItemStateService</c>. Umsetzung Plan <c>m2-state</c>, bis dahin 501.
/// </summary>
public static class ItemStateEndpoints
{
    public static RouteGroupBuilder MapItemStateEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPut("/items/{id:guid}/state", SetState)
            .WithTags("Items")
            .WithName("setItemState")
            .WithSummary("Set watched, favorite or rating (0-100, clearRating removes it) of an item for the signed-in user. Watched on a show or season applies to its visible episodes. Returns the new user state.")
            .WithDescription("400 item.state_invalid. 404 item.not_found (also for items the user may not see).")
            .RequireAuthorization()
            .Produces<UserStateView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult SetState(Guid id, StatePatch patch) => ApiProblem.NotImplemented();
}
