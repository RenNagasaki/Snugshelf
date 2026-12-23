using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Scanning;

namespace Snugshelf.Server.Api;

public sealed record JobStartRequest(string? Kind, Guid? LibraryId = null);

/// <summary>Antwort von <c>POST /jobs</c>: <see cref="JobId"/> ist der erste Job, <see cref="JobIds"/> alle (je Bibliothek einer bei <c>scan</c>/<c>metadata-refresh</c> ohne <c>libraryId</c>).</summary>
public sealed record JobsAccepted(Guid JobId, IReadOnlyList<Guid> JobIds);

public sealed record JobAccepted(Guid JobId);

/// <summary><c>/jobs</c> (ARCHITECTURE §7 „Admin“, D54): Liste, einzelner Job, <c>POST /jobs</c> für die erlaubten Arten. Nur Admins.</summary>
public static class JobEndpoints
{
    public const string NotFoundCode = "jobs.not_found";
    public const string KindNotAllowedCode = "jobs.kind_not_allowed";
    public const string KindUnavailableCode = "jobs.kind_unavailable";
    public const string NoLibrariesCode = "jobs.no_libraries";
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
            .WithSummary("Start a job by hand: rebuild-playcounts, cleanup-import-orphans, backup, db-maintenance, housekeeping, trash-purge, stream-details, scan, metadata-refresh or trickplay.")
            .WithDescription("scan, metadata-refresh and trickplay take an optional libraryId (like POST /libraries/{id}/scan, /refresh, /trickplay). Without it scan and metadata-refresh start one job per library (jobIds), trickplay one job over all libraries that only fills missing previews. libraryId on another kind → 400 request.invalid. 400 jobs.kind_not_allowed, 404 library.not_found, 409 library.deleting, 409 library.type_unavailable, 409 jobs.no_libraries, 409 jobs.kind_unavailable (this server version cannot run the kind yet).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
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

    private static async Task<Results<Accepted<JobsAccepted>, ProblemHttpResult>> StartAsync(
        JobStartRequest request, JobScheduler scheduler, IDbContextFactory<SnugshelfDbContext> contexts, ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken)
    {
        var kind = request.Kind?.Trim() ?? string.Empty;
        if (!JobKinds.StartableByAdmin.Contains(kind))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, KindNotAllowedCode, $"Jobs of kind '{kind}' cannot be started by hand.",
                text: ProblemText.Of("problems.jobs.kind_not_allowed.named", ("kind", kind)));
        var perLibrary = JobKinds.PerLibrary.Contains(kind);
        if (request.LibraryId is not null && !perLibrary)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, $"Jobs of kind '{kind}' have no library.",
                text: ProblemText.Of("problems.request.invalid.jobs_no_library", ("kind", kind)));
        if (!scheduler.CanRun(kind))
            return ApiProblem.Create(StatusCodes.Status409Conflict, KindUnavailableCode, $"This server cannot run jobs of kind '{kind}' yet.",
                text: ProblemText.Of("problems.jobs.kind_unavailable.named", ("kind", kind)));

        if (request.LibraryId is { } libraryId)
        {
            var single = kind switch
            {
                JobKinds.Scan => await ScanRequests.StartAsync(libraryId, null, contexts, scheduler, libraryTypes, cancellationToken),
                JobKinds.MetadataRefresh => await ScanRequests.RefreshAsync(libraryId, contexts, scheduler, libraryTypes, cancellationToken),
                _ => await ScanRequests.TrickplayAsync(libraryId, contexts, scheduler, libraryTypes, cancellationToken),
            };
            return single.JobId is { } id ? Accepted([id]) : ApiProblem.From(single);
        }

        if (kind is JobKinds.Scan or JobKinds.MetadataRefresh)
        {
            List<Guid> libraries;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
            {
                libraries = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).OrderBy(l => l.Name).ThenBy(l => l.Id)
                    .Select(l => l.Id).ToListAsync(cancellationToken);
            }
            var ids = new List<Guid>();
            foreach (var id in libraries)
            {
                var started = kind == JobKinds.Scan
                    ? await ScanRequests.StartAsync(id, null, contexts, scheduler, libraryTypes, cancellationToken)
                    : await ScanRequests.RefreshAsync(id, contexts, scheduler, libraryTypes, cancellationToken);
                if (started.JobId is { } jobId)
                    ids.Add(jobId);
            }
            return ids.Count == 0
                ? ApiProblem.Create(StatusCodes.Status409Conflict, NoLibrariesCode, "There is no library to run this job for.")
                : Accepted(ids);
        }

        var result = await scheduler.EnqueueAsync(new JobRequest(kind), cancellationToken);
        return Accepted([result.JobId]);

        static Accepted<JobsAccepted> Accepted(IReadOnlyList<Guid> ids) => TypedResults.Accepted($"jobs/{ids[0]}", new JobsAccepted(ids[0], ids));
    }
}
