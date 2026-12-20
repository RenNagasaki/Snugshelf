using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Scanning;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /libraries/{id}/scan</c> (Plan <c>m1-scan</c>, ARCHITECTURE §7): manueller Voll- oder Teil-Scan, und
/// <c>POST /libraries/{id}/refresh</c> (Nachzug M2, D79): Metadaten der ganzen Bibliothek, <c>POST /libraries/{id}/trickplay</c> (D126). Nur Admins.
/// </summary>
public static class LibraryScanEndpoints
{
    public static RouteGroupBuilder MapLibraryScanEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/libraries/{id:guid}/scan", StartAsync)
            .WithTags("Libraries")
            .WithName("scanLibrary")
            .WithSummary("Scan a library: without folders a full scan, otherwise a partial scan of these folders. Runs as job scan.")
            .WithDescription("A waiting scan of the same library absorbs the request (same jobId). 400 scan.folder_outside_library, 404 library.not_found, 409 library.deleting, 409 library.no_items, 409 library.type_unavailable (the type's addon is disabled or missing). Job errors: scan.mass_loss (nothing changed, see admin notices), library.deleting.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/libraries/{id:guid}/refresh", RefreshAsync)
            .WithTags("Libraries")
            .WithName("refreshLibrary")
            .WithSummary("Refresh the metadata of every top-level item of the library as job metadata-refresh, 202 { jobId }.")
            .WithDescription("Also merges duplicates with the same safe external id into one item with several versions (D75, D79). A waiting refresh of the same library absorbs the request. 404 library.not_found, 409 library.deleting, 409 library.no_items, 409 library.type_unavailable.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/libraries/{id:guid}/trickplay", TrickplayAsync)
            .WithTags("Libraries")
            .WithName("buildLibraryTrickplay")
            .WithSummary("Rebuild the preview frames (trickplay, D126) of every movie and episode of the library as job trickplay, 202 { jobId }. Also retries remembered failures.")
            .WithDescription("Job result counters trickplay.created, trickplay.failed, trickplay.skipped (no duration). Job error trickplay.ffmpeg_unavailable. 404 library.not_found, 409 library.deleting, 409 library.no_items, 409 library.type_unavailable.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> StartAsync(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ScanStartRequest? request,
        IDbContextFactory<SnugshelfDbContext> contexts,
        IJobScheduler scheduler,
        ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken) =>
        ToHttp(await ScanRequests.StartAsync(id, request, contexts, scheduler, libraryTypes, cancellationToken));

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> RefreshAsync(
        Guid id, IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler, ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken) =>
        ToHttp(await ScanRequests.RefreshAsync(id, contexts, scheduler, libraryTypes, cancellationToken));

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> TrickplayAsync(
        Guid id, IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler, ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken) =>
        ToHttp(await ScanRequests.TrickplayAsync(id, contexts, scheduler, libraryTypes, cancellationToken));

    private static Results<Accepted<JobAccepted>, ProblemHttpResult> ToHttp(ScanStartResult result) =>
        result.JobId is { } jobId
            ? TypedResults.Accepted($"jobs/{jobId}", new JobAccepted(jobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
