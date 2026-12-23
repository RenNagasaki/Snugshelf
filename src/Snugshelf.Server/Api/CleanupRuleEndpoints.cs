using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Jobs;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Regeln der Lösch-Regeln (ARCHITECTURE §7 „Löschen“, M4 Welle 0b-2). Lesen aus Welle 0b-2, Schreiben (CRUD, <c>preview</c>,
/// <c>arm</c>, <c>disarm</c>, <c>run</c>) und <c>templates</c> über <see cref="CleanupRuleService"/> (<c>m4-rules</c>). Nur Admins.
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
        rules.MapGet("/templates", Templates).WithName("listCleanupRuleTemplates")
            .WithSummary("Rule templates for typical scenarios (watched-days, never-watched-days, disk-low), as input for POST without libraries.")
            .Produces<IReadOnlyList<CleanupRuleTemplate>>();
        rules.MapGet("/vocabulary", () => TypedResults.Ok(CleanupConditions.Vocabulary)).WithName("getCleanupRuleVocabulary")
            .WithSummary("Fields, operators, value kinds, fixed values and limits of the condition tree; the same table the server validates against.")
            .Produces<CleanupVocabulary>();
        rules.MapGet("/{id:guid}", GetAsync).WithName("getCleanupRule").WithSummary("One rule. 404 cleanup.rule.not_found.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound);
        rules.MapPost("/", CreateAsync).WithName("createCleanupRule")
            .WithSummary("Create a rule (always DryRun). 400 cleanup.rule.*, 409 cleanup.rule.name_taken.")
            .Produces<CleanupRuleView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPut("/{id:guid}", UpdateAsync).WithName("updateCleanupRule")
            .WithSummary("Change a rule; a change to an armed rule's matching sends it back to DryRun (cleanup.rule.changed). 409 cleanup.run_in_progress, item.conflict.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapDelete("/{id:guid}", DeleteAsync).WithName("deleteCleanupRule")
            .WithSummary("Delete a rule: discards its paused run and releases its candidates. 409 cleanup.run_in_progress.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/preview", PreviewAsync).WithName("previewCleanupRule")
            .WithSummary("Preview matches of the stored rule or of an unsaved draft in the body, with the users each item still waits for.")
            .Produces<CleanupPreview>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/arm", ArmAsync).WithName("armCleanupRule")
            .WithSummary("Leave DryRun. 409 cleanup.rule.history_baseline_missing, cleanup.rule.read_only_mount, cleanup.rule.arr_missing (no *arr instance covers a library of the rule), cleanup.arr_unavailable (coverage unknown because an instance did not answer), cleanup.run_in_progress.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/disarm", DisarmAsync).WithName("disarmCleanupRule")
            .WithSummary("Back to DryRun; releases pending candidates of the rule. 409 cleanup.run_in_progress.")
            .Produces<CleanupRuleView>().ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        rules.MapPost("/{id:guid}/run", RunAsync).WithName("runCleanupRule")
            .WithSummary("Start a run by hand: 202 { jobId } (job cleanup-run). 409 cleanup.run_paused when a paused run waits for approval.")
            .Produces<JobEnqueueResult>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    internal static ProblemHttpResult Stub() => ApiProblem.NotImplemented();

    private static Ok<IReadOnlyList<CleanupRuleTemplate>> Templates(CleanupRuleService service) => TypedResults.Ok(service.Templates());

    private static async Task<IResult> CreateAsync(CleanupRuleInput input, CleanupRuleService service, CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(input, cancellationToken);
        return result.Value is { } view ? TypedResults.Created($"cleanup/rules/{view.Id}", view) : Problem(result);
    }

    private static async Task<IResult> UpdateAsync(Guid id, CleanupRuleInput input, CleanupRuleService service, CancellationToken cancellationToken) =>
        Respond(await service.UpdateAsync(id, input, cancellationToken));

    private static async Task<IResult> DeleteAsync(Guid id, CleanupRuleService service, CancellationToken cancellationToken)
    {
        var result = await service.DeleteAsync(id, cancellationToken);
        return result.IsOk ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<IResult> PreviewAsync(Guid id, CleanupRuleInput? draft, CleanupRuleService service, CancellationToken cancellationToken) =>
        Respond(await service.PreviewAsync(id, draft, cancellationToken));

    private static async Task<IResult> ArmAsync(Guid id, CleanupRuleService service, CancellationToken cancellationToken) =>
        Respond(await service.ArmAsync(id, cancellationToken));

    private static async Task<IResult> DisarmAsync(Guid id, CleanupRuleService service, CancellationToken cancellationToken) =>
        Respond(await service.DisarmAsync(id, cancellationToken));

    private static async Task<IResult> RunAsync(Guid id, CleanupRuleService service, CancellationToken cancellationToken)
    {
        var result = await service.RunAsync(id, cancellationToken);
        return result.Value is { } job ? TypedResults.Accepted($"jobs/{job.JobId}", job) : Problem(result);
    }

    private static IResult Respond<T>(CleanupRuleResult<T> result) => result.IsOk && result.Value is { } value ? TypedResults.Ok(value) : Problem(result);

    /// <summary>
    /// Fehler des Dienstes: ohne Code bei 409 der Versionskonflikt (<c>item.conflict</c>, Review M-7), bei 400 <c>request.invalid</c>.
    /// <see cref="CleanupRuleResult{T}.Detail"/> goes into the extensions, <see cref="CleanupRuleResult{T}.Text"/> is the localized <c>detail</c>.
    /// </summary>
    private static ProblemHttpResult Problem<T>(CleanupRuleResult<T> result)
    {
        var code = result.Code ?? (result.Status == StatusCodes.Status409Conflict ? ItemService.ConflictCode : ProblemCodes.BadRequest);
        var title = result.Message ?? "The request failed.";
        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (result.Detail is { } detail && System.Text.Json.Nodes.JsonNode.Parse(detail) is System.Text.Json.Nodes.JsonObject extra)
        {
            foreach (var (key, value) in extra)
                extensions[key] = value?.DeepClone();
        }
        if (result.Text is { } text)
            return ApiProblem.Create(result.Status, code, title, text: text, fields: result.Fields, extensions: extensions);
        var problem = ApiProblem.Create(result.Status, code, title);
        foreach (var (key, value) in extensions)
            problem.ProblemDetails.Extensions[key] = value;
        return problem;
    }

    private static async Task<Ok<IReadOnlyList<CleanupRuleView>>> ListAsync(CleanupQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ListRulesAsync(cancellationToken));

    private static async Task<Results<Ok<CleanupRuleView>, ProblemHttpResult>> GetAsync(Guid id, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.GetRuleAsync(id, cancellationToken) is { } rule
            ? TypedResults.Ok(rule)
            : ApiProblem.Create(StatusCodes.Status404NotFound, CleanupErrors.RuleNotFound, "The rule does not exist.");
}
