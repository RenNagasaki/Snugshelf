using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Scanning;

namespace Snugshelf.Server.Api;

/// <summary><c>POST /libraries/{id}/scan</c> (Plan <c>m1-scan</c>, ARCHITECTURE §7): manueller Voll- oder Teil-Scan, nur Admins.</summary>
public static class LibraryScanEndpoints
{
    public static RouteGroupBuilder MapLibraryScanEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/libraries/{id:guid}/scan", StartAsync)
            .WithTags("Libraries")
            .WithName("scanLibrary")
            .WithSummary("Scan a library: without folders a full scan, otherwise a partial scan of these folders. Runs as job scan.")
            .WithDescription("A waiting scan of the same library absorbs the request (same jobId). 400 scan.folder_outside_library, 404 library.not_found, 409 library.deleting. Job errors: scan.mass_loss (nothing changed, see admin notices), library.deleting.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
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
        CancellationToken cancellationToken)
    {
        var result = await ScanRequests.StartAsync(id, request, contexts, scheduler, cancellationToken);
        return result.JobId is { } jobId
            ? TypedResults.Accepted($"jobs/{jobId}", new JobAccepted(jobId))
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }
}
