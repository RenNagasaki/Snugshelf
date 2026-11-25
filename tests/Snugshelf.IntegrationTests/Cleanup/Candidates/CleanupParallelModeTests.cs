using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Parallelbetrieb vor dem Löschen (D21, DELETION_RULES „Parallelbetrieb“, Review H-2, M-12) auf beiden Providern mit einem
/// Fake-<see cref="IHistorySync"/>: einmal je Lauf mit allen fälligen Items, ohne Lauf-Lock; eine nicht erreichbare oder belegte
/// Quelle und eine laufende Wiedergabe halten die Kandidaten <c>Pending</c>.
/// </summary>
public sealed class CleanupParallelModeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seed(CandidateHost Host, Library Library, Item First, Item Second, CleanupRule Rule);

    private static async Task<Seed> SeedDueAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var rule = await host.AddRuleAsync(library.Id, "Old", graceDays: 1);
        var first = await host.AddItemAsync(library.Id, "A");
        var second = await host.AddItemAsync(library.Id, "B");
        host.Matcher.Hit(rule.Id, library.Id, first.Id);
        host.Matcher.Hit(rule.Id, library.Id, second.Id);
        await host.RunRuleAsync(rule.Id);
        host.Clock.Advance(TimeSpan.FromDays(1));
        return new Seed(host, library, first, second, rule);
    }

    private static async Task<Guid> AddSourceAsync(CandidateHost host, Guid libraryId, string key)
    {
        var source = new ImportSource { Type = "plex", Name = key, SourceInstanceKey = key, ParallelMode = true, CreatedAt = host.Now };
        await using var db = await host.ContextAsync();
        db.ImportSources.Add(source);
        db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = source.Id, SourceLibraryKey = "1", LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return source.Id;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_sync_runs_once_per_run_with_all_due_items_and_without_the_run_lock(DatabaseKind kind)
    {
        var s = await SeedDueAsync(kind, postgres);
        await using var host = s.Host;
        bool? lockWasFree = null;
        host.Sync.Handler = async _ =>
        {
            // Ein zweiter Nehmer des Lauf-Locks (z. B. eine Regeländerung) kommt durch, solange die Quelle wartet.
            var held = await host.Service<IJobLock>().TryAcquireAsync(JobLockKeys.CleanupRun, Ct);
            lockWasFree = held is not null;
            if (held is not null)
                await held.DisposeAsync();
            return [];
        };

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.True(lockWasFree);
        var call = Assert.Single(host.Sync.Calls);
        Assert.Equal(new[] { s.First.Id, s.Second.Id }.Order(), call.Order());
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Deleted, c.State));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unreachable_source_keeps_its_candidates_pending_with_a_notice(DatabaseKind kind)
    {
        var s = await SeedDueAsync(kind, postgres);
        await using var host = s.Host;
        var source = await AddSourceAsync(host, s.Library.Id, "plex-a");
        host.Sync.Handler = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>([new HistorySyncResult(source, HistorySyncOutcome.Unreachable, [])]);

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal((CleanupCandidateState.Pending, 0), (c.State, c.Attempts)));
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
        await using var db = await host.ContextAsync();
        var notice = await db.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == CleanupErrors.SourceUnreachable, Ct);
        Assert.Equal("cleanup-source:" + source.ToString("D"), notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Of_two_sources_one_busy_keeps_the_candidates_pending(DatabaseKind kind)
    {
        var s = await SeedDueAsync(kind, postgres);
        await using var host = s.Host;
        var up = await AddSourceAsync(host, s.Library.Id, "plex-a");
        var busy = await AddSourceAsync(host, s.Library.Id, "plex-b");
        host.Sync.Handler = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>(
            [new HistorySyncResult(up, HistorySyncOutcome.Current, []), new HistorySyncResult(busy, HistorySyncOutcome.Busy, [])]);

        await host.RunRuleAsync(s.Rule.Id);

        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Pending, c.State));
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_running_playback_in_the_source_holds_back_only_that_item(DatabaseKind kind)
    {
        var s = await SeedDueAsync(kind, postgres);
        await using var host = s.Host;
        var source = await AddSourceAsync(host, s.Library.Id, "plex-a");
        host.Sync.Handler = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>(
            [new HistorySyncResult(source, HistorySyncOutcome.Current, [new SourceActivityOnItem(s.First.Id, null)])]);

        await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(CleanupCandidateState.Pending, (await host.CandidateAsync(s.First.Id)).State);
        Assert.Equal(CleanupCandidateState.Deleted, (await host.CandidateAsync(s.Second.Id)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rule_switched_to_dry_run_while_the_source_syncs_deletes_nothing(DatabaseKind kind)
    {
        var s = await SeedDueAsync(kind, postgres);
        await using var host = s.Host;
        host.Sync.Handler = async _ =>
        {
            await using var db = await host.ContextAsync();
            await db.CleanupRules.Where(r => r.Id == s.Rule.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.DryRun, true), Ct);
            return [];
        };

        var job = await host.RunRuleAsync(s.Rule.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(host.Actions[CleanupAction.DeleteFiles].Steps);
        Assert.All(await host.CandidatesAsync(), c => Assert.Equal(CleanupCandidateState.Pending, c.State));
    }
}
