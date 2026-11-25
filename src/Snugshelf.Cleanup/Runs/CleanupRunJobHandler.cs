using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// Gerüst des Jobs <c>cleanup-run</c> (Welle 0, D106 (1)): hält den Lauf-Lock, legt einen <c>CleanupRun</c> an und
/// beendet ihn ohne Auswertung mit <c>Succeeded</c>. Lauf, Limits, <c>approve</c>, Unmonitor-Pflichten und die erneute
/// Prüfung vor dem Löschen bringt <c>m4-candidates</c> mit einem eigenen Handler (der zuletzt registrierte gewinnt).
/// </summary>
public sealed class CleanupRunJobHandler(IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks, IEventBus events, TimeProvider time) : IJobHandler
{
    public string Kind => JobKinds.CleanupRun;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<CleanupRunJobParameters>();
        Guid? ruleId = context.TargetType == JobTargetTypes.CleanupRule ? context.TargetId : null;
        await using var held = await locks.AcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rule = ruleId is { } id ? await db.CleanupRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false) : null;
        if (ruleId is not null && rule is null)
            throw new JobFailedException(CleanupErrors.RuleNotFound, $"Cleanup rule {ruleId} does not exist.");
        var now = time.GetUtcNow();
        var run = new CleanupRun
        {
            RuleId = ruleId, JobId = context.JobId, Trigger = parameters.Trigger, DryRun = rule?.DryRun ?? false,
            State = CleanupRunState.Succeeded, StartedAt = now, FinishedAt = now,
        };
        db.CleanupRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Publish(new CleanupRunChanged(run.Id, run.RuleId, run.State, run.PausedReason, run.Items, run.Bytes));
        context.SetResult(new Dictionary<string, long> { ["cleanup.matched"] = 0 });
    }
}
