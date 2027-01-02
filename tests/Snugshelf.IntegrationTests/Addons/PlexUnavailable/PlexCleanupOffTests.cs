using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.PlexUnavailable;

/// <summary>
/// ADDONS.md 9.2 "Import without its source" for deletions: while the bundled <c>snugshelf.plex</c> is off, a due candidate
/// of a library in parallel mode stays pending and its file on disk. With the addon the same scene deletes the file. Both
/// providers.
/// </summary>
public sealed class PlexCleanupOffTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AdminNotice> UnreachableNoticeAsync(PlexOffScene scene)
    {
        var notice = Assert.Single(await scene.Host.NoticesAsync(CleanupErrors.SourceUnreachable));
        Assert.Equal((AdminNoticeSeverity.Warning, "cleanup-source:" + scene.Source.ToString("D")), (notice.Severity, notice.Scope));
        Assert.Equal($"Import source {scene.Source} could not be checked before deleting (Unreachable); 1 cleanup candidate(s) stay pending.", notice.Message);
        return notice;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Control_with_the_addon_the_rule_asks_plex_and_deletes_the_file(DatabaseKind kind)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        Assert.Equal(scene.BothFiles, scene.FilesOnDisk());
        scene.ReleaseSlots();
        await scene.Host.WaitForJobAsync(scene.QueuedRun);
        // Past MaxImportAgeHours, so the run must ask the source instead of trusting the last import.
        scene.Clock.Advance(TimeSpan.FromHours(7));
        scene.Plex.Server.Requests.Clear();

        var result = await scene.RunRuleAsync();

        Assert.Equal((1L, 0L), ((long)result["cleanup.due"]!, (long)result["cleanup.held-back"]!));
        Assert.Contains(scene.Plex.Server.Requests, r => r.Path == "status/sessions/history/all");
        Assert.Equal(scene.OnlyOther, scene.FilesOnDisk());
        Assert.Equal((scene.Candidate, CleanupCandidateState.Deleted), ((await scene.CandidateAsync()).Id, (await scene.CandidateAsync()).State));
        Assert.Empty(await scene.Host.NoticesAsync(CleanupErrors.SourceUnreachable));
        await using var db = await scene.Host.ContextAsync();
        Assert.Equal([ImportRunStatus.Succeeded],
            await db.ImportRuns.Where(r => r.Trigger == ImportRunTrigger.HistorySync).Select(r => r.Status).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task While_the_addon_is_off_a_due_candidate_stays_pending_and_its_file_on_disk(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        var before = await scene.CandidateAsync();
        await scene.TurnOffAsync(off);

        // The last import is minutes old: a source that is on would count as current without a request.
        var fresh = await scene.RunRuleAsync();
        Assert.Equal((1L, 1L), ((long)fresh["cleanup.due"]!, (long)fresh["cleanup.held-back"]!));
        Assert.Equal(1, (await UnreachableNoticeAsync(scene)).Count);
        scene.Clock.Advance(TimeSpan.FromHours(7));
        var stale = await scene.RunRuleAsync();
        Assert.Equal((1L, 1L), ((long)stale["cleanup.due"]!, (long)stale["cleanup.held-back"]!));
        Assert.Equal(2, (await UnreachableNoticeAsync(scene)).Count);

        var after = await scene.CandidateAsync();
        Assert.Equal((before.Id, CleanupCandidateState.Pending, before.DeleteAt, CleanupStep.None, "[]", null, 0),
            (after.Id, after.State, after.DeleteAt, after.Step, after.FilesDeleted, after.LastError, after.Attempts));
        Assert.Equal(scene.BothFiles, scene.FilesOnDisk());
        await using (var db = await scene.Host.ContextAsync())
        {
            var rule = await db.CleanupRules.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((true, false, (string?)null), (rule.Enabled, rule.DryRun, rule.DryRunReason));
            Assert.False(await db.CleanupAuditEntries.AnyAsync(a => a.Action == CleanupAuditAction.Deleted, Ct));
            Assert.Null((await db.Items.AsNoTracking().SingleAsync(i => i.Id == scene.DueItem, Ct)).RemovedAt);
            Assert.False(await db.ImportRuns.AnyAsync(r => r.Trigger == ImportRunTrigger.HistorySync, Ct));
        }
        var synced = Assert.Single(await scene.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([scene.DueItem], Ct));
        Assert.Equal((scene.Source, HistorySyncOutcome.Unreachable, 0), (synced.ImportSourceId, synced.Outcome, synced.Active.Count));
        Assert.Empty(scene.Plex.Server.Requests);
    }

    /// <summary>The start itself resumes a deletion that had begun, without anyone running the rule.</summary>
    [Theory]
    [InlineData(DatabaseKind.Postgres, PlexOff.AtStart)]
    [InlineData(DatabaseKind.Postgres, PlexOff.FailedLoad)]
    [InlineData(DatabaseKind.Sqlite, PlexOff.AtStart)]
    [InlineData(DatabaseKind.Sqlite, PlexOff.FailedLoad)]
    public async Task A_deletion_begun_before_the_restart_is_held_back_by_the_start(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);

        await scene.TurnOffAsync(off, db => db.CleanupCandidates.ExecuteUpdateAsync(u => u.SetProperty(c => c.State, CleanupCandidateState.Executing), Ct));

        await using (var db = await scene.Host.ContextAsync())
        {
            var resumed = await db.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.CleanupRun && j.TargetType == JobTargetTypes.CleanupTrigger, Ct);
            Assert.Equal(JobState.Succeeded, resumed.State);
            Assert.Contains("\"cleanup.resume-held-back\":1", resumed.Result!.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        }
        var candidate = await scene.CandidateAsync();
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.None, "[]"), (candidate.State, candidate.Step, candidate.FilesDeleted));
        Assert.Equal(1, (await UnreachableNoticeAsync(scene)).Count);
        Assert.Equal(scene.BothFiles, scene.FilesOnDisk());
        Assert.Empty(scene.Plex.Server.Requests);
    }

    /// <summary>
    /// Every other table, the ones of the import included, keeps every row and column. Of the import only the refused run adds
    /// its <c>ImportRun</c>; the candidate changes in its check stamp and row version (the test above compares its fields).
    /// </summary>
    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task While_the_addon_is_off_no_table_of_the_import_changes_but_for_the_refused_run(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        await scene.TurnOffAsync(off);
        await scene.RunRuleAsync();
        scene.Clock.Advance(TimeSpan.FromHours(7));
        await scene.RunRuleAsync();

        // The failed load raises its own notice; each start of the test host adds its admin.
        List<string> expected =
        [
            "AddonState -1 +1", off == PlexOff.FailedLoad ? "AdminNotice -0 +2" : "AdminNotice -0 +1", "CleanupCandidate -1 +1", "CleanupRun -0 +2",
            "ImportRun -0 +1", "SecurityAudit -0 +1",
        ];
        if (off != PlexOff.UntilRestart)
            expected.Add("User -0 +1");
        Assert.Equal(expected, (await scene.ChangesAsync()).Where(c => !c.StartsWith("Job ", StringComparison.Ordinal)));
        await using var db = await scene.Host.ContextAsync();
        Assert.Equal([(JobState.Succeeded, null), (JobState.Succeeded, null), (JobState.Failed, ImportErrors.SourceTypeUnavailable)],
            (await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ImportRun).ToListAsync(Ct)).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id)
                .Select(j => (j.State, j.Error)));
        Assert.Empty(scene.Plex.Server.Requests);
    }
}
