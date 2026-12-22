using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Lebenszyklus der Läufe (M4 Welle 0c) auf beiden Providern: Läufe nach Absturz (R-M1), Startschritt 12 (Resume und
/// UnmonitorOnly), Nachlauf eines Restores (D52, D105): genau ein angehaltener Lauf je Regel mit <c>Restore</c>.
/// Die Schritte werden direkt aufgerufen, der Host-Teil davor (Jobs → <c>Interrupted</c>) ist nachgestellt.
/// </summary>
public sealed class CleanupLifecycleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record Seed(Guid LibraryId, CleanupRule Armed, CleanupRule Dry, Item Pending, Item Executing);

    private static async Task<Seed> SeedAsync(ItemHost host)
    {
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var pending = await host.AddItemAsync(library.Id, VideoKinds.Movie, "A");
        var executing = await host.AddItemAsync(library.Id, VideoKinds.Movie, "B");
        var armed = new CleanupRule { Name = "Scharf", NameKey = "scharf", DryRun = false, Action = CleanupAction.DeleteFiles, CreatedAt = T0, ChangedAt = T0 };
        var dry = new CleanupRule { Name = "Probe", NameKey = "probe", Action = CleanupAction.DeleteFiles, CreatedAt = T0, ChangedAt = T0 };
        await using var db = await host.ContextAsync();
        db.CleanupRules.AddRange(armed, dry);
        foreach (var (item, state) in new[] { (pending, CleanupCandidateState.Pending), (executing, CleanupCandidateState.Executing) })
        {
            var candidate = new CleanupCandidate
            {
                ItemId = item.Id, LibraryId = library.Id, State = state, DeleteAt = T0, Action = CleanupAction.DeleteFiles,
                Step = state == CleanupCandidateState.Executing ? CleanupStep.Verified : CleanupStep.None, CreatedAt = T0, ChangedAt = T0,
            };
            db.CleanupCandidates.Add(candidate);
            db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = armed.Id });
        }
        await db.SaveChangesAsync(Ct);
        return new Seed(library.Id, armed, dry, pending, executing);
    }

    /// <summary>Läuft, bis der Host endet.</summary>
    private sealed class HeldJob(string kind) : IJobHandler
    {
        public string Kind => kind;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private static async Task AddUnmonitorAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var instance = new ExternalService
        {
            AddonId = ArrAddon.AddonId, Kind = ArrAddon.Radarr, Name = "r", BaseUrl = "http://radarr.test/", SecretEncrypted = "x",
            WebhookSecretHash = "x", CreatedAt = T0, Points = "request-backend,media-manager",
        };
        db.ExternalServices.Add(instance);
        db.ExternalPendingActions.Add(new ExternalPendingAction { ServiceId = instance.Id, ActionKind = ArrActionKinds.UnmonitorMovie, CreatedAt = T0 });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Interrupted_runs_and_executing_candidates_resume_after_a_crash(DatabaseKind kind)
    {
        // Eingestellte Läufe bleiben aktiv: Sonst arbeitet der Scheduler UnmonitorOnly ab, bevor der zweite Aufruf unten prüft,
        // und stellt bei weiter offener Pflicht zu Recht einen neuen ein (wackliger Test, Postgres, m4-rules-Bericht).
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IJobHandler>(new HeldJob(JobKinds.CleanupRun)));
        var seed = await SeedAsync(host);
        await AddUnmonitorAsync(host);
        var crashed = new Job { Kind = JobKinds.CleanupRun, State = JobState.Interrupted, CreatedAt = T0, TargetType = JobTargetTypes.CleanupRule, TargetId = seed.Armed.Id };
        var running = new CleanupRun { RuleId = seed.Armed.Id, JobId = crashed.Id, State = CleanupRunState.Running, StartedAt = T0 };
        var finished = new CleanupRun { RuleId = seed.Armed.Id, State = CleanupRunState.Succeeded, StartedAt = T0, FinishedAt = T0 };
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.Add(crashed);
            db.CleanupRuns.AddRange(running, finished);
            await db.SaveChangesAsync(Ct);
        }

        var recovery = host.Host.Services.GetServices<IModuleJobRecovery>().OfType<CleanupRunRecovery>().Single();
        await recovery.RecoverAsync(host.Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        var step = host.Host.Services.GetServices<IStartupStep>().OfType<CleanupStartupStep>().Single();
        Assert.Equal(StartupSlots.CleanupRuns, step.Slot);
        await step.RunAsync(Ct);
        // Ein zweiter Aufruf stellt nichts doppelt ein (OnePerTarget, aktiver Resume).
        await step.RunAsync(Ct);

        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(CleanupRunState.Interrupted, (await db.CleanupRuns.SingleAsync(r => r.Id == running.Id, Ct)).State);
            Assert.Equal(CleanupRunState.Succeeded, (await db.CleanupRuns.SingleAsync(r => r.Id == finished.Id, Ct)).State);
            var jobs = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.CleanupRun && j.TargetType == JobTargetTypes.CleanupTrigger).ToListAsync(Ct);
            Assert.Equal([CleanupTriggerTargets.Resume, CleanupTriggerTargets.UnmonitorOnly], jobs.Select(j => j.TargetId!.Value).Order());
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Startup_step_enqueues_nothing_without_executing_candidates_or_unmonitor(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await host.Host.Services.GetServices<IStartupStep>().OfType<CleanupStartupStep>().Single().RunAsync(Ct);
        await using var db = await host.ContextAsync();
        Assert.False(await db.Jobs.AnyAsync(j => j.Kind == JobKinds.CleanupRun, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_pauses_exactly_one_run_per_armed_rule(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = await SeedAsync(host);
        await AddUnmonitorAsync(host);
        // Im Archiv: ein angehaltener Lauf (Limits) der scharfen Regel und ein laufender, den der Host schon unterbrochen hat.
        var waiting = new Job { Kind = JobKinds.CleanupRun, State = JobState.WaitingForApproval, CreatedAt = T0, TargetType = JobTargetTypes.CleanupRule, TargetId = seed.Armed.Id };
        var limits = new CleanupRun { RuleId = seed.Armed.Id, JobId = waiting.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = T0 };
        var interrupted = new Job { Kind = JobKinds.CleanupRun, State = JobState.Interrupted, CreatedAt = T0, TargetType = JobTargetTypes.CleanupTrigger, TargetId = CleanupTriggerTargets.Resume };
        var running = new CleanupRun { JobId = interrupted.Id, Trigger = CleanupRunTrigger.Resume, State = CleanupRunState.Running, StartedAt = T0 };
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.AddRange(waiting, interrupted);
            db.CleanupRuns.AddRange(limits, running);
            await db.SaveChangesAsync(Ct);
        }

        var step = host.Host.Services.GetServices<IRestoreFollowUpStep>().OfType<CleanupRestoreFollowUpStep>().Single();
        RestoreFollowUpStepResult result;
        await using (var db = await host.ContextAsync())
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            result = await step.RunAsync(db, new RestoreFollowUpContext(T0, KeepLogins: false, T0.AddDays(1)), Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }
        result.AfterCommit?.Committed();

        Assert.Equal(1, result.Affected);
        await using (var db = await host.ContextAsync())
        {
            var paused = Assert.Single(await db.CleanupRuns.Where(r => r.State == CleanupRunState.Paused).ToListAsync(Ct));
            Assert.Equal((limits.Id, CleanupPausedReason.Restore), (paused.Id, paused.PausedReason));
            Assert.Equal(CleanupRunState.Interrupted, (await db.CleanupRuns.SingleAsync(r => r.Id == running.Id, Ct)).State);
            Assert.All(await db.CleanupCandidates.ToListAsync(Ct), c => Assert.Equal((CleanupCandidateState.Pending, CleanupStep.None), (c.State, c.Step)));
            Assert.Single(await db.Jobs.Where(j => j.TargetId == CleanupTriggerTargets.UnmonitorOnly && j.State == JobState.Queued).ToListAsync(Ct));
            Assert.Single(await db.AdminNotices.Where(n => n.Code == CleanupErrors.RestorePaused).ToListAsync(Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_without_paused_run_creates_one_waiting_for_approval(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = await SeedAsync(host);

        var step = host.Host.Services.GetServices<IRestoreFollowUpStep>().OfType<CleanupRestoreFollowUpStep>().Single();
        await using (var db = await host.ContextAsync())
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            Assert.Equal(1, (await step.RunAsync(db, new RestoreFollowUpContext(T0, KeepLogins: true, T0.AddDays(1)), Ct)).Affected);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using (var db = await host.ContextAsync())
        {
            var run = await db.CleanupRuns.SingleAsync(Ct);
            Assert.Equal((seed.Armed.Id, CleanupRunState.Paused, CleanupPausedReason.Restore), (run.RuleId!.Value, run.State, run.PausedReason));
            var job = await db.Jobs.SingleAsync(j => j.Id == run.JobId, Ct);
            Assert.Equal((JobState.WaitingForApproval, JobTargetTypes.CleanupRule, seed.Armed.Id), (job.State, job.TargetType, job.TargetId!.Value));
            Assert.False(await db.Jobs.AnyAsync(j => j.TargetId == CleanupTriggerTargets.UnmonitorOnly, Ct));
        }
    }
}
