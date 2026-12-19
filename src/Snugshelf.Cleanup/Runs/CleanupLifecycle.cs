using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notices;

namespace Snugshelf.Cleanup.Runs;

/// <summary>Gemeinsame Abfragen der Lebenszyklus-Schritte der Läufe (M4 Welle 0c).</summary>
internal static class CleanupRunStates
{
    /// <summary>Läufe in <c>Running</c> ohne laufenden Job (Absturz, Restore) → <c>Interrupted</c>. Gibt die Zahl zurück.</summary>
    public static Task<int> InterruptOrphanedAsync(SnugshelfDbContext db, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.CleanupRuns
            .Where(r => r.State == CleanupRunState.Running
                && (r.JobId == null || !db.Jobs.Any(j => j.Id == r.JobId && (j.State == JobState.Queued || j.State == JobState.Running))))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, CleanupRunState.Interrupted).SetProperty(r => r.FinishedAt, now), cancellationToken);
}

/// <summary>
/// Läufe nach Absturz (Review R-M1, Startschritt 15 vor dem Einlesen der <c>Queued</c>-Jobs): <c>CleanupRun</c> in
/// <c>Running</c>, deren Job inzwischen <c>Interrupted</c> ist (Schritt 10) oder fehlt, gehen ebenfalls auf <c>Interrupted</c>.
/// Die Kandidaten setzt Startschritt 12 fort (<see cref="CleanupStartupStep"/>).
/// </summary>
public sealed class CleanupRunRecovery(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IModuleJobRecovery
{
    public async Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await CleanupRunStates.InterruptOrphanedAsync(db, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Startschritt 12 (<see cref="StartupSlots.CleanupRuns"/>, GAP-6): Kandidaten in <c>Executing</c> ohne aktiven
/// <c>cleanup-run</c> → ein <c>cleanup-run</c> mit Trigger <c>Resume</c> (er nimmt alle <c>Executing</c>-Kandidaten, prüft
/// Regel und Ausnahmen vor dem nächsten Löschschritt erneut, Review M-2). Offene <c>ExternalPendingAction</c> → zusätzlich
/// einer mit <c>UnmonitorOnly</c>. Persistiert über <see cref="IJobScheduler.EnqueueAsync"/>, ausgeführt ab Schritt 15.
/// </summary>
public sealed class CleanupStartupStep(IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler) : IStartupStep
{
    public int Slot => StartupSlots.CleanupRuns;

    public string Name => "cleanup-runs";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        bool executing, unmonitor;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var active = await db.Jobs.AnyAsync(j => j.Kind == JobKinds.CleanupRun && (j.State == JobState.Queued || j.State == JobState.Running),
                cancellationToken).ConfigureAwait(false);
            executing = !active && await db.CleanupCandidates.AnyAsync(c => c.State == CleanupCandidateState.Executing, cancellationToken).ConfigureAwait(false);
            unmonitor = await db.ExternalPendingActions.AnyAsync(cancellationToken).ConfigureAwait(false);
        }
        if (executing)
            await scheduler.EnqueueAsync(CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.Resume), cancellationToken).ConfigureAwait(false);
        if (unmonitor)
            await scheduler.EnqueueAsync(CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.UnmonitorOnly), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Nachlauf eines Restores (<c>IRestoreFollowUpStep</c> <c>cleanup</c>, D52, D105): unterbrochene Läufe → <c>Interrupted</c>,
/// <c>Executing</c> → <c>Pending</c> (<see cref="ICleanupCandidates.ResetExecutingAsync"/>), je Regel mit scharfen Kandidaten
/// ein angehaltener Lauf mit <c>PausedReason=Restore</c> (ein vorhandener <c>Paused</c> der Regel wird umgewidmet, D105 (1)),
/// dazu ein <c>UnmonitorOnly</c> für offene <c>ExternalPendingAction</c> (D105 (2)) und der Hinweis <c>cleanup.restore_paused</c>
/// mit dem Archiv-Zeitpunkt. Zähler = angehaltene Läufe. Nach dem Host-Teil, der alle <c>Queued</c>/<c>Running</c>-Jobs
/// unterbrochen hat, deshalb sind die Ziele der neuen Jobs frei.
/// </summary>
public sealed class CleanupRestoreFollowUpStep(ICleanupCandidates candidates) : IRestoreFollowUpStep
{
    public string Name => "cleanup";

    public int Order => 30;

    public async Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var now = context.Now;
        await CleanupRunStates.InterruptOrphanedAsync(db, now, cancellationToken).ConfigureAwait(false);
        // Gespeichert wird erst vom Host; in der DB stehen die zurückgesetzten Kandidaten deshalb noch als Executing.
        var change = await candidates.ResetExecutingAsync(db, now, cancellationToken).ConfigureAwait(false);

        var ruleIds = await (from link in db.CleanupCandidateRules
                             join candidate in db.CleanupCandidates on link.CandidateId equals candidate.Id
                             join rule in db.CleanupRules on link.RuleId equals rule.Id
                             where (candidate.State == CleanupCandidateState.Pending || candidate.State == CleanupCandidateState.Executing) && !rule.DryRun && rule.Enabled
                             select rule.Id).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var paused = await db.CleanupRuns.Where(r => r.State == CleanupRunState.Paused && r.RuleId != null)
            .ToDictionaryAsync(r => r.RuleId!.Value, cancellationToken).ConfigureAwait(false);
        foreach (var ruleId in ruleIds)
        {
            if (paused.TryGetValue(ruleId, out var existing))
            {
                existing.PausedReason = CleanupPausedReason.Restore;
                continue;
            }
            var run = new CleanupRun
            {
                RuleId = ruleId, Trigger = CleanupRunTrigger.Resume, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Restore,
                StartedAt = now,
            };
            db.CleanupRuns.Add(run);
            db.Jobs.Add(NewJob(CleanupRunJobParameters.ForRule(ruleId, CleanupRunTrigger.Resume, run.Id), JobState.WaitingForApproval, now, run));
        }
        foreach (var existing in paused.Values.Where(r => !ruleIds.Contains(r.RuleId!.Value)))
            existing.PausedReason = CleanupPausedReason.Restore;

        if (await db.ExternalPendingActions.AnyAsync(cancellationToken).ConfigureAwait(false))
            db.Jobs.Add(NewJob(CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.UnmonitorOnly), JobState.Queued, now, null));

        var count = ruleIds.Count + paused.Keys.Count(k => !ruleIds.Contains(k));
        if (count > 0)
        {
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, CleanupErrors.RestorePaused, "cleanup:restore",
                string.Create(CultureInfo.InvariantCulture,
                    $"The database was restored from an archive as of {context.ArchivedAt:u}. {count} cleanup run(s) are paused and wait for approval."),
                now, cancellationToken).ConfigureAwait(false);
        }
        return new RestoreFollowUpStepResult(count, change);
    }

    private static Job NewJob(JobRequest request, JobState state, DateTimeOffset now, CleanupRun? run)
    {
        var job = new Job { Kind = request.Kind, TargetType = request.TargetType, TargetId = request.TargetId, Parameters = request.Parameters, State = state, CreatedAt = now };
        if (run is not null)
            run.JobId = job.Id;
        return job;
    }
}
