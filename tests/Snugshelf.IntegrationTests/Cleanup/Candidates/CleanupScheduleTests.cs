using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Zeitplan der Lösch-Regeln (<see cref="CleanupScheduleService"/>, D106 (1), wie D102) auf beiden Providern, direkt über
/// <see cref="CleanupScheduleService.EnqueueDueAsync"/> mit festen Zeitfenstern.
/// </summary>
public sealed class CleanupScheduleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Day = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Due_enabled_rules_are_queued_paused_and_disabled_ones_not_and_a_running_backup_defers_them(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var daily = await host.AddRuleAsync(library.Id, "Täglich", configure: r => r.Schedule = null);
        var dry = await host.AddRuleAsync(library.Id, "Probe", dryRun: true, configure: r => r.Schedule = "30 4 * * *");
        var off = await host.AddRuleAsync(library.Id, "Aus", configure: r => { r.Schedule = null; r.Enabled = false; });
        var paused = await host.AddRuleAsync(library.Id, "Angehalten", configure: r => r.Schedule = null);
        var later = await host.AddRuleAsync(library.Id, "Später", configure: r => r.Schedule = "0 6 * * *");
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRuns.Add(new CleanupRun { RuleId = paused.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = host.Now });
            await db.SaveChangesAsync(Ct);
        }
        var schedule = host.Service<CleanupScheduleService>();

        // Ein laufendes Backup stellt die fälligen zurück, ohne Job.
        var backup = new Job { Kind = JobKinds.Backup, State = JobState.Running, CreatedAt = host.Now, StartedAt = host.Now };
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.Add(backup);
            await db.SaveChangesAsync(Ct);
        }
        var deferred = await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddHours(3), Day.AddHours(5), Ct);
        Assert.Empty(deferred);
        Assert.Equal(new[] { daily.Id, dry.Id }.Order(), schedule.Deferred.Order());

        await using (var db = await host.ContextAsync())
            await db.Jobs.Where(j => j.Id == backup.Id).ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.Succeeded), Ct);
        var queued = await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddHours(5), Day.AddHours(5).AddMinutes(1), Ct);

        Assert.Equal(new[] { daily.Id, dry.Id }.Order(), queued.Order());
        Assert.Empty(schedule.Deferred);
        await using var check = await host.ContextAsync();
        var jobs = await check.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.CleanupRun).ToListAsync(Ct);
        Assert.Equal(new[] { daily.Id, dry.Id }.Order(), jobs.Select(j => j.TargetId!.Value).Order());
        Assert.All(jobs, j => Assert.Equal(CleanupRunTrigger.Schedule,
            System.Text.Json.JsonSerializer.Deserialize<CleanupRunJobParameters>(j.Parameters, JobJson.Options)!.Trigger));
        Assert.DoesNotContain(jobs, j => j.TargetId == off.Id || j.TargetId == paused.Id || j.TargetId == later.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_running_scan_of_a_rule_library_defers_only_that_rule(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var scanned = await host.AddLibraryAsync("Scan");
        var idle = await host.AddLibraryAsync("Ruhig");
        var waiting = await host.AddRuleAsync(scanned.Id, "Wartet", configure: r => r.Schedule = null);
        var runs = await host.AddRuleAsync(idle.Id, "Läuft", configure: r => r.Schedule = null);
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.Add(new Job { Kind = JobKinds.Scan, TargetType = JobTargetTypes.Library, TargetId = scanned.Id, State = JobState.Running, CreatedAt = host.Now });
            await db.SaveChangesAsync(Ct);
        }

        var queued = await host.Service<CleanupScheduleService>().EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddHours(3), Day.AddHours(5), Ct);

        Assert.Equal([runs.Id], queued);
        Assert.Equal([waiting.Id], host.Service<CleanupScheduleService>().Deferred);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deferred_run_waits_at_most_until_the_next_occurrence_then_that_one_is_skipped_with_a_notice(DatabaseKind kind)
    {
        // D112: Ein Scan, der nie endet, staut sonst keinen Termin auf, sondern lässt ihn still ausfallen.
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Täglich", configure: r => r.Schedule = "0 4 * * *");
        var scan = new Job { Kind = JobKinds.Scan, TargetType = JobTargetTypes.Library, TargetId = library.Id, State = JobState.Running, CreatedAt = host.Now };
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.Add(scan);
            await db.SaveChangesAsync(Ct);
        }
        var schedule = host.Service<CleanupScheduleService>();

        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddHours(3), Day.AddHours(5), Ct));
        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddHours(5), Day.AddDays(1).AddHours(3), Ct));
        await using (var db = await host.ContextAsync())
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.ScheduleSkipped, Ct));

        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddDays(1).AddHours(3), Day.AddDays(1).AddHours(5), Ct));

        Assert.Equal([rule.Id], schedule.Deferred);
        await using (var db = await host.ContextAsync())
        {
            var notice = await db.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == CleanupErrors.ScheduleSkipped, Ct);
            Assert.Equal(("cleanup-schedule:" + rule.Id.ToString("D"), AdminNoticeSeverity.Warning), (notice.Scope, notice.Severity));
            await db.Jobs.Where(j => j.Id == scan.Id).ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.Succeeded), Ct);
        }

        Assert.Equal([rule.Id], await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, Day.AddDays(1).AddHours(5), Day.AddDays(1).AddHours(5).AddMinutes(1), Ct));
        await using var check = await host.ContextAsync();
        Assert.Equal(1, await check.Jobs.CountAsync(j => j.Kind == JobKinds.CleanupRun, Ct));
    }
}
