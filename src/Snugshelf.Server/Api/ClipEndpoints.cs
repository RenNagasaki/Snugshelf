using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>PUT /clips/{itemId}/tags</c> (LIVE_TV "API"): manual tags of a clip item, <c>m6-clips</c>; until then 501.</summary>
public static class ClipEndpoints
{
    public static RouteGroupBuilder MapClipEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPut("/clips/{itemId:guid}/tags", ReplaceTags)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("replaceClipTags")
            .WithSummary("Replace the manual tags of a clip item; returns all tags of the clip. Admins and channel creators.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden. 404 item.not_found (unknown, invisible or not a clip).")
            .RequireAuthorization()
            .Produces<IReadOnlyList<string>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult ReplaceTags(Guid itemId, IReadOnlyList<string> tags) => ApiProblem.NotImplemented();
}
