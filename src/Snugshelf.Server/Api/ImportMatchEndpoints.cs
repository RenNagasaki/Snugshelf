using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Rematch;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Quell-Items und manuelle Zuordnung unter <c>/import/sources/{id}/items</c> (IMPORT „Matching“, D49). Nur Admins
/// (Quell-Pfade und Titel). Logik in <see cref="ImportMatchService"/> (Plan <c>m35-rematch</c>).
/// Erlaubt auch bei archivierten Quellen.
/// </summary>
public static class ImportMatchEndpoints
{
    public static RouteGroupBuilder MapImportMatchEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var items = api.MapGroup("/import/sources/{id:guid}/items").WithTags("Import")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        items.MapGet("/", ListAsync)
            .WithName("listImportSourceItems")
            .WithSummary("Source items with status, match and suggestions (title + year, only for confirmation), paged by cursor.")
            .Produces<ImportSourceItemPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        items.MapPut("/{sourceItemId:guid}/match", MatchAsync)
            .WithName("matchImportSourceItem")
            .WithSummary("Confirm a match (itemId) or mark as deliberately without match (itemId null), MatchedBy=Manual, as job import-rematch, 202 { jobId }. 404 import.source_item_not_found, 400 import.item_not_found, 400 import.kind_mismatch, 409 import.item_not_eligible. The job checks again and ends Failed (import.assignments_skipped) on a change.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapDelete("/{sourceItemId:guid}/match", UnmatchAsync)
            .WithName("unmatchImportSourceItem")
            .WithSummary("Release a manual match and rematch the source item locally, 202 { jobId }. 404 import.source_item_not_found, 409 import.match_not_manual.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/match", MatchManyAsync)
            .WithName("matchImportSourceItems")
            .WithSummary("Many manual matches as one job, all or nothing synchronously, 202 { jobId }. 400 import.batch_too_large (over 500), 400 import.batch_duplicate, 400 import.batch_invalid with errors per entry (sourceItemId, code). In the job each assignment is checked again, skipped ones end the job Failed (import.assignments_skipped).")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return api;
    }

    private static async Task<IResult> ListAsync(Guid id, ImportMatchStatus? status, ImportMatchedBy? matchedBy, string? cursor, int? limit,
        ImportMatchService service, CancellationToken cancellationToken)
    {
        var result = await service.ListAsync(id, status, matchedBy, cursor, limit, cancellationToken);
        return result.Value is { } page ? TypedResults.Ok(page) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<IResult> MatchAsync(Guid id, Guid sourceItemId, ManualMatchRequest body, ImportMatchService service, CancellationToken cancellationToken) =>
        Accepted(await service.MatchAsync(id, sourceItemId, body?.ItemId, cancellationToken));

    private static async Task<IResult> UnmatchAsync(Guid id, Guid sourceItemId, ImportMatchService service, CancellationToken cancellationToken) =>
        Accepted(await service.UnmatchAsync(id, sourceItemId, cancellationToken));

    private static async Task<IResult> MatchManyAsync(Guid id, ManualMatchBatch body, ImportMatchService service, CancellationToken cancellationToken)
    {
        var result = await service.MatchManyAsync(id, body ?? new ManualMatchBatch([]), cancellationToken);
        if (result.Job is { } job)
            return TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId));
        var extensions = new Dictionary<string, object?> { [ProblemCodes.Extension] = result.Code };
        if (result.Errors.Count > 0)
            extensions["errors"] = result.Errors;
        return TypedResults.Problem(statusCode: result.Status, title: result.Message, extensions: extensions);
    }

    private static IResult Accepted(Snugshelf.Import.Sources.ImportResult<JobEnqueueResult> result) =>
        result.Value is { } job
            ? TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
