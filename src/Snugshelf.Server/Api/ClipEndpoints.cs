using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.LiveTv;
using Snugshelf.Scanning.Clips;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/clips</c> (LIVE_TV "API"): the clip list, tag counts and manual tags of a clip item (<c>m6-clips</c>), all through
/// <see cref="ClipTagService"/>.
/// </summary>
public static class ClipEndpoints
{
    public static RouteGroupBuilder MapClipEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/clips", ListAsync)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("listClips")
            .WithSummary("Clip items by title, filtered by library, normalized tag and title text, keyset paged. Admins and channel creators.")
            .WithDescription("400 request.invalid (also an invalid cursor or limit). 403 channel.create_forbidden.")
            .RequireAuthorization()
            .Produces<ClipPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/clips/tags", ListTagsAsync)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("listClipTags")
            .WithSummary("Every clip tag with the number of clips carrying it, optionally for one library. Admins and channel creators.")
            .WithDescription("400 for a malformed libraryId (binding, no code). 403 channel.create_forbidden.")
            .RequireAuthorization()
            .Produces<IReadOnlyList<ClipTagCount>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapPut("/clips/{itemId:guid}/tags", ReplaceTagsAsync)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("replaceClipTags")
            .WithSummary("Replace the manual tags of a clip item; returns all tags of the clip. Admins and channel creators.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden. 404 item.not_found (unknown, invisible or not a clip).")
            .RequireAuthorization()
            .Produces<IReadOnlyList<string>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<ClipPage>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, ClipTagService service, Guid? libraryId, string? tag, string? q, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Answer(await service.ListAsync(userId, SnugshelfClaims.IsAdmin(user), libraryId, tag, q, cursor, limit, cancellationToken));
    }

    private static async Task<Results<Ok<IReadOnlyList<ClipTagCount>>, ProblemHttpResult>> ListTagsAsync(
        ClaimsPrincipal user, ClipTagService service, Guid? libraryId, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Answer(await service.ListTagsAsync(userId, SnugshelfClaims.IsAdmin(user), libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<IReadOnlyList<string>>, ProblemHttpResult>> ReplaceTagsAsync(
        Guid itemId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] IReadOnlyList<string>? tags, ClaimsPrincipal user, ClipTagService service,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Answer(await service.ReplaceManualAsync(userId, SnugshelfClaims.IsAdmin(user), itemId, tags, cancellationToken));
    }

    private static Results<Ok<T>, ProblemHttpResult> Answer<T>(ClipResult<T> result) =>
        result.Value is { } value ? TypedResults.Ok(value) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
