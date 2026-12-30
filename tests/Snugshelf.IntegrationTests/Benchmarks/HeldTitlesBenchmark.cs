using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Sync;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// The two holdings measurements of plan <c>2026-12-30-m8-arr-addon</c> (median of five runs, compared before and after the
/// cut): a sync of 5,000 Sonarr entries, first into an empty table and then unchanged, and a Discover page of 20 titles
/// that are all held among 5,000 holdings with a standard and a 4K target. No limit, both providers.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class HeldTitlesBenchmark(PostgresFixture postgres)
{
    private const int Entries = 5_000;
    private const int Seasons = 5;
    private const int PageSize = 20;
    private const int PagesPerRun = 100;
    private const int Runs = 5;
    private const int WarmUps = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void FreezeSyncs(IServiceCollection services)
    {
        services.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
        services.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
    }

    private static string Median(IReadOnlyCollection<double> times) =>
        $"median {Bench.Percentile(times, 50).ToString("F1", CultureInfo.InvariantCulture)} ms (min {times.Min().ToString("F1", CultureInfo.InvariantCulture)}, "
        + $"max {times.Max().ToString("F1", CultureInfo.InvariantCulture)})";

    private static JsonObject Series(int id) => new()
    {
        ["id"] = id, ["title"] = $"Show {id}", ["path"] = $"/tv/Show {id}", ["tvdbId"] = 300_000 + id, ["tmdbId"] = 90_000 + id, ["qualityProfileId"] = 4, ["monitored"] = true,
        ["seasons"] = new JsonArray([.. Enumerable.Range(1, Seasons).Select(n => (JsonNode)new JsonObject
        {
            ["seasonNumber"] = n, ["monitored"] = true,
            ["statistics"] = new JsonObject { ["episodeFileCount"] = 10, ["episodeCount"] = 10, ["totalEpisodeCount"] = 10 },
        })]),
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Holdings_sync_of_5000_entries(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var running = await ArrTestHost.StartAsync(kind, postgres, FreezeSyncs);
        var scenario = running.Arr.Scenarios["sonarr.test"] = new FakeArrScenario("none");
        for (var id = 1; id <= Entries; id++)
            scenario.Series.Add(Series(id));
        var sonarr = (await running.CreateInstanceAsync(ArrApp.Sonarr)).Instance.Id;
        await running.CreateTargetAsync(sonarr, ArrApp.Sonarr);
        var sync = running.Host.Services.GetRequiredService<HoldingsSync>();
        async Task<double> TimedAsync(int inserted)
        {
            var watch = Stopwatch.StartNew();
            var result = await sync.RunAsync(Ct);
            watch.Stop();
            Assert.Equal((inserted, 0, 0, 1), (result.Inserted, result.Updated, result.Deleted, result.InstancesSynced.Count));
            return watch.Elapsed.TotalMilliseconds;
        }

        var (first, unchanged) = (new List<double>(), new List<double>());
        running.Arr.Log.Clear();
        for (var run = -WarmUps; run < Runs; run++)
        {
            await using (var db = await running.ContextAsync())
                await db.ExternalHoldings.ExecuteDeleteAsync(Ct);
            var (intoEmpty, again) = (await TimedAsync(Entries), await TimedAsync(0));
            if (run < 0)
                continue;
            first.Add(intoEmpty);
            unchanged.Add(again);
        }

        Assert.Equal(Enumerable.Repeat("GET sonarr.test/api/v3/series", 2 * (WarmUps + Runs)), running.Arr.Log.Select(r => r.WithHost));
        await Bench.ReportAsync($"Holdings sync {kind}: {Entries} series, empty table {Median(first)}, unchanged {Median(unchanged)}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_page_whose_titles_are_all_held(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        var results = new JsonArray([.. Enumerable.Range(1, PageSize).Select(id => (JsonNode)new JsonObject { ["id"] = id, ["title"] = $"Movie {id}" })]);
        var web = new FakeWeb().Json("/3/movie/popular", new JsonObject { ["page"] = 1, ["total_pages"] = 1, ["results"] = results }.ToJsonString());
        var arr = new FakeArrHandler();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            s.UseArr(arr);
            s.Configure<RateLimitOptions>(o => o.Api.PermitLimit = 100_000);
            FreezeSyncs(s);
        });
        var radarr = (await host.ReadAsync<ArrCreatedData>(await host.SendAsync(HttpMethod.Post, "/integrations/arr",
            new { kind = "radarr", name = "radarr", baseUrl = "http://radarr.test", apiKey = FakeArrHandler.ApiKey }), HttpStatusCode.Created)).Instance.Id;
        foreach (var (name, is4K, profile) in new[] { ("HD", false, 6), ("4K", true, 9) })
        {
            var target = await host.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr}/targets",
                new { name, is4K, isDefault = true, qualityProfileId = profile, rootFolderPath = "/movies" });
            Assert.Equal(HttpStatusCode.Created, target.StatusCode);
        }
        await using (var db = await host.ContextAsync())
        {
            for (var id = 1; id <= Entries; id++)
                ArrRows.Holding(radarr, id, DiscoverKind.Movie, id.ToString(CultureInfo.InvariantCulture), null, id % 2 == 0 ? 9 : 6, null, DateTimeOffset.UtcNow).AddTo(db);
            await db.SaveChangesAsync(Ct);
        }
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        async Task<DiscoverView> PageAsync() =>
            await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=popular", userId: user));

        var page = await PageAsync();
        Assert.Equal(
            Enumerable.Range(1, PageSize).Select(id => id % 2 == 0 ? (QualityState.None, QualityState.Requested) : (QualityState.Requested, QualityState.None)),
            page.Items.Select(i => (i.Availability!.Standard.State, i.Availability.Uhd.State)));
        for (var n = 0; n < PagesPerRun; n++)
            await PageAsync();
        var times = new List<double>();
        for (var run = 0; run < Runs; run++)
        {
            var watch = Stopwatch.StartNew();
            for (var n = 0; n < PagesPerRun; n++)
                await PageAsync();
            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds / PagesPerRun);
        }
        await Bench.ReportAsync($"Discover page {kind}: {PageSize} held titles of {Entries} holdings, per page over {PagesPerRun} pages {Median(times)}");
    }
}
