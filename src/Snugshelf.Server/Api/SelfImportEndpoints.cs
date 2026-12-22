using System.Security.Claims;
using Snugshelf.Import.SelfImport;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Self-import of the signed-in user under <c>/self-import/{type}</c> (D155 (h), (p)): sign in once to the source (PIN),
/// list the own servers, start a job for watchlist, playlists, watched state and ratings, read its state. Source-neutral:
/// <c>{type}</c> resolves the <see cref="ISelfImportSource"/> capability of an available type through the import source
/// registry, built-in (<c>plex</c>) or an addon's <c>&lt;addonId&gt;:&lt;name&gt;</c> with a URL-encoded colon. The token
/// never leaves the server and never reaches the database, a job parameter or a log.
/// </summary>
public static class SelfImportEndpoints
{
    public static RouteGroupBuilder MapSelfImportEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/self-import").WithTags("Import")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapPost("/{type}/pins", CreatePinAsync)
            .WithName("createSelfImportPin")
            .WithSummary("Start the sign-in: a PIN the user confirms at authUrl, then poll it. 404 import.source_type_unknown, 429 plex.rate_limited.")
            .Produces<SelfImportPinView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        group.MapGet("/{type}/pins/{pinId}", CheckPinAsync)
            .WithName("checkSelfImportPin")
            .WithSummary("State of the own PIN: pending, signedIn (with a one-time session id, valid 15 minutes) or expired. 404 plex.session_not_found for an unknown or foreign PIN.")
            .Produces<SelfImportPinStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        group.MapGet("/{type}/sessions/{session}/servers", ServersAsync)
            .WithName("listSelfImportServers")
            .WithSummary("Servers of the signed-in account; configured = an import source of this server exists (only those take playlists, watched state and ratings). 400 plex.token_expired.")
            .Produces<IReadOnlyList<SelfImportServerView>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        group.MapDelete("/{type}/sessions/{session}", Forget)
            .WithName("forgetSelfImportSession")
            .WithSummary("Forget the sign-in before it expires.")
            .Produces(StatusCodes.Status204NoContent);
        group.MapPost("/{type}/jobs", StartAsync)
            .WithName("startSelfImport")
            .WithSummary("Import into the signed-in user as a job, 202 { jobId }. Without a server only the watchlist; playlists, watched and ratings need a configured server (400 plex.server_not_configured). The session is used up. 400 plex.token_expired, 400 request.invalid (no part), 409 import.source_type_unavailable (the type's addon is not available now).")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapGet("/jobs/{jobId:guid}", GetJobAsync)
            .WithName("getSelfImportJob")
            .WithSummary("State of an own self-import job with its counters (self.*); the job fails with plex.token_expired after a restart, plex.rate_limited, plex.server_not_configured, plex.account_mapped_elsewhere, plex.account_skipped or plex.account_not_on_server. 404 jobs.not_found for any other job.")
            .Produces<SelfImportJobView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<IResult> CreatePinAsync(string type, ClaimsPrincipal user, HttpContext context, SelfImportService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Respond(context, await service.CreatePinAsync(userId, type, cancellationToken));
    }

    private static async Task<IResult> CheckPinAsync(string type, string pinId, ClaimsPrincipal user, HttpContext context, SelfImportService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Respond(context, await service.CheckPinAsync(userId, type, pinId, cancellationToken));
    }

    private static async Task<IResult> ServersAsync(string type, string session, ClaimsPrincipal user, HttpContext context, SelfImportService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Respond(context, await service.ServersAsync(userId, type, session, cancellationToken));
    }

    private static IResult Forget(string type, string session, ClaimsPrincipal user, SelfImportService service)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        service.Forget(userId, type, session);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> StartAsync(string type, SelfImportStart request, ClaimsPrincipal user, SelfImportService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await service.StartAsync(userId, type, request, cancellationToken);
        return result.Value is { } started
            ? TypedResults.Accepted($"self-import/jobs/{started.JobId}", new JobAccepted(started.JobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<IResult> GetJobAsync(Guid jobId, ClaimsPrincipal user, HttpContext context, SelfImportService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Respond(context, await service.GetJobAsync(userId, jobId, cancellationToken));
    }

    private static IResult Respond<T>(HttpContext context, SelfImportResult<T> result)
        where T : class
    {
        context.Response.Headers.CacheControl = "no-store";
        return result.Value is { } value ? TypedResults.Ok(value) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }
}
