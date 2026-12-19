using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Lauf <c>cleanup-run</c> (Plan <c>m4-candidates</c>) auf beiden Providern mit Fake-Matcher, Fake-Aktionen, Fake-Unmonitors
/// und Fake-Import (R-N5): DryRun, Kandidaten und Schonfrist, Behalten, Ausführen, Fortsetzen, Wiederholen, Regel trifft nicht
/// mehr, NotifyOnly, Mount-Check, feste Auswahl, Plan-Fehler.
/// </summary>
public sealed class CleanupRunnerTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seed(CandidateHost Host, Library Library, Item Item, CleanupRule Rule);

    private static async Task<Seed> SeedAsync(DatabaseKind kind, PostgresFixture postgres, CleanupAction action = CleanupAction.DeleteFiles, int graceDays = 7,
        bool dryRun = false, Action<CleanupRule>? configure = null)
    {
        var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var item = await host.AddItemAsync(library.Id, "Film");
        var rule = await host.AddRuleAsync(library.Id, "Old", action, graceDays, dryRun, configure);
        host.Matcher.Hit(rule.Id, library.Id, item.Id, 5000);
        return new Seed(host, library, item, rule);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_dry_run_records_run_items_and_creates_no_candidate(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, dryRun: true);
        await using var host = s.Host;
        var second = await host.AddItemAsync(s.Library.Id, "Zweiter");
        host.Matcher.Hit(s.Rule.Id, s.Library.Id, second.Id, 700);

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        var run = await host.RunOfJobAsync(job.Id);
        Assert.Equal((CleanupRunState.Succeeded, true, 2, 2, 5700L), (run.State, run.DryRun, run.Matched, run.Items, run.Bytes));
        await using var db = await host.ContextAsync();
        var items = await db.CleanupRunItems.AsNoTracking().Where(i => i.RunId == run.Id).OrderBy(i => i.Bytes).ToListAsync(Ct);
        Assert.Equal([(second.Id, 700L, CleanupAction.DeleteFiles), (s.Item.Id, 5000L, CleanupAction.DeleteFiles)], items.Select(i => (i.ItemId, i.Bytes, i.Action)));
        Assert.Empty(await db.CleanupCandidates.ToListAsync(Ct));
        Assert.Equal(1, host.Unmonitors.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_armed_rule_announces_with_grace_and_two_rules_share_one_candidate_with_longest_grace_and_gentlest_action(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteFiles, graceDays: 3);
        await using var host = s.Host;
        var start = host.Now;

        await host.RunRuleAsync(s.Rule.Id);
        var first = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Pending, start.AddDays(3), CleanupAction.DeleteFiles), (first.State, first.DeleteAt, first.Action));

        var gentle = await host.AddRuleAsync(s.Library.Id, "Trash", CleanupAction.MoveToTrash, graceDays: 10);
        host.Matcher.Hit(gentle.Id, s.Library.Id, s.Item.Id);
        host.Clock.Advance(TimeSpan.FromDays(1));
        await host.RunRuleAsync(gentle.Id);

        var all = await host.CandidatesAsync();
        var merged = Assert.Single(all);
        Assert.Equal((first.Id, start.AddDays(10), CleanupAction.MoveToTrash), (merged.Id, merged.DeleteAt, merged.Action));
        await using var db = await host.ContextAsync();
        Assert.Equal([s.Rule.Id, gentle.Id], (await db.CleanupCandidateRules.Where(l => l.CandidateId == merged.Id).Select(l => l.RuleId).ToListAsync(Ct)).Order());
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_due_candidate_runs_through_the_steps_records_files_requests_a_partial_scan_and_is_deleted_with_audit(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 2);
        await using var host = s.Host;
        await host.RunRuleAsync(s.Rule.Id);
        host.Clock.Advance(TimeSpan.FromDays(2));

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        var action = host.Actions[CleanupAction.DeleteFiles];
        var candidate = await host.CandidateAsync(s.Item.Id);
        Assert.Equal([(candidate.Id, CleanupStep.None, 0), (candidate.Id, CleanupStep.FilesDeleting, 1), (candidate.Id, CleanupStep.FilesDeleted, 2)], action.Steps);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, 800L, 1), (candidate.State, candidate.Step, candidate.Bytes, candidate.Attempts));
        var files = CleanupFiles.Read(candidate.FilesDeleted);
        Assert.Equal(2, files.Count);
        await using var db = await host.ContextAsync();
        var audit = await db.CleanupAuditEntries.AsNoTracking().Where(a => a.CandidateId == candidate.Id && a.Action == CleanupAuditAction.Deleted).SingleAsync(Ct);
        Assert.Equal(800, audit.Bytes);
        var scans = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan && j.TargetId == s.Library.Id).Select(j => j.Parameters).ToListAsync(Ct);
        var deletedIds = scans.Select(p => JsonSerializer.Deserialize<ScanJobParameters>(p, JobJson.Options)!).SelectMany(p => p.DeletedFileIds ?? []).ToHashSet();
        Assert.Superset(files.Select(f => f.MediaFileId).ToHashSet(), deletedIds);
        var run = await host.RunOfJobAsync(job.Id);
        Assert.Equal((CleanupRunState.Succeeded, 1, 800L), (run.State, run.Items, run.Bytes));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_kept_pending_candidate_is_never_deleted(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 1);
        await using var host = s.Host;
        await host.RunRuleAsync(s.Rule.Id);

        var response = await host.SendAsync(HttpMethod.Post, $"/items/{s.Item.Id}/keep", new { reason = "Lieblingsfilm" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        host.Clock.Advance(TimeSpan.FromDays(2));
        await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(CleanupCandidateState.Kept, (await host.CandidateAsync(s.Item.Id)).State);
        Assert.Single(await host.CandidatesAsync());
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_exception_in_a_step_leaves_the_candidate_executing_and_resume_continues_at_the_saved_step(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.FilesDeleting;

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        var stuck = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.FilesDeleting, 1), (stuck.State, stuck.Step, CleanupFiles.Read(stuck.FilesDeleted).Count));

        var resume = await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        Assert.Equal(JobState.Succeeded, resume.State);
        var done = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Deleted, 1), (done.State, done.Attempts));
        // Fortsetzen beim gespeicherten Schritt mit der schon gelöschten Datei, nicht von vorn.
        Assert.Equal([CleanupStep.None, CleanupStep.FilesDeleting, CleanupStep.FilesDeleting, CleanupStep.FilesDeleted], action.Steps.Select(c => c.Step));
        Assert.Equal(1, action.Steps.ElementAt(2).Files);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_next_rule_run_continues_its_own_executing_candidate_left_by_an_earlier_run(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.FilesDeleting;
        await host.RunRuleAsync(s.Rule.Id);

        await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(s.Item.Id)).State);
        Assert.Equal(CleanupStep.FilesDeleting, action.Steps.ElementAt(2).Step);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resume_releases_an_executing_candidate_that_deleted_nothing_yet_when_no_rule_matches_any_more(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        host.Actions[CleanupAction.DeleteFiles].ThrowAtStep = CleanupStep.None;
        await host.RunRuleAsync(s.Rule.Id);
        host.Matcher.Miss(s.Rule.Id, s.Item.Id);

        await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        var candidate = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Released, CleanupReleaseReasons.Rule, 0), (candidate.State, candidate.ReleasedReason, CleanupFiles.Read(candidate.FilesDeleted).Count));
        Assert.Single(host.Actions[CleanupAction.DeleteFiles].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resume_finishes_a_half_deleted_candidate_without_recheck_even_if_the_rule_misses_and_a_keep_mark_appeared(DatabaseKind kind)
    {
        // D108: Nach der ersten gelöschten Datei kann der Teil-Scan das Item schon entfernt haben; die Regel träfe dann nicht mehr.
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.FilesDeleting;
        await host.RunRuleAsync(s.Rule.Id);
        host.Matcher.Miss(s.Rule.Id, s.Item.Id);
        await using (var db = await host.ContextAsync())
        {
            db.KeepMarks.Add(new KeepMark { ItemId = s.Item.Id, UserId = host.AdminId, Locked = true, CreatedAt = host.Now });
            await db.SaveChangesAsync(Ct);
        }
        var (recheck, syncs) = (host.Matcher.Calls.Count, host.Sync.Calls.Count);

        var job = await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        var candidate = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Deleted, 2), (candidate.State, CleanupFiles.Read(candidate.FilesDeleted).Count));
        Assert.Equal(recheck, host.Matcher.Calls.Count);
        Assert.Equal(syncs, host.Sync.Calls.Count);
        Assert.Equal(1, JobResults.Read(job.Result)!["cleanup.resumed"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resume_holds_an_executing_candidate_that_deleted_nothing_while_its_import_source_is_unreachable(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.None;
        await host.RunRuleAsync(s.Rule.Id);
        var source = new ImportSource { Type = "plex", Name = "plex-a", SourceInstanceKey = "plex-a", ParallelMode = true, CreatedAt = host.Now };
        await using (var db = await host.ContextAsync())
        {
            db.ImportSources.Add(source);
            db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = source.Id, SourceLibraryKey = "1", LibraryId = s.Library.Id });
            await db.SaveChangesAsync(Ct);
        }
        host.Sync.Handler = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>([new HistorySyncResult(source.Id, HistorySyncOutcome.Unreachable, [])]);
        var syncs = host.Sync.Calls.Count;

        var job = await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.None), ((await host.CandidateAsync(s.Item.Id)).State, (await host.CandidateAsync(s.Item.Id)).Step));
        Assert.Equal([s.Item.Id], host.Sync.Calls.Skip(syncs).Single());
        Assert.Single(action.Steps);
        Assert.Equal(1, JobResults.Read(job.Result)!["cleanup.resume-held-back"]);

        host.Sync.Handler = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>([new HistorySyncResult(source.Id, HistorySyncOutcome.Current, [])]);
        await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(s.Item.Id)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_candidate_whose_action_throws_three_times_ends_failed_with_a_notice_and_is_not_resumed_again(DatabaseKind kind)
    {
        // D109: Ohne Grenze bliebe er für immer Executing.
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.FilesDeleting;
        action.KeepThrowing = true;

        await host.RunRuleAsync(s.Rule.Id);
        await host.RunTriggerAsync(CleanupRunTrigger.Resume);
        Assert.Equal(CleanupCandidateState.Executing, (await host.CandidateAsync(s.Item.Id)).State);
        await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        var failed = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.CandidateFailed, (DateTimeOffset?)null, 1),
            (failed.State, failed.LastError, failed.NextAttemptAt, CleanupFiles.Read(failed.FilesDeleted).Count));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(3, await db.CleanupAuditEntries.CountAsync(a => a.CandidateId == failed.Id && a.Action == CleanupAuditAction.Crashed, Ct));
            Assert.Equal(1, await db.CleanupAuditEntries.CountAsync(a => a.CandidateId == failed.Id && a.Action == CleanupAuditAction.Failed, Ct));
            Assert.Equal("cleanup-candidate:" + failed.Id.ToString("D"),
                (await db.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == CleanupErrors.CandidateFailed, Ct)).Scope);
        }
        var steps = action.Steps.Count;

        await host.RunTriggerAsync(CleanupRunTrigger.Resume);
        await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(steps, action.Steps.Count);
        Assert.Single(await host.CandidatesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_candidate_with_arr_unavailable_is_retried_after_the_backoff_and_keeps_its_files(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteViaManager, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteViaManager];
        action.ThrowAtStep = CleanupStep.FilesDeleting;
        await host.RunRuleAsync(s.Rule.Id);
        action.FailWith = CleanupErrors.ArrUnavailable;
        await host.RunRuleAsync(s.Rule.Id);
        var failed = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, host.Now.AddHours(1)), (failed.State, failed.LastError, failed.NextAttemptAt));

        action.FailWith = null;
        host.Clock.Advance(TimeSpan.FromMinutes(59));
        await host.RunRuleAsync(s.Rule.Id);
        Assert.Equal(CleanupCandidateState.Failed, (await host.CandidateAsync(s.Item.Id)).State);
        Assert.Single(await host.CandidatesAsync());

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.RunRuleAsync(s.Rule.Id);

        var retried = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((failed.Id, CleanupCandidateState.Deleted, 2), (retried.Id, retried.State, retried.Attempts));
        Assert.Single(await host.CandidatesAsync());
        // Der Retry setzt beim gespeicherten Schritt mit der schon gelöschten Datei fort.
        Assert.Equal((CleanupStep.FilesDeleting, 1), (action.Steps.ElementAt(3).Step, action.Steps.ElementAt(3).Files));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_candidate_with_a_final_code_is_not_retried_and_blocks_a_new_candidate_after_deleting_files(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteViaManager, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteViaManager];
        action.ThrowAtStep = CleanupStep.FilesDeleting;
        await host.RunRuleAsync(s.Rule.Id);
        action.FailWith = CleanupErrors.ArrMismatch;
        await host.RunRuleAsync(s.Rule.Id);

        host.Clock.Advance(TimeSpan.FromDays(1));
        var job = await host.RunRuleAsync(s.Rule.Id);

        var only = Assert.Single(await host.CandidatesAsync());
        Assert.Equal((CleanupCandidateState.Failed, (DateTimeOffset?)null), (only.State, only.NextAttemptAt));
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, JobResults.Read(job.Result)!["cleanup.blocked-by-failed"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Access_denied_before_any_deletion_is_not_retried_and_the_next_run_announces_a_new_candidate(DatabaseKind kind)
    {
        // D111: Der Admin repariert die Rechte, danach gilt wieder die Schonfrist eines neuen Kandidaten.
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.FailWith = CleanupErrors.FileAccessDenied;
        await host.RunRuleAsync(s.Rule.Id);
        var failed = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.FileAccessDenied, (DateTimeOffset?)null), (failed.State, failed.LastError, failed.NextAttemptAt));

        action.FailWith = null;
        host.Clock.Advance(TimeSpan.FromDays(1));
        await host.RunRuleAsync(s.Rule.Id);

        var all = await host.CandidatesAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal(CleanupCandidateState.Failed, all.Single(c => c.Id == failed.Id).State);
        Assert.Equal((CleanupCandidateState.Deleted, 1), all.Where(c => c.Id != failed.Id).Select(c => (c.State, c.Attempts)).Single());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_plan_failure_before_the_limits_fails_the_pending_candidate_without_calling_the_action(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteViaManager, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteViaManager];
        action.PlanFailure = CleanupErrors.ArrMismatch;

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        var candidate = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrMismatch, 0), (candidate.State, candidate.LastError, candidate.Attempts));
        Assert.Empty(action.Steps);
        await using var db = await host.ContextAsync();
        Assert.True(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.CandidateFailed, Ct));
        Assert.True(await db.CleanupAuditEntries.AnyAsync(a => a.CandidateId == candidate.Id && a.Action == CleanupAuditAction.Failed, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task When_one_of_two_rules_stops_matching_the_candidate_keeps_grace_and_action_of_the_other(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.MoveToTrash, graceDays: 10);
        await using var host = s.Host;
        var start = host.Now;
        var harsh = await host.AddRuleAsync(s.Library.Id, "Hart", CleanupAction.DeleteFiles, graceDays: 2);
        host.Matcher.Hit(harsh.Id, s.Library.Id, s.Item.Id);
        await host.RunRuleAsync(harsh.Id);
        await host.RunRuleAsync(s.Rule.Id);
        Assert.Equal((start.AddDays(10), CleanupAction.MoveToTrash), ((await host.CandidateAsync(s.Item.Id)).DeleteAt, (await host.CandidateAsync(s.Item.Id)).Action));

        host.Matcher.Miss(harsh.Id, s.Item.Id);
        await host.RunRuleAsync(harsh.Id);

        var candidate = Assert.Single(await host.CandidatesAsync());
        Assert.Equal((CleanupCandidateState.Pending, start.AddDays(10), CleanupAction.MoveToTrash), (candidate.State, candidate.DeleteAt, candidate.Action));
        await using var db = await host.ContextAsync();
        Assert.Equal([s.Rule.Id], await db.CleanupCandidateRules.Where(l => l.CandidateId == candidate.Id).Select(l => l.RuleId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_gentler_rule_that_stops_matching_before_deletion_announces_the_harsher_action_anew(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteFiles, graceDays: 2);
        await using var host = s.Host;
        var gentle = await host.AddRuleAsync(s.Library.Id, "Sanft", CleanupAction.MoveToTrash, graceDays: 1);
        host.Matcher.Hit(gentle.Id, s.Library.Id, s.Item.Id);
        await host.RunRuleAsync(s.Rule.Id);
        await host.RunRuleAsync(gentle.Id);
        host.Clock.Advance(TimeSpan.FromDays(2));
        // Erst in der erneuten Prüfung trifft die sanfte Regel nicht mehr: Löschen mit der härteren Aktion erst nach neuer Frist.
        host.Matcher.OnRecheck = (rule, _) =>
        {
            if (rule.Id == gentle.Id)
                host.Matcher.Miss(gentle.Id, s.Item.Id);
            return Task.CompletedTask;
        };

        await host.RunRuleAsync(s.Rule.Id);

        var candidate = Assert.Single(await host.CandidatesAsync());
        Assert.Equal((CleanupCandidateState.Pending, CleanupAction.DeleteFiles, host.Now.AddDays(2)), (candidate.State, candidate.Action, candidate.DeleteAt));
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
        Assert.Empty(host.Actions[CleanupAction.MoveToTrash].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_notify_only_candidate_never_becomes_due_and_carries_no_delete_date_in_badge_and_event(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.NotifyOnly, graceDays: 0);
        await using var host = s.Host;
        var changes = new List<CleanupCandidateChanged>();
        using var subscription = host.Service<IEventBus>().Subscribe<CleanupCandidateChanged>(e => changes.Add(e));

        await host.RunRuleAsync(s.Rule.Id);
        host.Clock.Advance(TimeSpan.FromDays(30));
        await host.RunRuleAsync(s.Rule.Id);

        var candidate = Assert.Single(await host.CandidatesAsync());
        Assert.Equal((CleanupCandidateState.Pending, 0), (candidate.State, candidate.Attempts));
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Null(c.DeleteAt));
        var badges = await host.Service<IItemCleanupInfo>().GetAsync(Snugshelf.Core.Items.ItemViewer.Admin(host.AdminId), [s.Item.Id], Ct);
        Assert.Equal((null, CleanupAction.NotifyOnly), (badges[s.Item.Id].DeleteAt, badges[s.Item.Id].Action));
        // R-N10: ein Hinweis je Regel, nur für neue Kandidaten (der zweite Lauf fand keinen neuen und zählt nicht hoch).
        await using var db = await host.ContextAsync();
        var notice = await db.AdminNotices.SingleAsync(n => n.Code == CleanupErrors.NotifyCandidates, Ct);
        Assert.Equal(("cleanup-notify:" + s.Rule.Id.ToString("D"), 1, AdminNoticeSeverity.Info), (notice.Scope, notice.Count, notice.Severity));
        Assert.Contains("1 new candidate(s)", notice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleting_rule_raises_no_notify_notice(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, CleanupAction.DeleteFiles, graceDays: 7);
        await using var host = s.Host;

        await host.RunRuleAsync(s.Rule.Id);

        Assert.Single(await host.CandidatesAsync());
        await using var db = await host.ContextAsync();
        Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.NotifyCandidates, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_or_empty_library_folder_fails_the_run_with_a_notice_per_library(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync(withFile: false);
        var item = await host.AddItemAsync(library.Id, "Film");
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 0, dryRun: true);
        host.Matcher.Hit(rule.Id, library.Id, item.Id);

        var job = await host.RunRuleAsync(rule.Id);

        Assert.Equal((JobState.Failed, CleanupErrors.MountMissing), (job.State, job.Error));
        Assert.Equal(CleanupRunState.Failed, (await host.RunOfJobAsync(job.Id)).State);
        await using var db = await host.ContextAsync();
        var notice = await db.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == CleanupErrors.MountMissing, Ct);
        Assert.Equal("cleanup-mount:" + library.Id.ToString("D"), notice.Scope);
        Assert.Empty(await db.CleanupRunItems.ToListAsync(Ct));
        Assert.DoesNotContain(host.Matcher.Calls, c => c.RuleId == rule.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_explicit_rule_with_a_disabled_user_goes_back_to_dry_run_and_creates_no_candidate(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0, configure: r => r.UserSet = CleanupUserSet.Explicit);
        await using var host = s.Host;
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRuleUsers.Add(new CleanupRuleUser { RuleId = s.Rule.Id, UserId = user, Mode = CleanupRuleUserMode.Include });
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
            await db.SaveChangesAsync(Ct);
        }

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        await using var check = await host.ContextAsync();
        var rule = await check.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == s.Rule.Id, Ct);
        Assert.Equal((true, CleanupDryRunReasons.UserSetChanged), (rule.DryRun, rule.DryRunReason));
        Assert.Empty(await check.CleanupCandidates.ToListAsync(Ct));
        Assert.Single(await check.CleanupRunItems.ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keeping_during_the_recheck_of_a_run_skips_the_candidate_without_an_error(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 1);
        await using var host = s.Host;
        await host.RunRuleAsync(s.Rule.Id);
        host.Clock.Advance(TimeSpan.FromDays(1));
        HttpStatusCode? keep = null;
        host.Matcher.OnRecheck = async (_, _) =>
        {
            keep ??= (await host.SendAsync(HttpMethod.Post, $"/items/{s.Item.Id}/keep", new { })).StatusCode;
        };

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal((JobState.Succeeded, HttpStatusCode.OK), (job.State, keep));
        Assert.Equal(CleanupCandidateState.Kept, (await host.CandidateAsync(s.Item.Id)).State);
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resume_keeps_an_executing_candidate_that_deleted_nothing_yet_when_its_item_got_a_keep_mark(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        var action = host.Actions[CleanupAction.DeleteFiles];
        action.ThrowAtStep = CleanupStep.None;
        await host.RunRuleAsync(s.Rule.Id);
        await using (var db = await host.ContextAsync())
        {
            db.KeepMarks.Add(new KeepMark { ItemId = s.Item.Id, UserId = host.AdminId, Locked = true, CreatedAt = host.Now });
            await db.SaveChangesAsync(Ct);
        }

        await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        var candidate = await host.CandidateAsync(s.Item.Id);
        Assert.Equal((CleanupCandidateState.Kept, 0), (candidate.State, CleanupFiles.Read(candidate.FilesDeleted).Count));
        Assert.Single(action.Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resume_leaves_an_executing_candidate_of_a_rule_with_a_paused_run_alone(DatabaseKind kind)
    {
        var s = await SeedAsync(kind, postgres, graceDays: 0);
        await using var host = s.Host;
        host.Actions[CleanupAction.DeleteFiles].ThrowAtStep = CleanupStep.FilesDeleting;
        await host.RunRuleAsync(s.Rule.Id);
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRuns.Add(new CleanupRun { RuleId = s.Rule.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = host.Now });
            await db.SaveChangesAsync(Ct);
        }

        var job = await host.RunTriggerAsync(CleanupRunTrigger.Resume);

        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.FilesDeleting), ((await host.CandidateAsync(s.Item.Id)).State, (await host.CandidateAsync(s.Item.Id)).Step));
        Assert.Equal(1, JobResults.Read(job.Result)!["cleanup.resume-paused"]);
        Assert.Equal(2, host.Actions[CleanupAction.DeleteFiles].Steps.Count);
    }
}
