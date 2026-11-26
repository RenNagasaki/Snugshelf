using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Jobs;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Papierkorb (ARCHITECTURE §7 „Löschen“, M4 Welle 0b-2, Plan <c>m4-actions</c>): Liste fertig, <c>restore</c>
/// (synchron unter <c>IJobLock</c> <c>trash</c>, 409 <c>cleanup.trash_busy</c>/<c>cleanup.trash_target_exists</c>/<c>cleanup.trash_done</c>)
/// und <c>DELETE</c> (Job <c>trash-purge</c> für den Eintrag, <c>202 { jobId }</c>) über <see cref="TrashService"/>. Nur Admins.
/// </summary>
public static class TrashEndpoints
{
    public static RouteGroupBuilder MapTrashEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var trash = api.MapGroup("/cleanup/trash").WithTags("Cleanup").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        trash.MapGet("/", ListAsync).WithName("listTrash")
            .WithSummary("Files in the trash, newest first, cursor paging; restored and purged ones only with includeDone (limit 1 to 500, default 100). 400 item.cursor_invalid.")
            .Produces<TrashEntryPage>().ProducesProblem(StatusCodes.Status400BadRequest);
        trash.MapPost("/{id:guid}/restore", RestoreAsync).WithName("restoreTrashEntry")
            .WithSummary("Move the file back, never overwriting. 404 cleanup.trash_not_found, 409 cleanup.trash_target_exists, cleanup.trash_busy, cleanup.trash_done.")
            .Produces<TrashEntryView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        trash.MapDelete("/{id:guid}", PurgeAsync).WithName("purgeTrashEntry")
            .WithSummary("Empty this entry now: 202 { jobId } (job trash-purge). 404 cleanup.trash_not_found, 409 cleanup.trash_done.")
            .Produces<JobEnqueueResult>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static async Task<Results<Ok<TrashEntryPage>, ProblemHttpResult>> ListAsync(
        bool? includeDone, string? cursor, int? limit, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.ListTrashAsync(includeDone ?? false, cursor, limit, cancellationToken) is { } page ? TypedResults.Ok(page) : CleanupCandidateEndpoints.CursorInvalid();

    private static async Task<Results<Ok<TrashEntryView>, ProblemHttpResult>> RestoreAsync(
        Guid id, ClaimsPrincipal user, TrashService trash, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await trash.RestoreAsync(id, actorId, cancellationToken);
        return result.Value is { } entry ? TypedResults.Ok(entry) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Accepted<JobEnqueueResult>, ProblemHttpResult>> PurgeAsync(Guid id, TrashService trash, CancellationToken cancellationToken)
    {
        var result = await trash.RequestPurgeAsync(id, cancellationToken);
        return result.Value is { } job ? TypedResults.Accepted($"jobs/{job.JobId}", job) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }
}
