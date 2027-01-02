using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Core.Problems;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Import-Läufe unter <c>/import/runs</c> (ARCHITECTURE §7 „Import“, IMPORT „Ablauf“, Plan <c>m35-merge</c>). Nur Admins.
/// Fachlogik in <c>Import/Runs/ImportRunService</c>. Kein Abbrechen eines laufenden Laufs (D94): Ein Lauf ist
/// wiederholbar, DryRun ist Standard, ein Job-Abbruch kommt frühestens mit M4.
/// </summary>
public static class ImportRunEndpoints
{
    public const string CsvFormat = "csv";

    public static RouteGroupBuilder MapImportRunEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var runs = api.MapGroup("/import/runs").WithTags("Import")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        runs.MapPost("/", StartAsync)
            .WithName("startImportRun")
            .WithSummary("Start a run (dry run by default) as job import-run, 202 { jobId }. Waits for a finished scan of every mapped library (Import:ScanWaitHours). 404 import.source_not_found, 409 import.source_archived, 409 import.source_type_unavailable (its addon is disabled or missing), 409 import.run_active.")
            .WithDescription("Job errors: import.scan_wait_expired, import.source_instance_mismatch, import.source_unreachable, import.source_bad_response, import.source_unauthorized, import.source_rate_limited, import.source_failed, import.source_type_unavailable (the type became unavailable while the run was queued), import.source_archived. Progress via the event import-progress.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        runs.MapGet("/", ListAsync)
            .WithName("listImportRuns")
            .WithSummary("Runs, newest first, optionally of one source. Without report (report = null), the report comes with GET /import/runs/{id}.");
        runs.MapGet("/{id:guid}", GetAsync)
            .WithName("getImportRun")
            .WithSummary("A run with its report (at most 500 unmatched items, unmatchedItemsTruncated). format=csv returns the whole report as CSV (text/csv). 404 import.run_not_found.")
            // Ein zweites Produces für 200 ersetzte Produces<ImportRunView> (OpenAPI nannte nur text/csv), deshalb trägt
            // der Transformer CSV neben dem JSON des Typed Results ein.
            .AddOpenApiOperationTransformer(AddCsvResponse)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        runs.MapPost("/{id:guid}/confirm-baseline", ConfirmBaselineAsync)
            .WithName("confirmImportBaseline")
            .WithSummary("Confirm accounts with read gaps and set HistoryBaselineAt for the libraries of the run's source (D19, D95). Only the newest executed run; idempotent once set. 404 import.run_not_found, 409 import.baseline_not_eligible.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static Task AddCsvResponse(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Responses?.TryGetValue("200", out var ok) == true && ok.Content is { } content)
            content["text/csv"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
        return Task.CompletedTask;
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> StartAsync(
        ImportRunCreate request, ImportRunService runs, CancellationToken cancellationToken)
    {
        var result = await runs.StartAsync(request, cancellationToken);
        return result.Value is { } jobId
            ? TypedResults.Accepted($"jobs/{jobId}", new JobAccepted(jobId))
            : ApiProblem.From(result);
    }

    private static async Task<Ok<IReadOnlyList<ImportRunView>>> ListAsync(Guid? importSourceId, ImportRunService runs, CancellationToken cancellationToken) =>
        TypedResults.Ok(await runs.ListAsync(importSourceId, cancellationToken));

    private static async Task<Results<Ok<ImportRunView>, ContentHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, string? format, ImportRunService runs, CancellationToken cancellationToken)
    {
        if (format is not null && !string.Equals(format, CsvFormat, StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "format must be csv or empty.",
                text: ProblemText.Of("problems.request.invalid.import_run_format"));
        if (await runs.GetAsync(id, cancellationToken) is not { } run)
            return ApiProblem.Create(StatusCodes.Status404NotFound, ImportErrors.RunNotFound, "The import run does not exist.");
        if (format is not null)
            return TypedResults.Text(ImportRunReports.Csv(run, ImportRunReports.Read(run.Report)), "text/csv; charset=utf-8");
        return TypedResults.Ok(ImportRunReports.View(run, withReport: true));
    }

    private static async Task<Results<Ok<IReadOnlyList<HistoryBaselineView>>, ProblemHttpResult>> ConfirmBaselineAsync(
        Guid id, ClaimsPrincipal user, ImportRunService runs, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await runs.ConfirmBaselineAsync(id, actorId, cancellationToken);
        return result.Value is { } views ? TypedResults.Ok(views) : ApiProblem.From(result);
    }
}
