using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Import;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Import-Läufe unter <c>/import/runs</c> (ARCHITECTURE §7 „Import“, IMPORT „Ablauf“). Nur Admins. Andockstelle M3.5
/// Welle 0, Umsetzung Plan <c>m35-merge</c>, bis dahin 501.
/// </summary>
public static class ImportRunEndpoints
{
    public static RouteGroupBuilder MapImportRunEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var runs = api.MapGroup("/import/runs").WithTags("Import")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        runs.MapPost("/", NotYetWith<ImportRunCreate>)
            .WithName("startImportRun")
            .WithSummary("Start a run (dry run by default) as job import-run, 202 { jobId }. Waits for a finished scan of every mapped library (Import:ScanWaitHours). 404 import.source_not_found, 409 import.source_archived, 409 import.run_active.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        runs.MapGet("/", NotYetForSource)
            .WithName("listImportRuns")
            .WithSummary("Runs, newest first, optionally of one source.")
            .Produces<IReadOnlyList<ImportRunView>>();
        runs.MapGet("/{id:guid}", NotYetForFormat)
            .WithName("getImportRun")
            .WithSummary("A run with its report. format=csv returns the report as CSV (text/csv).")
            .Produces<ImportRunView>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .ProducesProblem(StatusCodes.Status404NotFound);
        runs.MapPost("/{id:guid}/cancel", NotYetFor)
            .WithName("cancelImportRun")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        runs.MapPost("/{id:guid}/confirm-baseline", NotYetFor)
            .WithName("confirmImportBaseline")
            .WithSummary("Confirm accounts with read gaps and set HistoryBaselineAt for the libraries of the run (D19). 409 import.baseline_not_eligible.")
            .Produces<IReadOnlyList<HistoryBaselineView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static ProblemHttpResult NotYetWith<T>(T body) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetForSource(Guid? importSourceId) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetForFormat(Guid id, string? format) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetFor(Guid id) => ApiProblem.NotImplemented();
}
