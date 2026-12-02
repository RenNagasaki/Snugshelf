using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/clips</c> (LIVE_TV "API"): the clip list, tag counts and manual tags of a clip item, <c>m6-clips</c>; until then
/// 501.
/// </summary>
public static class ClipEndpoints
{
    public static RouteGroupBuilder MapClipEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/clips", List)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("listClips")
            .WithSummary("Clip items by title, filtered by library, normalized tag and title text, keyset paged. Admins and channel creators.")
            .WithDescription("400 request.invalid (also an invalid cursor or limit). 403 channel.create_forbidden.")
            .RequireAuthorization()
            .Produces<ClipPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        api.MapGet("/clips/tags", ListTags)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("listClipTags")
            .WithSummary("Every clip tag with the number of clips carrying it, optionally for one library. Admins and channel creators.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden.")
            .RequireAuthorization()
            .Produces<IReadOnlyList<ClipTagCount>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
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

    private static ProblemHttpResult List(Guid? libraryId, string? tag, string? q, string? cursor, int? limit) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ListTags(Guid? libraryId) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ReplaceTags(Guid itemId, IReadOnlyList<string> tags) => ApiProblem.NotImplemented();
}
