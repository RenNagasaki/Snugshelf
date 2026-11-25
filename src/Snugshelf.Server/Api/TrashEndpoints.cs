using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Jobs;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Papierkorb (ARCHITECTURE §7 „Löschen“, M4 Welle 0b-2, Plan <c>m4-actions</c>): Liste fertig, <c>restore</c>
/// (synchron unter <c>IJobLock</c> <c>trash</c>, 409 <c>cleanup.trash_busy</c>/<c>cleanup.trash_target_exists</c>/<c>cleanup.trash_done</c>)
/// und <c>DELETE</c> (Job <c>trash-purge</c> für den Eintrag, <c>202 { jobId }</c>) als Platzhalter. Nur Admins.
/// </summary>
public static class TrashEndpoints
{
    public static RouteGroupBuilder MapTrashEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var trash = api.MapGroup("/cleanup/trash").WithTags("Cleanup").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        trash.MapGet("/", ListAsync).WithName("listTrash")
            .WithSummary("Files in the trash, newest first; restored and purged ones only with includeDone (limit 1 to 500, default 100).")
            .Produces<IReadOnlyList<TrashEntryView>>();
        trash.MapPost("/{id:guid}/restore", (Guid id) => CleanupRuleEndpoints.Stub()).WithName("restoreTrashEntry")
            .WithSummary("Move the file back, never overwriting. 404 cleanup.trash_not_found, 409 cleanup.trash_target_exists, cleanup.trash_busy, cleanup.trash_done.")
            .Produces<TrashEntryView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        trash.MapDelete("/{id:guid}", (Guid id) => CleanupRuleEndpoints.Stub()).WithName("purgeTrashEntry")
            .WithSummary("Empty this entry now: 202 { jobId } (job trash-purge). 404 cleanup.trash_not_found, 409 cleanup.trash_done.")
            .Produces<JobEnqueueResult>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<TrashEntryView>>> ListAsync(bool? includeDone, int? limit, CleanupQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ListTrashAsync(includeDone ?? false, limit, cancellationToken));
}
