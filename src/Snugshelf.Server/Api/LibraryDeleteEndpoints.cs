using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>DELETE /libraries/{id}</c> (Job <c>library-delete</c>) und <c>POST /libraries/{id}/cancel-delete</c> (D53, Plan
/// <c>m1-metadata</c>). Nur Admins.
/// </summary>
public static class LibraryDeleteEndpoints
{
    public static RouteGroupBuilder MapLibraryDeleteEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var libraries = api.MapGroup("/libraries").WithTags("Libraries")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        libraries.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteLibrary")
            .WithSummary("Delete a library (database entries only, never files) as job library-delete.")
            .WithDescription("Sets deletingAt (library hidden from users, writes → 409 library.deleting) and answers 202 { jobId }. "
                + "Again on a library with deletingAt (failed job, restore) continues the deletion. "
                + "409 library.deleting (job queued or running), 409 item.in_use (open playback session).");
        libraries.MapPost("/{id:guid}/cancel-delete", CancelAsync)
            .WithName("cancelLibraryDelete")
            .WithSummary("Bring back a library marked for deletion and queue a scan. Items deleted by earlier batches come back without history.")
            .WithDescription("409 library.not_deleting, 409 library.deleting (a library-delete job is queued or running).");
        return api;
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, LibraryService libraries, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        var result = await libraries.DeleteAsync(id, actorId, cancellationToken);
        return result.JobId is { } jobId
            ? TypedResults.Accepted($"jobs/{jobId}", new JobAccepted(jobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<LibraryView>, ProblemHttpResult>> CancelAsync(
        Guid id, ClaimsPrincipal user, LibraryService libraries, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        var result = await libraries.CancelDeleteAsync(id, actorId, cancellationToken);
        return result.Library is { } library ? TypedResults.Ok(library) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }
}
