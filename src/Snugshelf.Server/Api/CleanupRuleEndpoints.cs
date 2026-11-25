using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Jobs;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Regeln der Lösch-Regeln (ARCHITECTURE §7 „Löschen“, M4 Welle 0b-2). Lesen fertig, Schreiben (CRUD, <c>preview</c>,
/// <c>arm</c>, <c>disarm</c>, <c>run</c>) füllt <c>m4-rules</c>, bis dahin 501. Nur Admins.
/// Fehler laut Plan: 400 <c>cleanup.rule.*_invalid</c>, 404 <c>cleanup.rule.not_found</c>, 409 <c>cleanup.rule.name_taken</c>,
/// <c>cleanup.run_in_progress</c> (<c>PUT</c>/<c>DELETE</c>/<c>arm</c>/<c>disarm</c> holen <c>cleanup-run</c> per <c>TryAcquire</c>),
/// <c>cleanup.rule.history_baseline_missing</c> (nur <c>arm</c>), <c>item.conflict</c> (<c>Version</c>).
/// </summary>
public static class CleanupRuleEndpoints
{
    public static RouteGroupBuilder MapCleanupRuleEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var rules = api.MapGroup("/cleanup/rules").WithTags("Cleanup").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        rules.MapGet("/", ListAsync).WithName("listCleanupRules").WithSummary("All rules, by name.")
            .Produces<IReadOnlyList<CleanupRuleView>>();
        rules.MapGet("/{id:guid}", GetAsync).WithName("getCleanupRule").WithSummary("One rule. 404 cleanup.rule.not_found.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound);
        rules.MapPost("/", (CleanupRuleInput input) => Stub()).WithName("createCleanupRule")
            .WithSummary("Create a rule (always DryRun). 400 cleanup.rule.*, 409 cleanup.rule.name_taken.")
            .Produces<CleanupRuleView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPut("/{id:guid}", (Guid id, CleanupRuleInput input) => Stub()).WithName("updateCleanupRule")
            .WithSummary("Change a rule; a change to an armed rule's matching sends it back to DryRun (cleanup.rule.changed). 409 cleanup.run_in_progress, item.conflict.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapDelete("/{id:guid}", (Guid id) => Stub()).WithName("deleteCleanupRule")
            .WithSummary("Delete a rule: discards its paused run and releases its candidates. 409 cleanup.run_in_progress.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/preview", (Guid id, CleanupRuleInput? draft) => Stub()).WithName("previewCleanupRule")
            .WithSummary("Preview matches of the stored rule or of an unsaved draft in the body, with the users each item still waits for.")
            .Produces<CleanupPreview>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/arm", (Guid id) => Stub()).WithName("armCleanupRule")
            .WithSummary("Leave DryRun. 409 cleanup.rule.history_baseline_missing, cleanup.rule.read_only_mount, cleanup.rule.arr_missing, cleanup.run_in_progress.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/disarm", (Guid id) => Stub()).WithName("disarmCleanupRule")
            .WithSummary("Back to DryRun; releases pending candidates of the rule. 409 cleanup.run_in_progress.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/run", (Guid id) => Stub()).WithName("runCleanupRule")
            .WithSummary("Start a run by hand: 202 { jobId } (job cleanup-run). 409 cleanup.run_paused when a paused run waits for approval.")
            .Produces<JobEnqueueResult>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    internal static ProblemHttpResult Stub() => ApiProblem.NotImplemented();

    private static async Task<Ok<IReadOnlyList<CleanupRuleView>>> ListAsync(CleanupQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ListRulesAsync(cancellationToken));

    private static async Task<Results<Ok<CleanupRuleView>, ProblemHttpResult>> GetAsync(Guid id, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.GetRuleAsync(id, cancellationToken) is { } rule
            ? TypedResults.Ok(rule)
            : ApiProblem.Create(StatusCodes.Status404NotFound, CleanupErrors.RuleNotFound, "The rule does not exist.");
}
