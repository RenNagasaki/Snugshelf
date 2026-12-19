using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Angehaltene Läufe (D105, Review H-5, H-6, Re-Review R-H1) auf beiden Providern: Limits halten den Lauf samt Job an, der Job
/// bleibt über einen Neustart liegen, <c>approve</c> gibt ihn über <c>ReleaseWaitingAsync</c> frei und führt nur die bei
/// <c>StartedAt</c> fälligen aus; Restore-Läufe werten nach der Freigabe neu aus, bis dahin laufen nur Unmonitors.
/// </summary>
public sealed class CleanupPausedRunTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Exceeded_limits_pause_run_and_job_which_survive_a_restart_and_approve_runs_only_the_candidates_due_at_the_start(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 0, configure: r => r.MaxItemsPerRun = 1);
        var a = await host.AddItemAsync(library.Id, "A");
        var b = await host.AddItemAsync(library.Id, "B");
        host.Matcher.Hit(rule.Id, library.Id, a.Id);
        host.Matcher.Hit(rule.Id, library.Id, b.Id);

        var job = await host.RunRuleAsync(rule.Id);

        Assert.Equal((JobState.WaitingForApproval, (DateTimeOffset?)null), (job.State, job.FinishedAt));
        var run = await host.RunOfJobAsync(job.Id);
        Assert.Equal((CleanupRunState.Paused, CleanupPausedReason.Limits, 2, 2000L), (run.State, run.PausedReason, run.Matched, run.Bytes));
        Assert.Equal(run.Id, CleanupParametersOf(job).RunId);
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Pending, c.State));
        await using (var db = await host.ContextAsync())
            Assert.True(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.RunPaused, Ct));

        await host.RestartAsync();
        await using (var db = await host.ContextAsync())
            Assert.Equal(JobState.WaitingForApproval, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, Ct)).State);

        // Nach dem Anhalten fällig: gehört nicht zur Freigabe, sondern in den nächsten Lauf.
        host.Clock.Advance(TimeSpan.FromHours(1));
        var late = await host.AddItemAsync(library.Id, "Spät");
        await using (var db = await host.ContextAsync())
        {
            var candidate = new CleanupCandidate
            {
                ItemId = late.Id, LibraryId = library.Id, DeleteAt = host.Now, Action = CleanupAction.DeleteFiles, CreatedAt = host.Now, ChangedAt = host.Now,
            };
            db.CleanupCandidates.Add(candidate);
            db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            await db.SaveChangesAsync(Ct);
        }

        var approved = await host.ReadAsync<CleanupRunView>(await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{run.Id}/approve"));
        Assert.Equal(run.Id, approved.Id);
        var finished = await host.WaitForAsync(job.Id, JobState.Succeeded, JobState.Failed);

        Assert.Equal(JobState.Succeeded, finished.State);
        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(a.Id)).State);
        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(b.Id)).State);
        Assert.Equal(CleanupCandidateState.Pending, (await host.CandidateAsync(late.Id)).State);
        var after = await host.RunOfJobAsync(job.Id);
        Assert.Equal((CleanupRunState.Succeeded, 2), (after.State, after.Items));

        var again = await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{run.Id}/approve");
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunNotPaused), (again.StatusCode, await CandidateHost.CodeAsync(again)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restore_paused_rule_runs_only_unmonitors_until_approve_which_evaluates_anew(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 0);
        var item = await host.AddItemAsync(library.Id, "A");
        host.Matcher.Hit(rule.Id, library.Id, item.Id);
        var run = new CleanupRun { RuleId = rule.Id, Trigger = CleanupRunTrigger.Resume, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Restore, StartedAt = host.Now };
        var request = CleanupRunJobParameters.ForRule(rule.Id, CleanupRunTrigger.Resume, run.Id);
        var parked = new Job
        {
            Kind = request.Kind, TargetType = request.TargetType, TargetId = request.TargetId, Parameters = request.Parameters,
            State = JobState.WaitingForApproval, CreatedAt = host.Now,
        };
        run.JobId = parked.Id;
        await using (var db = await host.ContextAsync())
        {
            var candidate = new CleanupCandidate
            {
                ItemId = item.Id, LibraryId = library.Id, DeleteAt = host.Now.AddDays(-1), Action = CleanupAction.DeleteFiles, CreatedAt = host.Now, ChangedAt = host.Now,
            };
            db.AddRange(run, parked, candidate, new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            await db.SaveChangesAsync(Ct);
        }

        // Regellauf während des angehaltenen Laufs: kein Executing, keine Auswertung (D106 (1)).
        var manual = await host.EnqueueAsync(CleanupRunJobParameters.ForRule(rule.Id, CleanupRunTrigger.Manual));
        Assert.Equal((parked.Id, false), (manual.JobId, manual.Created));
        var schedule = await host.Service<IJobScheduler>().EnqueueAsync(CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.UnmonitorOnly), Ct);
        var unmonitorOnly = await host.WaitForAsync(schedule.JobId, JobState.Succeeded, JobState.Failed);

        Assert.Equal(JobState.Succeeded, unmonitorOnly.State);
        Assert.Equal(1, host.Unmonitors.Calls);
        Assert.Empty(host.Matcher.Calls);
        Assert.Equal(CleanupCandidateState.Pending, (await host.CandidateAsync(item.Id)).State);

        var approve = await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{run.Id}/approve");
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var job = await host.WaitForAsync(parked.Id, JobState.Succeeded, JobState.Failed);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Contains(host.Matcher.Calls, c => c.RuleId == rule.Id && c.ItemIds is null);
        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(item.Id)).State);
        Assert.Equal(2, host.Unmonitors.Calls);
        Assert.Equal(CleanupRunState.Succeeded, (await host.RunOfJobAsync(parked.Id)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_rule_run_while_a_run_of_the_rule_is_paused_does_nothing_but_unmonitors(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 0);
        var item = await host.AddItemAsync(library.Id, "A");
        host.Matcher.Hit(rule.Id, library.Id, item.Id);
        await using (var db = await host.ContextAsync())
        {
            // Angehaltener Lauf ohne wartenden Job (z. B. aus dem Archiv), so kommt der neue Auftrag durch den Job-Index.
            db.CleanupRuns.Add(new CleanupRun { RuleId = rule.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Restore, StartedAt = host.Now });
            var candidate = new CleanupCandidate
            {
                ItemId = item.Id, LibraryId = library.Id, DeleteAt = host.Now.AddDays(-1), Action = CleanupAction.DeleteFiles, CreatedAt = host.Now, ChangedAt = host.Now,
            };
            db.AddRange(candidate, new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            await db.SaveChangesAsync(Ct);
        }

        var job = await host.RunRuleAsync(rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, JobResults.Read(job.Result)!["cleanup.paused"]);
        Assert.Equal(1, host.Unmonitors.Calls);
        Assert.Empty(host.Matcher.Calls);
        Assert.Equal(CleanupCandidateState.Pending, (await host.CandidateAsync(item.Id)).State);
        await using var check = await host.ContextAsync();
        Assert.Equal(1, await check.CleanupRuns.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discarding_a_paused_run_keeps_candidates_pending_and_the_next_run_starts(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 0, configure: r => r.MaxBytesPerRun = 1500);
        var a = await host.AddItemAsync(library.Id, "A");
        var b = await host.AddItemAsync(library.Id, "B");
        host.Matcher.Hit(rule.Id, library.Id, a.Id);
        host.Matcher.Hit(rule.Id, library.Id, b.Id);
        var first = await host.RunRuleAsync(rule.Id);
        var paused = await host.RunOfJobAsync(first.Id);
        Assert.Equal(CleanupPausedReason.Limits, paused.PausedReason);

        var discard = await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{paused.Id}/discard");
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Pending, c.State));

        await using (var db = await host.ContextAsync())
            await db.CleanupRules.Where(r => r.Id == rule.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.MaxBytesPerRun, (long?)null), Ct);
        var next = await host.RunRuleAsync(rule.Id);

        Assert.Equal(JobState.Succeeded, next.State);
        Assert.NotEqual(paused.Id, (await host.RunOfJobAsync(next.Id)).Id);
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Deleted, c.State));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Approve_answers_404_for_an_unknown_and_409_for_a_finished_run(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", dryRun: true);
        var job = await host.RunRuleAsync(rule.Id);
        var run = await host.RunOfJobAsync(job.Id);

        var unknown = await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{Guid.CreateVersion7()}/approve");
        var finished = await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{run.Id}/approve");

        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.RunNotFound), (unknown.StatusCode, await CandidateHost.CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunNotPaused), (finished.StatusCode, await CandidateHost.CodeAsync(finished)));
    }

    private static CleanupRunJobParameters CleanupParametersOf(Job job) =>
        System.Text.Json.JsonSerializer.Deserialize<CleanupRunJobParameters>(job.Parameters, JobJson.Options)!;
}
