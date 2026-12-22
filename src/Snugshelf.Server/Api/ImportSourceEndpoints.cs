using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Import;
using Snugshelf.Import.Sources;
using Snugshelf.Core.Entities;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Users;

namespace Snugshelf.Server.Api;

/// <summary>
/// Import-Quellen unter <c>/import/sources</c> (ARCHITECTURE §7 „Import“, IMPORT „Quelle entfernen“, D44, D46). Nur
/// Admins. Logik in <see cref="ImportSourceService"/> (Plan <c>m35-sources</c>).
/// </summary>
public static class ImportSourceEndpoints
{
    public static RouteGroupBuilder MapImportSourceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/import/source-types", ListTypesAsync).WithTags("Import")
            .WithName("listImportSourceTypes")
            .WithSummary("The import source types available now, built-ins first, then addon types (<addonId>:<name>) by addon id, with the addon id, the WebUI label key (types.<type> for a built-in, the addon's importSources.<name>) and the capabilities (watchlists, accountProfiles, selfImport).")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<IReadOnlyList<ImportSourceTypeView>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        var sources = api.MapGroup("/import/sources").WithTags("Import")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        sources.MapGet("/", ListAsync)
            .WithName("listImportSources")
            .WithSummary("Import sources, archived ones included (archivedAt). Tokens never leave the server. typeAvailable false: the source's type is not available now (its addon is disabled or missing).")
            .Produces<IReadOnlyList<ImportSourceView>>();
        sources.MapGet("/{id:guid}", GetAsync)
            .WithName("getImportSource")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        sources.MapPost("/", CreateAsync)
            .WithName("createImportSource")
            .WithSummary("Add a source after a successful test. Libraries can follow with PUT after a test. 400 import.source_unreachable, import.source_bad_response, 400 import.source_unauthorized, 400 import.source_type_unknown, 409 import.source_type_unavailable, 400 import.schedule_invalid, 409 import.source_exists, 409 import.source_archived (reactivate instead), 409 import.source_library_mapped.")
            .Produces<ImportSourceView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updateImportSource")
            .WithSummary("Change a source. Archived sources only take pathMappings and libraries (400 import.source_archived_readonly). A new URL or token tests the source and checks the instance key: 409 import.source_instance_mismatch, with acceptNewInstance 409 import.source_exists. 409 import.source_type_unavailable (its addon is disabled or missing).")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteImportSource")
            .WithSummary("Archive the source (connection and schedule removed, history stays, D44). With purge=true remove source items, records, parked events and offsets as job import-purge, 202 { jobId }. Also allowed while the source's type is not available.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound);
        sources.MapPost("/{id:guid}/reactivate", ReactivateAsync)
            .WithName("reactivateImportSource")
            .WithSummary("Reactivate an archived source with a new connection, same id (D46). 400 import.token_required, 409 import.source_not_archived, 409 import.source_instance_mismatch, with acceptNewInstance 409 import.source_exists, 409 import.source_type_unavailable (its addon is disabled or missing).")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPost("/{id:guid}/test", TestAsync)
            .WithName("testImportSource")
            .WithSummary("Reach the source, compare its instance key and list its libraries. 400 import.source_unreachable, import.source_bad_response, 400 import.source_unauthorized, 409 import.source_archived, 409 import.source_type_unavailable (its addon is disabled or missing).")
            .Produces<ImportSourceTestView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapGet("/{id:guid}/accounts", AccountsAsync)
            .WithName("listImportAccounts")
            .WithSummary("Accounts of the source with the stored mapping and a suggestion (same name or mail). 409 import.source_archived, 409 import.source_type_unavailable (its addon is disabled or missing).")
            .Produces<IReadOnlyList<ImportAccountView>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPost("/{id:guid}/accounts/{accountKey}/invite", InviteAccountAsync)
            .WithName("inviteImportAccount")
            .WithSummary("Invite a new user for an unmapped account (D155 (o)): an invitation with role user, the account's name and picture as preset and the account, which the redemption maps to the new user. The import never creates users itself. 404 import.account_not_found, 409 import.account_mapped, 409 import.source_archived, 409 import.source_type_unavailable (its addon is disabled or missing).")
            .Produces<InvitationCreated>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPut("/{id:guid}/accounts", UpdateAccountsAsync)
            .WithName("updateImportAccounts")
            .WithSummary("Store the account mapping (userId null = skip). Every run reads it. 409 import.source_archived. While the source's type is not available there is no source call: only accounts with a stored mapping, answered with the key as name and access unavailable.")
            .Produces<IReadOnlyList<ImportAccountView>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<IResult> ListTypesAsync(ImportSourceService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ListTypesAsync(cancellationToken));

    private static async Task<IResult> ListAsync(ImportSourceService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ListAsync(cancellationToken));

    private static async Task<IResult> GetAsync(Guid id, ImportSourceService service, CancellationToken cancellationToken) =>
        await service.GetAsync(id, cancellationToken) is { } view
            ? TypedResults.Ok(view)
            : ApiProblem.Create(StatusCodes.Status404NotFound, ImportErrors.SourceNotFound, "Import source not found.");

    private static async Task<IResult> CreateAsync(ImportSourceCreate input, ImportSourceService service, CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(input, cancellationToken);
        return result.Value is { } view ? TypedResults.Created($"import/sources/{view.Id}", view) : Problem(result);
    }

    private static async Task<IResult> UpdateAsync(Guid id, ImportSourceUpdate input, ImportSourceService service, CancellationToken cancellationToken) =>
        Respond(await service.UpdateAsync(id, input, cancellationToken));

    private static async Task<IResult> DeleteAsync(
        Guid id, bool? purge, ClaimsPrincipal user, HttpContext context, ImportSourceService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await service.ArchiveAsync(id, purge == true, actorId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        if (result.Value is not { } removal)
            return Problem(result);
        return removal.JobId is { } jobId ? TypedResults.Accepted($"jobs/{jobId}", new JobAccepted(jobId)) : TypedResults.NoContent();
    }

    private static async Task<IResult> ReactivateAsync(
        Guid id, ImportSourceReactivate input, ClaimsPrincipal user, HttpContext context, ImportSourceService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        return Respond(await service.ReactivateAsync(id, input, actorId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken));
    }

    private static async Task<IResult> TestAsync(Guid id, ImportSourceService service, CancellationToken cancellationToken) =>
        Respond(await service.TestAsync(id, cancellationToken));

    private static async Task<IResult> AccountsAsync(Guid id, ImportSourceService service, CancellationToken cancellationToken) =>
        Respond(await service.GetAccountsAsync(id, cancellationToken));

    private static async Task<IResult> UpdateAccountsAsync(Guid id, ImportAccountMapUpdate input, ImportSourceService service, CancellationToken cancellationToken) =>
        Respond(await service.UpdateAccountsAsync(id, input, cancellationToken));

    private static async Task<IResult> InviteAccountAsync(
        Guid id, string accountKey, ClaimsPrincipal user, HttpContext context, ImportSourceService service, UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var draft = await service.PrepareInvitationAsync(id, accountKey, cancellationToken);
        if (draft.Value is not { } preset)
            return Problem(draft);
        var created = await users.InviteAsync(actorId, UserRole.User, false, null, null, context.Connection.RemoteIpAddress?.ToString(), cancellationToken,
            new InvitationPreset(preset.Name, preset.Picture, id, accountKey));
        if (created.Value is not { } invitation)
            return ApiProblem.Create(created.Status, created.Code!, created.Title!);
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Created((string?)null, invitation);
    }

    private static IResult Respond<T>(ImportResult<T> result)
        where T : class => result.Value is { } value ? TypedResults.Ok(value) : Problem(result);

    private static ProblemHttpResult Problem<T>(ImportResult<T> result)
        where T : class => ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
