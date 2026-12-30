using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// The bundled <c>snugshelf.arr</c> back after it was disabled or refused at a start: instances, requests and holdings are
/// back, its rules wait for the admin. Both providers.
/// </summary>
public sealed class ArrEnabledAgainTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Rules_stay_in_dry_run_until_armed_and_then_delete_through_radarr(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var files = scene.FilesOnDisk();
        await scene.RestartOffAsync(reason);

        await scene.RestartOnAsync();

        // The start finishes the duty; it is the only thing the start writes to *arr.
        Assert.Null(await seed.DutyAsync());
        Assert.Equal(["PUT radarr.test/api/v3/movie/32"], Writes(scene));
        Assert.False((bool)scene.Scenario.Movies.Single(m => (int)m!["id"]! == 32)!["monitored"]!);
        var rules = await seed.RulesAsync();
        Assert.All(seed.ArrRules, id => Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), rules[id]));
        scene.Arr.Log.Clear();
        scene.Clock.Advance(TimeSpan.FromHours(2));
        await scene.RunRuleAsync(seed.MoviesViaArr);
        Assert.Equal(files, scene.FilesOnDisk());
        Assert.Empty(Writes(scene));
        Assert.Equal(CleanupCandidateState.Failed, (await seed.CandidateAsync(seed.Begun)).State);

        foreach (var rule in seed.ArrRules)
            Assert.Equal((false, (string?)null), ((await seed.ArmAsync(rule)).DryRun, (await seed.RulesAsync())[rule].Reason));
        await scene.RunRuleAsync(seed.MoviesViaArr);

        var deleted = await seed.CandidateAsync(seed.Begun);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done), (deleted.State, deleted.Step));
        Assert.Equal(["DELETE radarr.test/api/v3/moviefile/311", "DELETE radarr.test/api/v3/moviefile/312", "PUT radarr.test/api/v3/movie/31"],
            Writes(scene).Order(StringComparer.Ordinal));
        Assert.Equal(files.Where(f => !f.Contains("Paper Lanterns", StringComparison.Ordinal)), scene.FilesOnDisk());
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Instances_requests_and_holdings_are_back_and_work(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        var instances = (await scene.GetAsync("/integrations/arr")).ToJsonString();
        var rows = await RowsWithoutDutyAsync(scene);
        await scene.RestartOffAsync(reason);

        await scene.RestartOnAsync();

        Assert.Equal(instances, (await scene.GetAsync("/integrations/arr")).ToJsonString());
        Assert.Equal(2, JsonNode.Parse(instances)!.AsArray().Count);
        Assert.Equal(rows, await RowsWithoutDutyAsync(scene));
        Assert.Equal((true, true, false, "requested"), await ArrRequestsOffTests.TitleAsync(scene, seed, "800032"));
        Assert.Equal((HttpStatusCode.OK, null), await scene.HookAsync(scene.Radarr, scene.Radarr.WebhookSecret));

        scene.Arr.Log.Clear();
        var approved = await scene.Host.ReadAsync<JsonObject>(await scene.Host.SendAsync(HttpMethod.Post, $"/requests/{seed.Pending}/approve",
            new { version = await seed.VersionAsync(seed.Pending) }));
        Assert.Equal("sent", (string)approved["status"]!);
        var retried = await scene.Host.ReadAsync<JsonObject>(await scene.Host.SendAsync(HttpMethod.Post, $"/requests/{seed.Failed}/retry"));
        Assert.Equal("sent", (string)retried["status"]!);
        var synced = await scene.Services.GetRequiredService<RequestSync>().RunAsync(Ct);
        Assert.Equal((1, 0), (synced.Resent, synced.InstancesFailed.Count));
        Assert.Equal(["603", "680", "550"], scene.Arr.Log.Where(r => r.Method == HttpMethod.Post && r.Path == "/api/v3/movie")
            .Select(r => JsonNode.Parse(r.Body!)!["tmdbId"]!.ToString()));
        var states = await seed.RequestStatesAsync();
        Assert.All(new[] { seed.Pending, seed.Failed, seed.Approved }, id => Assert.Equal(MediaRequestStatus.Sent, states[id]));
    }

    private static async Task<List<string>> RowsWithoutDutyAsync(ArrOffScene scene) =>
        [.. (await scene.RowsAsync()).Where(r => !r.StartsWith(nameof(ExternalPendingAction) + " ", StringComparison.Ordinal))];

    private static List<string> Writes(ArrOffScene scene) => [.. scene.Arr.Log.Where(r => r.Method != HttpMethod.Get).Select(r => $"{r.Method} {r.Host}{r.Path}")];
}
