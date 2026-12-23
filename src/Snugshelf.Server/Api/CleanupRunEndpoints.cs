using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Läufe (ARCHITECTURE §7 „Löschen“, D105, M4 Welle 0b-2): Liste, Detail (mit den Treffern eines DryRun) und
/// <c>discard</c> fertig, <c>approve</c> füllt <c>m4-candidates</c>. Nur Admins.
/// </summary>
public static class CleanupRunEndpoints
{
    public static RouteGroupBuilder MapCleanupRunEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var runs = api.MapGroup("/cleanup/runs").WithTags("Cleanup").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        runs.MapGet("/", ListAsync).WithName("listCleanupRuns").WithSummary("Runs, newest first, optionally of one rule (limit 1 to 500, default 100).")
            .Produces<IReadOnlyList<CleanupRunView>>();
        runs.MapGet("/{id:guid}", GetAsync).WithName("getCleanupRun")
            .WithSummary("One run; runItems lists the matches of a DryRun. 404 cleanup.run_not_found.")
            .Produces<CleanupRunView>().ProducesProblem(StatusCodes.Status404NotFound);
        runs.MapPost("/{id:guid}/approve", ApproveAsync).WithName("approveCleanupRun")
            .WithSummary("Approve a paused run (limits or restore); it continues as job. 409 cleanup.run_not_paused.")
            .Produces<CleanupRunView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        runs.MapPost("/{id:guid}/discard", DiscardAsync).WithName("discardCleanupRun")
            .WithSummary("Discard a paused run without deleting; its candidates stay pending. 404 cleanup.run_not_found, 409 cleanup.run_not_paused, cleanup.run_in_progress.")
            .Produces<CleanupRunView>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<CleanupRunView>>> ListAsync(Guid? ruleId, int? limit, CleanupQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ListRunsAsync(ruleId, limit, cancellationToken));

    private static async Task<Results<Ok<CleanupRunView>, ProblemHttpResult>> GetAsync(Guid id, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.GetRunAsync(id, cancellationToken) is { } run ? TypedResults.Ok(run) : NotFound();

    private static async Task<Results<Ok<CleanupRunView>, ProblemHttpResult>> DiscardAsync(Guid id, CleanupQueries queries, CancellationToken cancellationToken)
    {
        var (outcome, run) = await queries.DiscardRunAsync(id, cancellationToken);
        return outcome switch
        {
            CleanupDiscardOutcome.Discarded => TypedResults.Ok(run!),
            CleanupDiscardOutcome.NotFound => NotFound(),
            CleanupDiscardOutcome.NotPaused => ApiProblem.Create(StatusCodes.Status409Conflict, CleanupErrors.RunNotPaused, "The run is not paused."),
            _ => ApiProblem.Create(StatusCodes.Status409Conflict, CleanupErrors.RunInProgress, "A cleanup run is in progress.",
                text: ProblemText.Of("problems.cleanup.run_in_progress.discard")),
        };
    }

    /// <summary>Plan <c>m4-candidates</c>: <see cref="CleanupRunApproval"/> (R-H1, Job über <c>ReleaseWaitingAsync</c>).</summary>
    private static async Task<Results<Ok<CleanupRunView>, ProblemHttpResult>> ApproveAsync(Guid id, CleanupRunApproval approval, CancellationToken cancellationToken)
    {
        var result = await approval.ApproveAsync(id, cancellationToken);
        return result.Outcome switch
        {
            CleanupApproveOutcome.Approved => TypedResults.Ok(result.Run!),
            CleanupApproveOutcome.NotFound => NotFound(),
            CleanupApproveOutcome.NotPaused => ApiProblem.Create(StatusCodes.Status409Conflict, CleanupErrors.RunNotPaused, "The run is not paused."),
            _ => ApiProblem.Create(StatusCodes.Status409Conflict, CleanupErrors.RunInProgress, "A cleanup run is in progress.",
                text: ProblemText.Of("problems.cleanup.run_in_progress.approve")),
        };
    }

    private static ProblemHttpResult NotFound() => ApiProblem.Create(StatusCodes.Status404NotFound, CleanupErrors.RunNotFound, "The run does not exist.");
}
