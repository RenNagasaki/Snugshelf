using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>
/// Messwert ohne Grenze (Review <c>m4-web</c> N-13): Live-Vorschau <c>POST /cleanup/rules/{id}/preview</c> über 50.000 Filme
/// je Provider, gespeicherte Regel und zwei Entwürfe. Ergebnis in <c>web/src/cleanup/CLAUDE.md</c> › „Vorschau“.
/// <see cref="Preview_with_inArrMonitored_over_two_sonarr_instances"/> (D145): ownership and monitored state over two Sonarr
/// instances with 5,000 series each plus one shared series folder; asserts the *arr requests per preview. Result in
/// <c>docs/DEPLOYMENT.md</c> (B7).
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class CleanupPreviewBenchmark(PostgresFixture postgres)
{
    private const int Movies = 50_000;
    private const int Batch = 5_000;
    private const int Runs = 5;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Preview_over_50000_movies(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Movies, host.Folder("big"));
        var seed = Stopwatch.StartNew();
        for (var batch = 0; batch < Movies / Batch; batch++)
            await host.AddMoviesAsync(library.Id, Batch, addedDaysAgo: 100 + batch, prefix: $"Film {batch:D2}");
        seed.Stop();
        await host.AddUserAsync();
        await host.AddUserAsync();

        var rule = await host.CreateRuleAsync(new CleanupRuleInput(
            Name: "Bench", Scope: CleanupScope.Movie, Action: CleanupAction.NotifyOnly, LibraryIds: [library.Id], Conditions: And(AddedOver(30))));
        var drafts = new (string Name, CleanupRuleInput? Draft)[]
        {
            ("stored addedDaysAgo > 30 (all match)", null),
            ("draft sizeGb < 1 and addedDaysAgo > 104", new CleanupRuleInput(Conditions: And(
                Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Less, 1), AddedOver(104)), Version: rule.Version)),
            ("draft or(watchedBy allUsers, lastPlayedDaysAgo never)", new CleanupRuleInput(Conditions: And(Or(
                WatchedByAll(), new CleanupConditionNode(Field: CleanupConditionFields.LastPlayedDaysAgo, Op: CleanupConditionOps.Never))), Version: rule.Version)),
        };
        var lines = new List<string>();
        foreach (var (name, draft) in drafts)
        {
            await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview", draft));
            var times = new List<double>();
            CleanupPreview? preview = null;
            for (var n = 0; n < Runs; n++)
            {
                var watch = Stopwatch.StartNew();
                preview = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview", draft));
                watch.Stop();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            lines.Add($"{name}: p50 {Bench.Ms(Bench.Percentile(times, 50))}, max {Bench.Ms(times.Max())} ({preview!.Count} matches)");
        }
        await Bench.ReportAsync($"Cleanup preview {kind}: {Movies} movies seeded in {Bench.S(seed.Elapsed)}, 3 users; " + string.Join("; ", lines));
    }

    private const int SeriesPerInstance = 5_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Preview_with_inArrMonitored_over_two_sonarr_instances(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        var arr = new FakeArrHandler();
        await using var host = await ItemHost.StartAsync(kind, postgres,
            s => s.AddHttpClient(ArrApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => arr));
        var tv = host.Folder("tv");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, tv);
        var seed = Stopwatch.StartNew();
        // Sonarr: series A0..A4999, Sonarr 4K: B0..B4999 (odd ones not monitored), both hold one season of "Shared" in the same folder.
        foreach (var (name, prefix, tvdb, shared) in new[] { ("sonarr", "A", 100_000, 9_001), ("sonarr4k", "B", 200_000, 9_002) })
        {
            var scenario = new FakeArrScenario("none");
            for (var n = 0; n < SeriesPerInstance; n++)
                scenario.Series.Add(new JsonObject { ["id"] = n + 1, ["title"] = $"Show {prefix}{n}", ["path"] = $"/tv/Show {prefix}{n}", ["tvdbId"] = tvdb + n, ["monitored"] = n % 2 == 0 });
            scenario.Series.Add(new JsonObject { ["id"] = shared, ["title"] = "Shared", ["path"] = "/tv/Shared", ["tvdbId"] = 300_000, ["monitored"] = true });
            var season = name == "sonarr" ? 1 : 2;
            scenario.EpisodeFiles.Add(new JsonObject
            {
                ["id"] = shared * 10, ["seriesId"] = shared, ["seasonNumber"] = season, ["path"] = $"/tv/Shared/Season {season:D2}/Shared - S{season:D2}E01.mkv", ["size"] = 1_000,
            });
            arr.Scenarios[name + ".test"] = scenario;
            var created = await host.SendAsync(HttpMethod.Post, "/integrations/arr", new
            {
                kind = "sonarr", name, baseUrl = $"http://{name}.test", apiKey = FakeArrHandler.ApiKey, pathMappings = new[] { new { from = "/tv", to = tv } },
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }
        await SeedShowsAsync(host, library.Id, tv);
        seed.Stop();

        var rule = await host.CreateRuleAsync(new CleanupRuleInput(Name: "Bench arr", Scope: CleanupScope.Show, Action: CleanupAction.NotifyOnly, LibraryIds: [library.Id],
            Conditions: And(Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false))));
        arr.Log.Clear();
        var first = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview"));

        // One bulk call per instance (ownership and monitored state), episodefile only for the tie series.
        Assert.Equal(
            [
                ("GET sonarr.test/api/v3/episodefile?seriesId=9001", 1), ("GET sonarr.test/api/v3/series", 1),
                ("GET sonarr4k.test/api/v3/episodefile?seriesId=9002", 1), ("GET sonarr4k.test/api/v3/series", 1),
            ],
            arr.Log.Select(r => r.WithHost).GroupBy(r => r).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.Equal(SeriesPerInstance, first.Count);
        var times = new List<double>();
        for (var n = 0; n < Runs; n++)
        {
            var watch = Stopwatch.StartNew();
            await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview"));
            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        await Bench.ReportAsync($"Cleanup preview inArrMonitored {kind}: 2 Sonarr x {SeriesPerInstance} series + 1 shared folder, {2 * SeriesPerInstance + 1} shows seeded in {Bench.S(seed.Elapsed)}; "
            + $"p50 {Bench.Ms(Bench.Percentile(times, 50))}, max {Bench.Ms(times.Max())} ({first.Count} matches), *arr requests per preview {arr.Log.Count / (Runs + 1)}");
    }

    /// <summary>One show per series with one season and one episode file, plus "Shared" with season 1 (Sonarr) and 2 (Sonarr 4K).</summary>
    private static async Task SeedShowsAsync(ItemHost host, Guid libraryId, string tv)
    {
        var now = DateTimeOffset.UtcNow;
        Item NewItem(ItemKind kind, string title, Guid? parent = null, int? index = null) => new()
        {
            LibraryId = libraryId, ParentId = parent, Kind = kind, Title = title, SortTitle = title, IndexNumber = index, AddedAt = now, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = now, UpdatedAt = now,
        };
        var shows = new List<(string Folder, string Tvdb, int[] Seasons)>();
        foreach (var (prefix, tvdb) in new[] { ("A", 100_000), ("B", 200_000) })
        {
            for (var n = 0; n < SeriesPerInstance; n++)
                shows.Add(($"Show {prefix}{n}", (tvdb + n).ToString(System.Globalization.CultureInfo.InvariantCulture), [1]));
        }
        shows.Add(("Shared", "300000", [1, 2]));
        foreach (var chunk in shows.Chunk(1_000))
        {
            await using var db = await host.ContextAsync();
            foreach (var (folder, tvdb, seasons) in chunk)
            {
                var show = NewItem(VideoKinds.Show, folder);
                db.AddRange(show, new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = tvdb });
                foreach (var number in seasons)
                {
                    var season = NewItem(VideoKinds.Season, $"Season {number}", show.Id, number);
                    var episode = NewItem(VideoKinds.Episode, "Episode 1", season.Id, 1);
                    var version = new MediaVersion { ItemId = episode.Id };
                    var path = Path.Combine(tv, folder, $"Season {number:D2}", $"{folder} - S{number:D2}E01.mkv");
                    db.AddRange(season, episode, version, new MediaFile { MediaVersionId = version.Id, Path = path, Size = 1_000, MTime = now });
                }
            }
            await db.SaveChangesAsync(Ct);
        }
    }
}
