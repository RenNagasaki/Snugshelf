using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Requests;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>/requests</c> (D146): requests from Discover into Sonarr/Radarr. Logic behind <see cref="IRequestService"/>.</summary>
public static class RequestEndpoints
{
    private const string SendFailures = "the code of the target's request backend, for Sonarr and Radarr snugshelf.arr.unreachable, snugshelf.arr.refused, "
        + "snugshelf.arr.season_unknown or snugshelf.arr.instance_gone";

    public static RouteGroupBuilder MapRequestEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var requests = api.MapGroup("/requests").WithTags("Requests").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        requests.MapGet("/", ListAsync)
            .WithName("listRequests")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("Requests, newest first, 50 per page: scope = mine|all (all only for admins), status = pending|approved|sent|available|declined|failed.")
            .WithDescription("400 request.invalid (unknown scope or status, page below 1), 403 media_request.forbidden (scope all without the admin role).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        requests.MapGet("/options", OptionsAsync)
            .WithName("requestOptions")
            .WithSummary("The request targets of a kind and quality with the live quality profiles, root folders and tags of their instances (advanced right). Never a base URL or API key.")
            .WithDescription("An instance that does not answer sets error (arr.unreachable and the other arr.* codes) on its targets. 400 request.invalid, 403 media_request.advanced_forbidden.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        requests.MapGet("/{id:guid}", GetAsync)
            .WithName("getRequest")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("One request. A foreign request answers 404 for users that are not admins.")
            .WithDescription("progress (0..1) while the *arr queue downloads a sent request; visibleToYou: the title is on the shelf in a library the requester can see; targetFallback: the chosen request target was deleted, sending uses the default of the quality without the overrides. 404 media_request.not_found.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        requests.MapPost("/", CreateAsync)
            .WithName("createRequest")
            .WithSummary("Request a catalogue title in standard or 4K (today only TMDB titles can be requested). Shows list the seasons (season 0 only when listed). With the auto-approve right of the quality it is sent at once, otherwise it waits for approval.")
            .WithDescription("Request target, profile, root folder and tags need the advanced right; otherwise the default request target of kind and quality decides. Seasons present, already requested or already held by Sonarr in the quality are dropped, the answer lists the requested ones. Presence counts every library, also those the requester cannot see; a movie present in the quality is already available, otherwise a movie Radarr already holds in the quality (monitored or with a file) is a duplicate. A standard request for a title with a sent or available 4K request on the same instance, or that the instance holds in 4K, is already available. The title goes on the requester's watchlist. Quotas count movie requests and show seasons of the last days in pending, approved, sent and available; the problem names the remaining count. A failed send answers 200 with status failed and failureCode (" + SendFailures + "). 400 request.invalid, media_request.season_invalid, media_request.advanced_unsupported (advanced fields for a target whose request backend offers none), a refusal code of the target's request backend (snugshelf.arr.overrides_invalid for Sonarr and Radarr); 403 media_request.forbidden, media_request.advanced_forbidden; 404 discover.not_found (also a provider that is not active); 409 feature.unavailable (no catalogue provider or no request backend is active, or the chosen target's service is not active, ADDONS.md 9.2; an unconfigured TMDB answered 503 before D169), media_request.quota_exceeded, media_request.duplicate, media_request.already_available, media_request.no_tvdb, media_request.no_target (also a title of a catalogue no request target serves, D169 (5)), media_request.target_invalid; 503 metadata.provider_unavailable.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        requests.MapDelete("/{id:guid}", CancelAsync)
            .WithName("cancelRequest")
            .WithSummary("Cancel a request: the owner while pending or failed, an admin in any status. Never changes Sonarr/Radarr.")
            .WithDescription("Waits for a send of the same title in flight. A request of another user answers 404 for users that are not admins. 404 media_request.not_found, 409 media_request.invalid_state, item.conflict.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var admin = requests.MapGroup("/").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapPost("/{id:guid}/approve", ApproveAsync)
            .WithName("approveRequest")
            .WithSummary("Approve a pending or failed request, optionally with another request target, profile, root folder, tags or seasons, and send it. version is required.")
            .WithDescription("A deleted request target falls back to the default of the quality without the overrides (targetFallback). Changed seasons must not overlap another open request of the quality. 400 request.invalid, media_request.season_invalid, media_request.advanced_unsupported (advanced fields for a target whose request backend offers none), a refusal code of the target's request backend (snugshelf.arr.overrides_invalid for Sonarr and Radarr); 404 media_request.not_found, discover.not_found; 409 item.conflict (stale version or a parallel decision), feature.unavailable (changed seasons of a show while no catalogue provider is active, without a season change the stored request data is used, D169 (5); or the request's service is not active), media_request.invalid_state, media_request.no_target, media_request.target_invalid, media_request.duplicate, media_request.already_available; 503 metadata.provider_unavailable (shows need the TMDB title). A failed send answers 200 with status failed and failureCode (" + SendFailures + ") and raises the admin notice media_request.send_failed.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        admin.MapPost("/{id:guid}/decline", DeclineAsync)
            .WithName("declineRequest")
            .WithSummary("Decline a pending or failed request with an optional reason (at most 500 characters). version is required.")
            .WithDescription("400 request.invalid, 404 media_request.not_found, 409 item.conflict, media_request.invalid_state.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        admin.MapPost("/{id:guid}/retry", RetryAsync)
            .WithName("retryRequest")
            .WithSummary("Send a failed request again.")
            .WithDescription("Sends exactly once more; the lookup finds an entry a timed-out send created. Without an active catalogue provider the stored request is sent (the anime rule of a show unknown, D169 (5)). 404 media_request.not_found, discover.not_found; 409 item.conflict, feature.unavailable (the request's service is not active), media_request.invalid_state, media_request.no_target, media_request.already_available; 503 metadata.provider_unavailable. A failed send answers 200 with status failed and failureCode (" + SendFailures + ").")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static RequestActor? Actor(ClaimsPrincipal user) =>
        SnugshelfClaims.UserId(user) is { } userId ? new RequestActor(userId, SnugshelfClaims.IsAdmin(user)) : null;

    private static ProblemHttpResult Problem<T>(RequestResult<T> result) => ApiProblem.From(result);

    private static async Task<Results<Ok<RequestPage>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken,
        string? scope = null, string? status = null, int page = 1)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        if (!Enum.TryParse<RequestScope>(scope ?? nameof(RequestScope.Mine), true, out var s) || !Enum.IsDefined(s) || page < 1)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Unknown scope or page below 1.",
                text: ProblemText.Of("problems.request.invalid.requests_list"));
        MediaRequestStatus? filter = null;
        if (status is not null)
        {
            if (!Enum.TryParse<MediaRequestStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
                return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Unknown status.",
                    text: ProblemText.Of("problems.request.invalid.requests_status"));
            filter = parsed;
        }
        var result = await service.ListAsync(actor, s, filter, page, cancellationToken);
        return result.Value is { } value ? ImageEtag.Cached(context, value) : Problem(result);
    }

    private static async Task<Results<Ok<RequestOptions>, ProblemHttpResult>> OptionsAsync(
        ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken, string? kind = null, bool is4K = false)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        if (!Enum.TryParse<DiscoverKind>(kind, true, out var k) || !Enum.IsDefined(k))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "kind is movie or show.",
                text: ProblemText.Of("problems.request.invalid.requests_kind"));
        var result = await service.OptionsAsync(actor, k, is4K, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : Problem(result);
    }

    private static async Task<Results<Ok<RequestView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.GetAsync(actor, id, cancellationToken);
        return result.Value is { } value ? ImageEtag.Cached(context, value) : Problem(result);
    }

    private static async Task<Results<Ok<RequestView>, ProblemHttpResult>> CreateAsync(
        RequestCreate request, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.CreateAsync(actor, request, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : Problem(result);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> CancelAsync(
        Guid id, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.CancelAsync(actor, id, cancellationToken);
        return result.Value ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<RequestView>, ProblemHttpResult>> ApproveAsync(
        Guid id, RequestDecision decision, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.ApproveAsync(actor, id, decision, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : Problem(result);
    }

    private static async Task<Results<Ok<RequestView>, ProblemHttpResult>> DeclineAsync(
        Guid id, RequestDecline decline, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.DeclineAsync(actor, id, decline, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : Problem(result);
    }

    private static async Task<Results<Ok<RequestView>, ProblemHttpResult>> RetryAsync(
        Guid id, ClaimsPrincipal user, IRequestService service, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
            return ApiProblem.NotSignedIn();
        var result = await service.RetryAsync(actor, id, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : Problem(result);
    }
}
