using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Jobs;

namespace Snugshelf.Server.Api;

public sealed record JobStartRequest(string? Kind);

public sealed record JobAccepted(Guid JobId);

/// <summary><c>/jobs</c> (ARCHITECTURE §7 „Admin“, D54): Liste, einzelner Job, <c>POST /jobs</c> für die erlaubten Arten. Nur Admins.</summary>
public static class JobEndpoints
{
    public const string NotFoundCode = "jobs.not_found";
    public const string KindNotAllowedCode = "jobs.kind_not_allowed";
    public const string KindUnavailableCode = "jobs.kind_unavailable";
    public const int MaxLimit = 500;

    public static RouteGroupBuilder MapJobEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var jobs = api.MapGroup("/jobs").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        jobs.MapGet("/", ListAsync)
            .WithName("listJobs")
            .WithSummary("Jobs, newest first. Optional filter by state and kind, limit 1 to 500 (default 100). Changes arrive as SSE event job.");
        jobs.MapGet("/{id:guid}", GetAsync)
            .WithName("getJob")
            .ProducesProblem(StatusCodes.Status404NotFound);
        jobs.MapPost("/", StartAsync)
            .WithName("startJob")
            .WithSummary("Start a job by hand: rebuild-playcounts, cleanup-import-orphans, backup or db-maintenance.")
            .WithDescription("400 jobs.kind_not_allowed, 409 jobs.kind_unavailable (this server version cannot run the kind yet).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<JobView>>> ListAsync(
        IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken, JobState? state = null, string? kind = null, int limit = 100)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var query = db.Jobs.AsNoTracking();
        if (state is { } s)
            query = query.Where(j => j.State == s);
        if (!string.IsNullOrEmpty(kind))
            query = query.Where(j => j.Kind == kind);
        var rows = await query.OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id)
            .Take(Math.Clamp(limit, 1, MaxLimit)).ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<JobView>>([.. rows.Select(JobView.From)]);
    }

    private static async Task<Results<Ok<JobView>, ProblemHttpResult>> GetAsync(
        Guid id, IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken) is { } job
            ? TypedResults.Ok(JobView.From(job))
            : ApiProblem.Create(StatusCodes.Status404NotFound, NotFoundCode, "Job not found.");
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> StartAsync(
        JobStartRequest request, JobScheduler scheduler, CancellationToken cancellationToken)
    {
        var kind = request.Kind?.Trim() ?? string.Empty;
        if (!JobKinds.StartableByAdmin.Contains(kind))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, KindNotAllowedCode, $"Jobs of kind '{kind}' cannot be started by hand.");
        if (!scheduler.CanRun(kind))
            return ApiProblem.Create(StatusCodes.Status409Conflict, KindUnavailableCode, $"This server cannot run jobs of kind '{kind}' yet.");
        var result = await scheduler.EnqueueAsync(new JobRequest(kind), cancellationToken);
        return TypedResults.Accepted($"jobs/{result.JobId}", new JobAccepted(result.JobId));
    }
}
