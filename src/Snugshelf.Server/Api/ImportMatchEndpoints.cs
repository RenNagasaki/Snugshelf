using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Entities;
using Snugshelf.Import;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Quell-Items und manuelle Zuordnung unter <c>/import/sources/{id}/items</c> (IMPORT „Matching“, D49). Nur Admins
/// (Quell-Pfade und Titel). Andockstelle M3.5 Welle 0, Umsetzung Plan <c>m35-rematch</c> (Welle 2), bis dahin 501.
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        items.MapGet("/", NotYetList)
            .WithName("listImportSourceItems")
            .WithSummary("Source items with status, match and suggestions (title + year, only for confirmation), paged by cursor.")
            .Produces<ImportSourceItemPage>();
        items.MapPut("/{sourceItemId:guid}/match", NotYetPut)
            .WithName("matchImportSourceItem")
            .WithSummary("Confirm a match (itemId) or mark as deliberately without match (itemId null), MatchedBy=Manual, as job import-rematch, 202 { jobId }. 400 import.item_not_found, 400 import.kind_mismatch, 409 import.item_not_eligible.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapDelete("/{sourceItemId:guid}/match", NotYetDelete)
            .WithName("unmatchImportSourceItem")
            .WithSummary("Release a manual match and rematch the source item locally, 202 { jobId }. 409 import.match_not_manual.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);
        items.MapPost("/match", NotYetBatch)
            .WithName("matchImportSourceItems")
            .WithSummary("Many manual matches as one job, all or nothing synchronously, 202 { jobId }. 400 import.batch_too_large (over 500), 400 import.batch_duplicate.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return api;
    }

    private static ProblemHttpResult NotYetList(Guid id, ImportMatchStatus? status, ImportMatchedBy? matchedBy, string? cursor, int? limit) =>
        ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetPut(Guid id, Guid sourceItemId, ManualMatchRequest body) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetDelete(Guid id, Guid sourceItemId) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetBatch(Guid id, ManualMatchBatch body) => ApiProblem.NotImplemented();
}
