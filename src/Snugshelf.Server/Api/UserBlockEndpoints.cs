using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Data.Social;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// The caller's blocks (VIEWS.md 8.2, guideline 1.2): a blocked user's reviews and recommendations are hidden for the
/// caller everywhere, including recommendation notifications created before the block; the blocked user notices
/// nothing. Every signed-in user.
/// </summary>
public static class UserBlockEndpoints
{
    public static RouteGroupBuilder MapUserBlockEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/users/me/blocks").WithTags("Account").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapGet("", ListAsync)
            .WithName("listOwnBlocks")
            .WithSummary("The users the caller blocked, by name, each with the time of the block.");
        group.MapPut("/{userId:guid}", BlockAsync)
            .WithName("blockUser")
            .WithSummary("Block a user: their reviews (and their share of review lists) and recommendations, including notifications of "
                + "earlier recommendations, are hidden for the caller; a new recommendation from them is stored but notifies nobody. "
                + "Blocking again is fine. The event user-blocks reaches the caller's other clients.")
            .WithDescription("400 social.block_self: the caller. 404 social.block_unknown_user: unknown user.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapDelete("/{userId:guid}", UnblockAsync)
            .WithName("unblockUser")
            .WithSummary("Unblock a user: their reviews, open recommendations and notifications show again (dismissed or deleted ones stay gone). "
                + "No block is fine. The event user-blocks reaches the caller's other clients.");
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<BlockedUserView>>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, UserBlockService blocks, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return ImageEtag.OkOrNotModified(context, await blocks.ListAsync(userId, cancellationToken)).Result switch
        {
            Ok<IReadOnlyList<BlockedUserView>> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> BlockAsync(
        Guid userId, ClaimsPrincipal user, UserBlockService blocks, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } callerId)
            return ApiProblem.NotSignedIn();
        var result = await blocks.BlockAsync(callerId, userId, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : ApiProblem.Create(result.Status, result.Code, result.Message!);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> UnblockAsync(
        Guid userId, ClaimsPrincipal user, UserBlockService blocks, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } callerId)
            return ApiProblem.NotSignedIn();
        await blocks.UnblockAsync(callerId, userId, cancellationToken);
        return TypedResults.NoContent();
    }
}
