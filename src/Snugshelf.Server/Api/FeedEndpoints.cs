using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Items;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Api;

/// <summary>
/// Feed libraries (contract 1.6.0, decision 14): the caller's follows per library, the entries of the followed sources,
/// the watched state and position per entry and the play target an addon's feed source names. Logic in
/// <c>Snugshelf.Integrations.Feeds.Follows</c>.
/// </summary>
public static class FeedEndpoints
{
    private const string Visibility = "The library must be visible to the caller (admins: every library), never one being deleted: 404 library.not_found.";

    private const string EntryVisibility = "404 feed.not_found: unknown entry, or its source is not followed by the caller in a library the caller sees.";

    public static RouteGroupBuilder MapFeedEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var libraries = api.MapGroup("/libraries/{id:guid}/feeds").WithTags("Feeds").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        libraries.MapGet("", ListFollowsAsync)
            .WithName("listFeedFollows")
            .WithSummary("The caller's follows of this library by source title, with the source's title, thumbnail URL (as the source returned it), addon id "
                + "and available (the addon serves its feed source now).")
            .WithDescription(Visibility);
        libraries.MapPost("", FollowAsync)
            .WithName("followFeed")
            .RequireRateLimiting(RateLimitPolicies.Search)
            .WithSummary("Follow a feed by what the user typed (input: a URL, handle or id). source = an addon id asks only that source; without it the available "
                + "sources serving the library's type are asked in registry order and the first that finds a feed wins. 201 with the new follow (a new feed "
                + "is fetched right away by the job feed-fetch), 200 when the caller already follows it here.")
            .WithDescription("400 feed.input_invalid: input missing, longer than 2048 characters or with control characters, or a source refused it "
                + "(extension addonCode = <addonId>.<code>). 404 feed.not_found: no source found a feed. 409 feature.unavailable: no available feed source serves the "
                + "library's type (or not the given source). 429 request.rate_limited (policy search). 502 feed.source_failed: a source call failed and no other "
                + "source found the feed. " + Visibility)
            .Produces<FeedFollowView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapDelete("/{followId:guid}", UnfollowAsync)
            .WithName("unfollowFeed")
            .WithSummary("Stop following: removes the caller's follow; entries and the caller's states stay.")
            .WithDescription("404 feed.not_found: not a follow of the caller in this library. " + Visibility)
            .Produces(StatusCodes.Status204NoContent);
        libraries.MapGet("/entries", ListEntriesAsync)
            .WithName("listFeedEntries")
            .WithSummary("Entries of the sources the caller follows in this library, newest first, 50 per page, entries the source no longer lists left out, "
                + "with the caller's watched flag and position. cursor = nextCursor of the previous page.")
            .WithDescription("400 request.invalid: cursor is not a cursor of this list. " + Visibility)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        var entries = api.MapGroup("/feeds/entries/{entryId:guid}").WithTags("Feeds").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        entries.MapPut("/state", SetStateAsync)
            .WithName("setFeedEntryState")
            .WithSummary("Set watched (true = watched now, false = not watched) and/or the position in seconds (0 to 604800); missing fields stay. "
                + "Also for an entry the source no longer lists or whose addon is not available.")
            .WithDescription("400 request.invalid: neither field or the position out of range. " + EntryVisibility)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        entries.MapGet("/play", GetPlayTargetAsync)
            .WithName("getFeedEntryPlayTarget")
            .WithSummary("How the entry plays: engine (one of the addon's engines) and the parameters object the engine reads, asked from the entry's source.")
            .WithDescription("404 feed.not_found: also an entry the source no longer lists or that its source no longer plays. 409 feature.unavailable: the "
                + "entry's addon is not available. 502 feed.source_failed: the source call failed. " + EntryVisibility)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        return api;
    }

    private static async Task<Results<Ok<FeedFollowList>, ProblemHttpResult>> ListFollowsAsync(
        Guid id, ClaimsPrincipal user, IItemVisibilityCache visibility, IFeedFollowService feeds, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await feeds.ListFollowsAsync(viewer, id, cancellationToken));
    }

    private static async Task<Results<Created<FeedFollowView>, Ok<FeedFollowView>, ProblemHttpResult>> FollowAsync(
        Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FeedFollowInput? input, ClaimsPrincipal user, IItemVisibilityCache visibility,
        IRequestLanguage language, IFeedFollowService feeds, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await feeds.FollowAsync(viewer, id, input, await language.GetAsync(cancellationToken), cancellationToken);
        if (!result.IsOk)
            return Problem(result);
        var followed = result.Value!;
        return followed.Created ? TypedResults.Created((string?)null, followed.Follow) : TypedResults.Ok(followed.Follow);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> UnfollowAsync(
        Guid id, Guid followId, ClaimsPrincipal user, IItemVisibilityCache visibility, IFeedFollowService feeds, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await feeds.UnfollowAsync(viewer, id, followId, cancellationToken);
        return result.IsOk ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<FeedEntryPage>, ProblemHttpResult>> ListEntriesAsync(
        Guid id, ClaimsPrincipal user, IItemVisibilityCache visibility, IFeedFollowService feeds, CancellationToken cancellationToken, string? cursor = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await feeds.ListEntriesAsync(viewer, id, cursor, cancellationToken));
    }

    private static async Task<Results<Ok<FeedEntryStateView>, ProblemHttpResult>> SetStateAsync(
        Guid entryId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FeedEntryStateInput? input, ClaimsPrincipal user,
        IItemVisibilityCache visibility, IFeedFollowService feeds, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await feeds.SetStateAsync(viewer, entryId, input, cancellationToken));
    }

    private static async Task<Results<Ok<FeedPlayTargetView>, ProblemHttpResult>> GetPlayTargetAsync(
        Guid entryId, ClaimsPrincipal user, IItemVisibilityCache visibility, IFeedFollowService feeds, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await feeds.GetPlayTargetAsync(viewer, entryId, cancellationToken));
    }

    private static async Task<ItemViewer?> ViewerAsync(ClaimsPrincipal user, IItemVisibilityCache visibility, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await visibility.GetViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    private static Results<Ok<T>, ProblemHttpResult> Answer<T>(FeedResult<T> result) =>
        result.IsOk ? TypedResults.Ok(result.Value!) : Problem(result);

    private static ProblemHttpResult Problem<T>(FeedResult<T> result) =>
        result is { AddonCode: { } addonCode, Text: { } text }
            ? ApiProblem.Create(result.Status, result.Code!, result.Message!, text: text, fields: result.Fields,
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [FeedErrors.AddonCodeExtension] = addonCode })
            : ApiProblem.From(result);
}
