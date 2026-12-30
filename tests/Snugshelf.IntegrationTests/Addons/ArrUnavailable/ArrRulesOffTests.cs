using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// ADDONS.md 9.2 "Deletion through a media manager" with the bundled <c>snugshelf.arr</c> disabled or refused at the
/// start: its rules go to DryRun, its candidates end without a deletion, and nothing falls back to direct deletion.
/// Both providers.
/// </summary>
public sealed class ArrRulesOffTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<OwnershipStatus>> OwnersAsync(ArrOffScene scene, string contentKind, params string[] paths)
    {
        var services = await scene.Services.GetRequiredService<ManagerOwnership>().LoadServicesAsync(Ct);
        var snapshot = await ManagerOwnership.LoadSnapshotAsync(services, contentKind, Ct);
        Assert.False(snapshot.Complete);
        return [.. (await snapshot.ResolveAsync([.. paths.Select(p => new OwnershipQuery(p, new Dictionary<string, string>()))], Ct)).Select(o => o.Status)];
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Off_at_the_start_puts_the_arr_rules_into_dry_run_and_deletes_nothing(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var files = scene.FilesOnDisk();
        Assert.Equal(7, files.Count);

        await scene.RestartOffAsync(reason);

        var rules = await seed.RulesAsync();
        Assert.All(seed.ArrRules, id => Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), rules[id]));
        Assert.All(seed.DirectRules, id => Assert.Equal((false, (string?)null), rules[id]));
        Assert.Equal(seed.ArrRules.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal),
            (await scene.Host.NoticesAsync(CleanupDryRunReasons.ManagerUnavailable)).Select(n => n.Scope).Order(StringComparer.Ordinal));
        foreach (var rule in seed.ArrRules)
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleManagerUnavailable), await scene.RefusedAsync(HttpMethod.Post, $"/cleanup/rules/{rule}/arm"));

        // Runs by hand of the rules in DryRun only record their hits.
        foreach (var rule in seed.ArrRules)
            await scene.RunRuleAsync(rule);
        await using (var db = await scene.Host.ContextAsync())
        {
            var runs = await db.CleanupRuns.AsNoTracking().Where(r => r.JobId != null && r.RuleId != null).ToListAsync(Ct);
            Assert.Equal(seed.ArrRules.Order(), runs.Select(r => r.RuleId!.Value).Order());
            Assert.All(runs, r => Assert.Equal((CleanupRunState.Succeeded, true), (r.State, r.DryRun)));
            // Two movies after 2018, three episodes, and no movie counts as monitored.
            Assert.Equal((2, 3, 0), (Matched(seed.MoviesViaArr), Matched(seed.EpisodesViaArr), Matched(seed.Monitored)));
            int Matched(Guid rule) => runs.Single(r => r.RuleId == rule).Matched;
        }

        Assert.Equal(files, scene.FilesOnDisk());
        Assert.Empty(scene.Arr.Log);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Off_at_the_start_ends_started_deletions_without_deleting_and_keeps_the_duty(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var files = scene.FilesOnDisk();

        await scene.RestartOffAsync(reason);

        // The deletion had begun: its step fails and may be repeated.
        var begun = await seed.CandidateAsync(seed.Begun);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, CleanupStep.FilesDeleting, "[]"),
            (begun.State, begun.LastError, begun.Step, begun.FilesDeleted));
        Assert.Equal(scene.Clock.GetUtcNow().AddHours(1), begun.NextAttemptAt);
        // Nothing was deleted yet and no armed rule wants it any more.
        var untouched = await seed.CandidateAsync(seed.Untouched);
        Assert.Equal((CleanupCandidateState.Released, CleanupReleaseReasons.Rule), (untouched.State, untouched.ReleasedReason));
        // The armed direct rule announced this movie itself; it keeps the date and never deletes earlier.
        var shared = await seed.CandidateAsync(seed.Shared);
        Assert.Equal((CleanupCandidateState.Pending, CleanupAction.DeleteFiles, seed.SharedDeleteAt), (shared.State, shared.Action, shared.DeleteAt));
        Assert.Equal((0, (string?)null), await seed.DutyAsync());

        var outcome = await scene.Services.GetRequiredService<Snugshelf.Cleanup.Actions.ICleanupUnmonitors>().ProcessPendingAsync(Ct);
        Assert.Equal((0, 0), (outcome.Done, outcome.Failed));
        Assert.Equal((0, (string?)null), await seed.DutyAsync());
        Assert.Equal(files, scene.FilesOnDisk());
        Assert.Empty(scene.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Off_at_the_start_no_file_has_a_known_owner_and_no_movie_counts_as_monitored(DatabaseKind kind)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var monitored = await RuleRowAsync(scene, seed.Monitored);
        Assert.Equal(new[] { seed.PaperLanterns, seed.DistantBells }.Order(),
            (await scene.Host.Matcher().MatchAsync(monitored, null, Ct)).Select(m => m.ItemId).Order());

        await scene.RestartOffAsync(NotLoaded.Disabled);

        Assert.Empty(await scene.Host.Matcher().MatchAsync(monitored, null, Ct));
        Assert.Equal([OwnershipStatus.Unknown, OwnershipStatus.Unknown], await OwnersAsync(scene, "movie", seed.PaperLanternsFile, seed.OwnCutFile));
        Assert.Equal([OwnershipStatus.Unknown], await OwnersAsync(scene, "series", seed.SpringTideFile));
        Assert.Empty(scene.Arr.Log);
    }

    /// <summary>The direct rule deletes what it names, as with the addon, and nothing of the *arr rules beside it.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_armed_direct_rule_deletes_only_its_own_title_while_the_addon_is_off(DatabaseKind kind)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        await scene.RestartOffAsync(NotLoaded.Disabled);
        var files = scene.FilesOnDisk();

        await scene.RunRuleAsync(seed.Direct);
        await scene.RunRuleAsync(seed.DirectLate);

        Assert.Equal(files.Where(f => !f.StartsWith(seed.OwnCutFile + " ", StringComparison.Ordinal)), scene.FilesOnDisk());
        Assert.False(File.Exists(seed.OwnCutFile));
        Assert.Equal((CleanupCandidateState.Pending, seed.SharedDeleteAt), ((await seed.CandidateAsync(seed.Shared)).State, (await seed.CandidateAsync(seed.Shared)).DeleteAt));
        Assert.Empty(scene.Arr.Log);
    }

    private static async Task<CleanupRule> RuleRowAsync(ArrOffScene scene, Guid rule)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == rule, Ct);
    }
}
