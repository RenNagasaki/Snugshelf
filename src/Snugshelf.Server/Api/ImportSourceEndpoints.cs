using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Import;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Import-Quellen unter <c>/import/sources</c> (ARCHITECTURE §7 „Import“, IMPORT „Quelle entfernen“, D44, D46). Nur
/// Admins. Andockstelle M3.5 Welle 0, Umsetzung Plan <c>m35-sources</c>, bis dahin 501.
/// </summary>
public static class ImportSourceEndpoints
{
    public static RouteGroupBuilder MapImportSourceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var sources = api.MapGroup("/import/sources").WithTags("Import")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        sources.MapGet("/", NotYet)
            .WithName("listImportSources")
            .WithSummary("Import sources, archived ones included (archivedAt). Tokens never leave the server.")
            .Produces<IReadOnlyList<ImportSourceView>>();
        sources.MapGet("/{id:guid}", NotYetFor)
            .WithName("getImportSource")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        sources.MapPost("/", NotYetWith<ImportSourceCreate>)
            .WithName("createImportSource")
            .WithSummary("Add a source after a successful test. 400 import.source_unreachable, 400 import.source_type_unknown, 409 import.source_exists, 409 import.source_archived (reactivate instead), 409 import.source_library_mapped.")
            .Produces<ImportSourceView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPut("/{id:guid}", NotYetForWith<ImportSourceUpdate>)
            .WithName("updateImportSource")
            .WithSummary("Change a source. Archived sources only take pathMappings and libraries (400 import.source_archived_readonly). A new URL checks the instance key: 409 import.source_instance_mismatch, with acceptNewInstance 409 import.source_exists.")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapDelete("/{id:guid}", NotYetForPurge)
            .WithName("deleteImportSource")
            .WithSummary("Archive the source (connection and schedule removed, history stays, D44). With purge=true remove source items, records, parked events and offsets as job import-purge, 202 { jobId }.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound);
        sources.MapPost("/{id:guid}/reactivate", NotYetForWith<ImportSourceReactivate>)
            .WithName("reactivateImportSource")
            .WithSummary("Reactivate an archived source with a new connection, same id (D46). 409 import.source_not_archived, 409 import.source_instance_mismatch, with acceptNewInstance 409 import.source_exists.")
            .Produces<ImportSourceView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPost("/{id:guid}/test", NotYetFor)
            .WithName("testImportSource")
            .WithSummary("Reach the source, compare its instance key and list its libraries. 400 import.source_unreachable, 409 import.source_archived.")
            .Produces<ImportSourceTestView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapGet("/{id:guid}/accounts", NotYetFor)
            .WithName("listImportAccounts")
            .WithSummary("Accounts of the source with the stored mapping and a suggestion (same name or mail). 409 import.source_archived.")
            .Produces<IReadOnlyList<ImportAccountView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        sources.MapPut("/{id:guid}/accounts", NotYetForWith<ImportAccountMapUpdate>)
            .WithName("updateImportAccounts")
            .WithSummary("Store the account mapping (userId null = skip). Every run reads it. 409 import.source_archived.")
            .Produces<IReadOnlyList<ImportAccountView>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static ProblemHttpResult NotYet() => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetFor(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetForPurge(Guid id, bool? purge) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetWith<T>(T body) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetForWith<T>(Guid id, T body) => ApiProblem.NotImplemented();
}
