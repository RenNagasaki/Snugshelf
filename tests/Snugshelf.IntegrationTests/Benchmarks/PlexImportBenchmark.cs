using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// The import measurement of plan <c>2026-12-30-m8-plex-addon</c>, compared before and after the cut: one admin run over
/// 40,000 Plex items (13,000 movies, 27,000 episodes of 300 shows, all matched), every second one played once by the owner.
/// An unmeasured first run takes over <c>AddedAt</c> and warms up. Before each measured run the imported history is deleted,
/// so every run writes the same 20,000 plays, states and records. "Source" is the time between the phases <c>read</c> and
/// <c>match</c>, the only part that asks Plex for items and states. No limit, both providers.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class PlexImportBenchmark(PostgresFixture postgres)
{
    private const int Movies = 13_000;
    private const int Shows = 300;
    private const int Seasons = 10;
    private const int EpisodesPerSeason = 9;
    private const int Episodes = Shows * Seasons * EpisodesPerSeason;
    private const int Items = Movies + Episodes;
    private const int Plays = Items / 2;
    private const int Runs = 5;
    private const int FirstEpisodeKey = 1_000_000;
    private const int FirstShowKey = 2_000_000;
    private const long FirstPlayedAt = 1_735_689_600;
    private const long AddedAt = 1_700_000_000;
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A Plex list of prepared entries; each page is built once, by the unmeasured first run.</summary>
    private sealed class PreparedList(IReadOnlyList<string> entries)
    {
        private readonly ConcurrentDictionary<(int Start, int Size), string> _pages = new();

        public PlexResponse Page(PlexRequest request) =>
            new(HttpStatusCode.OK, _pages.GetOrAdd((request.Start ?? 0, request.Size ?? entries.Count), Build), Paged: true);

        private string Build((int Start, int Size) page)
        {
            var slice = entries.Skip(page.Start).Take(page.Size).ToList();
            return $$$"""{"MediaContainer":{"size":{{{slice.Count}}},"totalSize":{{{entries.Count}}},"offset":{{{page.Start}}},"Metadata":[{{{string.Join(',', slice)}}}]}}""";
        }
    }

    private sealed record Measured(TimeSpan Total, TimeSpan Source, int Requests);

    private static bool IsPlayed(int item) => item % 2 == 0;

    private static long PlayedAt(int item) => FirstPlayedAt + (item * 60L);

    private static JsonObject Entry(int item, int ratingKey, string type, string title, string tmdb, string file)
    {
        var entry = new JsonObject
        {
            ["ratingKey"] = ratingKey.ToString(CultureInfo.InvariantCulture), ["key"] = $"/library/metadata/{ratingKey}", ["type"] = type,
            ["title"] = title, ["year"] = 2000, ["addedAt"] = AddedAt, ["duration"] = 6_455_872, ["guid"] = $"plex://{type}/{ratingKey}",
            ["Guid"] = new JsonArray(new JsonObject { ["id"] = $"imdb://tt{ratingKey}" }, new JsonObject { ["id"] = "tmdb://" + tmdb }, new JsonObject { ["id"] = $"tvdb://{ratingKey}" }),
            ["Media"] = new JsonArray(new JsonObject
            {
                ["id"] = ratingKey, ["Part"] = new JsonArray(new JsonObject { ["id"] = ratingKey, ["file"] = file, ["size"] = 3_037_237_584 }),
            }),
        };
        if (IsPlayed(item))
        {
            entry["viewCount"] = 1;
            entry["lastViewedAt"] = PlayedAt(item);
        }
        return entry;
    }

    private static string Play(int item, int ratingKey, string type, string section) => new JsonObject
    {
        ["historyKey"] = $"/status/sessions/history/{item + 1}", ["key"] = $"/library/metadata/{ratingKey}",
        ["ratingKey"] = ratingKey.ToString(CultureInfo.InvariantCulture), ["librarySectionID"] = section, ["title"] = $"{type} {ratingKey}", ["type"] = type,
        ["viewedAt"] = PlayedAt(item), ["accountID"] = 1, ["deviceID"] = 4,
    }.ToJsonString();

    /// <summary>The titles of <see cref="SeedAsync"/> as Plex lists them: movies match by id, episodes by show id and numbers.</summary>
    private static PlexScenario Scenario()
    {
        var (movies, episodes, plays) = (new List<string>(Movies), new List<string>(Episodes), new List<string>(Plays));
        for (var m = 0; m < Movies; m++)
        {
            movies.Add(Entry(m, m + 1, "movie", $"Movie {m}", $"m{m}", $"/data/movies/Movie {m} (2000)/Movie {m} (2000).mkv").ToJsonString());
            if (IsPlayed(m))
                plays.Add(Play(m, m + 1, "movie", "1"));
        }
        for (var n = 0; n < Episodes; n++)
        {
            var (show, season, episode) = (n / (Seasons * EpisodesPerSeason), (n / EpisodesPerSeason % Seasons) + 1, (n % EpisodesPerSeason) + 1);
            var entry = Entry(Movies + n, FirstEpisodeKey + n, "episode", $"E{episode}", $"{show}-{season}-{episode}",
                $"/data/tv/Show {show} (2000)/Season {season:00}/Show {show} - S{season:00}E{episode:00}.mkv");
            entry["index"] = episode;
            entry["parentIndex"] = season;
            entry["grandparentRatingKey"] = (FirstShowKey + show).ToString(CultureInfo.InvariantCulture);
            entry["grandparentTitle"] = $"Show {show}";
            episodes.Add(entry.ToJsonString());
            if (IsPlayed(Movies + n))
                plays.Add(Play(Movies + n, FirstEpisodeKey + n, "episode", "2"));
        }
        var showBodies = Enumerable.Range(0, Shows).ToDictionary(
            s => $"library/metadata/{FirstShowKey + s}",
            s => new PlexResponse(HttpStatusCode.OK,
                $$$"""{"MediaContainer":{"size":1,"Metadata":[{"ratingKey":"{{{FirstShowKey + s}}}","type":"show","title":"Show {{{s}}}","guid":"plex://show/{{{FirstShowKey + s}}}","Guid":[{"id":"tmdb://{{{s}}}"}]}]}}"""),
            StringComparer.Ordinal);

        var lists = new Dictionary<string, PreparedList>(StringComparer.Ordinal)
        {
            ["library/sections/1/all"] = new(movies),
            ["library/sections/2/allLeaves"] = new(episodes),
            ["status/sessions/history/all"] = new(plays),
        };
        var scenario = new PlexScenario();
        scenario.Server.On(r => r.Host != PlexFakeServer.Url.Host || r.Token != PlexScenario.OwnerToken ? null
            : lists.TryGetValue(r.Path, out var list) ? list.Page(r)
            : showBodies.GetValueOrDefault(r.Path));
        return scenario;
    }

    private static async Task SeedAsync(ItemHost host, ImportSourceView source)
    {
        var movies = source.Libraries.Single(l => l.SourceLibraryKey == "1").LibraryId;
        var shows = source.Libraries.Single(l => l.SourceLibraryKey == "2").LibraryId;
        Guid moviesFolder, showsFolder;
        await using (var db = await host.ContextAsync())
        {
            moviesFolder = await db.LibraryFolders.Where(f => f.LibraryId == movies).Select(f => f.Id).SingleAsync(Ct);
            showsFolder = await db.LibraryFolders.Where(f => f.LibraryId == shows).Select(f => f.Id).SingleAsync(Ct);
        }
        await BenchItems.SeedShowsAsync(host.ContextAsync, shows, showsFolder, Shows, null, Ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var chunk in Enumerable.Range(0, Movies).Chunk(500))
        {
            await using var db = await host.ContextAsync();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            foreach (var m in chunk)
            {
                var item = new Item
                {
                    LibraryId = movies, Kind = VideoKinds.Movie, Title = $"Movie {m}", SortTitle = $"movie {m}", AddedAt = now, CreatedAt = now, UpdatedAt = now,
                };
                var version = new MediaVersion { ItemId = item.Id };
                db.AddRange(item, version,
                    new MediaFile { MediaVersionId = version.Id, LibraryFolderId = moviesFolder, Path = $"/big/{movies:N}/{m}.mkv", MTime = now, Size = 1 },
                    new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = $"m{m}" });
            }
            await db.SaveChangesAsync(Ct);
        }
    }

    /// <summary>The state before every measured run: library and <c>AddedAt</c> as the first run left them, no imported history.</summary>
    private static async Task ResetAsync(ItemHost host, DatabaseKind kind)
    {
        await using var db = await host.ContextAsync();
        await db.PlayEvents.ExecuteDeleteAsync(Ct);
        await db.UserItemStates.ExecuteDeleteAsync(Ct);
        await db.ImportRecords.ExecuteDeleteAsync(Ct);
        await db.ImportSourceItemKeys.ExecuteDeleteAsync(Ct);
        await db.ImportSourceItems.ExecuteDeleteAsync(Ct);
        await db.ImportRuns.ExecuteDeleteAsync(Ct);
        // Autovacuum refreshes the statistics at a random time, which would change plans between two runs.
        if (kind == DatabaseKind.Postgres)
            await db.Database.ExecuteSqlRawAsync("VACUUM ANALYZE", Ct);
    }

    private static async Task WaitForQuietAsync(ItemHost host)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            await using var db = await host.ContextAsync();
            if (!await db.Jobs.AnyAsync(j => j.State == JobState.Queued || j.State == JobState.Running, Ct))
                return;
            Assert.True(deadline.Elapsed < Deadline, "Jobs did not become idle.");
            await Task.Delay(100, Ct);
        }
    }

    private static async Task<(Measured Times, ImportRunView Run)> RunAsync(ItemHost host, PlexFakeServer server, Guid sourceId)
    {
        server.Requests.Clear();
        Bench.ManagedBytes();
        var phases = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ImportProgressEvent>(e =>
        {
            phases.TryAdd(e.Phase, Stopwatch.GetTimestamp());
            if (e.Phase is ImportProgressPhases.Done or ImportProgressPhases.Failed)
                ended.TrySetResult();
        });
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs", new ImportRunCreate(sourceId, DryRun: false)),
            HttpStatusCode.Accepted);
        await ended.Task.WaitAsync(Deadline, Ct);
        await host.WaitForJobAsync(Guid.Parse((string)accepted["jobId"]!));

        var runs = await host.ReadAsync<List<ImportRunView>>(await host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={sourceId}"));
        var run = await host.ReadAsync<ImportRunView>(await host.SendAsync(HttpMethod.Get, $"/import/runs/{Assert.Single(runs).Id}"));
        return (new Measured(
            Stopwatch.GetElapsedTime(phases[ImportProgressPhases.Waiting], phases[ImportProgressPhases.Done]),
            Stopwatch.GetElapsedTime(phases[ImportProgressPhases.Read], phases[ImportProgressPhases.Match]),
            server.Requests.Count), run);
    }

    private static async Task AssertImportedAsync(ItemHost host, ImportRunView run)
    {
        var report = run.Report!;
        Assert.Equal([(Movies, 0L, 0L), (Episodes, 0L, 0L)],
            report.Libraries.OrderBy(l => l.SourceLibraryKey, StringComparer.Ordinal).Select(l => ((int)l.Items, l.Unmatched, l.Conflicts)));
        var user = Assert.Single(report.Users);
        Assert.Equal((Plays, Plays, 0L, 0L), ((int)user.Imported, (int)user.Plays, user.Unchanged, user.ParkedPlays));
        await using var db = await host.ContextAsync();
        Assert.Equal(Plays, await db.PlayEvents.CountAsync(e => e.UserId == host.AdminId && e.ItemId != null, Ct));
        Assert.Equal(Plays, await db.UserItemStates.CountAsync(s => s.UserId == host.AdminId && s.Watched && s.PlayCount == 1, Ct));
        Assert.Equal(Items, await db.Items.CountAsync(i => i.AddedAt == DateTimeOffset.FromUnixTimeSeconds(AddedAt), Ct));
    }

    private static string Values(IEnumerable<TimeSpan> times)
    {
        var ms = times.Select(t => t.TotalMilliseconds).ToList();
        return $"median {Bench.Ms(Bench.Percentile(ms, 50))} (min {Bench.Ms(ms.Min())}, max {Bench.Ms(ms.Max())}; {string.Join(", ", ms.Select(Bench.Ms))})";
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Import_run_of_40000_items_and_20000_plays(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        var scenario = Scenario();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;
        await SeedAsync(host, source);
        await WaitForQuietAsync(host);

        var (first, firstRun) = await RunAsync(host, scenario.Server, source.Id);
        await AssertImportedAsync(host, firstRun);
        var measured = new List<Measured>();
        for (var n = 0; n < Runs; n++)
        {
            await WaitForQuietAsync(host);
            await ResetAsync(host, kind);
            var (times, run) = await RunAsync(host, scenario.Server, source.Id);
            await AssertImportedAsync(host, run);
            measured.Add(times);
        }

        await Bench.ReportAsync($"Plex import {kind}: {Items} items, {Plays} plays, {string.Join("/", measured.Select(m => m.Requests).Distinct())} requests; "
            + $"run {Values(measured.Select(m => m.Total))}; source {Values(measured.Select(m => m.Source))}; "
            + $"first run {Bench.S(first.Total)}, source {Bench.S(first.Source)}");
    }
}
