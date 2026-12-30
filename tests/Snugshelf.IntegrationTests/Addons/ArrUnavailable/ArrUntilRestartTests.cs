using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// Between disabling the bundled <c>snugshelf.arr</c> and the restart: rules, requests, syncs and scans stop using it at
/// once, its operations answer until the restart (ADDONS.md 10). Both providers.
/// </summary>
public sealed class ArrUntilRestartTests(PostgresFixture postgres)
{
    private static readonly (HttpStatusCode, string?) Unavailable = (HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Disabled_rules_that_are_still_armed_delete_nothing_before_the_restart(DatabaseKind kind)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var files = scene.FilesOnDisk();

        await scene.SetEnabledAsync(false);

        // The start step moves the rules, so they are armed until then.
        var rules = await seed.RulesAsync();
        Assert.All(seed.ArrRules.Concat(seed.DirectRules), id => Assert.Equal((false, (string?)null), rules[id]));
        foreach (var rule in seed.ArrRules)
            await scene.RunRuleAsync(rule);

        foreach (var id in new[] { seed.Begun, seed.Untouched })
        {
            var candidate = await seed.CandidateAsync(id);
            Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, "[]"), (candidate.State, candidate.LastError, candidate.FilesDeleted));
        }
        Assert.Equal((CleanupCandidateState.Pending, CleanupAction.DeleteViaManager), ((await seed.CandidateAsync(seed.Shared)).State, (await seed.CandidateAsync(seed.Shared)).Action));
        Assert.Equal((0, (string?)null), await seed.DutyAsync());
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleManagerUnavailable), await RearmAsync(scene, seed.Monitored));
        Assert.Equal(files, scene.FilesOnDisk());
        Assert.Empty(scene.Arr.Log);

        await scene.RestartOffAsync(NotLoaded.Disabled);

        rules = await seed.RulesAsync();
        Assert.All(new[] { seed.MoviesViaArr, seed.EpisodesViaArr }, id => Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), rules[id]));
        Assert.Equal(files, scene.FilesOnDisk());
        Assert.Empty(scene.Arr.Log);
    }

    private static async Task<(HttpStatusCode, string?)> RearmAsync(ArrOffScene scene, Guid rule)
    {
        using var disarmed = await scene.Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{rule}/disarm");
        Assert.Equal(HttpStatusCode.OK, disarmed.StatusCode);
        return await scene.RefusedAsync(HttpMethod.Post, $"/cleanup/rules/{rule}/arm");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Requests_syncs_and_dates_stop_at_once_while_the_operations_answer_until_the_restart(DatabaseKind kind)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        Assert.Contains(seed.PaperLanternsFile, await DatesAsync(scene));
        var rows = await scene.RowsAsync();

        await scene.SetEnabledAsync(false);

        Assert.Empty(await DatesAsync(scene));
        Assert.Equal((false, false, false, "none"), await ArrRequestsOffTests.TitleAsync(scene, seed, "800032"));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, "/requests", ArrOffSeed.Movie("13"), seed.Jane));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, $"/requests/{seed.Pending}/approve", new { version = await seed.VersionAsync(seed.Pending) }));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, $"/requests/{seed.Failed}/retry"));
        var requests = await scene.Services.GetRequiredService<RequestSync>().RunAsync(Ct);
        var holdings = await scene.Services.GetRequiredService<HoldingsSync>().RunAsync(Ct);
        Assert.Equal((0, 0, 0), (requests.Resent, requests.Checked, requests.InstancesFailed.Count));
        Assert.Equal((0, 0, 0), (holdings.InstancesSynced.Count, holdings.InstancesFailed.Count, holdings.Deleted));

        Assert.Equal(new[] { scene.Radarr.Instance.Id, scene.Sonarr.Instance.Id }.Order(),
            (await scene.GetAsync("/integrations/arr")).AsArray().Select(i => i!["id"]!.GetValue<Guid>()).Order());
        Assert.Equal((HttpStatusCode.OK, null), await scene.HookAsync(scene.Radarr, scene.Radarr.WebhookSecret));
        Assert.Equal((HttpStatusCode.Unauthorized, "arr.webhook_unauthorized"), await scene.HookAsync(scene.Radarr, "wrong"));
        Assert.Equal(rows, await scene.RowsAsync());
        Assert.Empty(scene.Arr.Log);

        await scene.RestartOffAsync(NotLoaded.Disabled);

        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await scene.RefusedAsync(HttpMethod.Get, "/integrations/arr"));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await scene.HookAsync(scene.Radarr, scene.Radarr.WebhookSecret));
        Assert.Equal(rows, await scene.RowsAsync());
    }

    private static async Task<IEnumerable<string>> DatesAsync(ArrOffScene scene) =>
        (await scene.Services.GetRequiredService<IManagerDateAdded>().GetByPathAsync(ContentKind.Movie, [scene.MovieFolder], Ct)).Keys;
}
