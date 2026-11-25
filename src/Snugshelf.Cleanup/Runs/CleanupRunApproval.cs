using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Cleanup.Runs;

/// <summary>Ausgang von <see cref="CleanupRunApproval.ApproveAsync"/>.</summary>
public enum CleanupApproveOutcome
{
    Approved,
    NotFound,
    NotPaused,
    Busy,
}

public sealed record CleanupApproveResult(CleanupApproveOutcome Outcome, CleanupRunView? Run = null);

/// <summary>
/// <c>POST /cleanup/runs/{id}/approve</c> (D105, Review H-5, Re-Review R-H1): nur ein angehaltener Lauf, unter dem Lauf-Lock per
/// <c>TryAcquire</c> (belegt → <c>Busy</c>, D62). Der wartende Job geht über <see cref="IJobScheduler.ReleaseWaitingAsync"/> mit
/// <c>RunId</c> zurück in die Warteschlange, nie über die Zeile selbst und nie über <c>EnqueueAsync</c> (das lieferte nur
/// den wartenden Job). Den Lauf setzt der Job auf <c>Running</c>: <c>Limits</c> führt die bei <c>StartedAt</c> fälligen
/// ohne Limits aus, <c>Restore</c> wertet neu aus. Gilt auch für die Läufe aus <c>CleanupRestoreFollowUpStep</c>.
/// </summary>
public sealed class CleanupRunApproval(IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks, IJobScheduler scheduler, CleanupQueries queries)
{
    public async Task<CleanupApproveResult> ApproveAsync(Guid runId, CancellationToken cancellationToken)
    {
        var held = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return new CleanupApproveResult(CleanupApproveOutcome.Busy);
        await using (held.ConfigureAwait(false))
        {
            CleanupRun? run;
            string? stored;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                run = await db.CleanupRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
                if (run is null)
                    return new CleanupApproveResult(CleanupApproveOutcome.NotFound);
                if (run.State != CleanupRunState.Paused || run.JobId is null || run.RuleId is null)
                    return new CleanupApproveResult(CleanupApproveOutcome.NotPaused);
                var jobId = run.JobId.Value;
                stored = await db.Jobs.AsNoTracking().Where(j => j.Id == jobId).Select(j => j.Parameters).SingleOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            var trigger = stored is null ? run.Trigger : JobRead(stored)?.Trigger ?? run.Trigger;
            var parameters = CleanupRunJobParameters.ForRule(run.RuleId.Value, trigger, run.Id).Parameters;
            if (!await scheduler.ReleaseWaitingAsync(run.JobId.Value, parameters, cancellationToken).ConfigureAwait(false))
                return new CleanupApproveResult(CleanupApproveOutcome.NotPaused);
            return new CleanupApproveResult(CleanupApproveOutcome.Approved, await queries.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
        }
    }

    private static CleanupRunJobParameters? JobRead(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<CleanupRunJobParameters>(json, JobJson.Options);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
