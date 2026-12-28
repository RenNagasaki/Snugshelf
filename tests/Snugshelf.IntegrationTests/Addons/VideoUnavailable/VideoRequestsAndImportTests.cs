using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// ADDONS.md 9.2, what does not depend on the bundled <c>snugshelf.video</c> while it is disabled: Discover and requests
/// through the built-in TMDB and *arr, and an import run of a source that is still there. Both providers.
/// </summary>
public sealed class VideoRequestsAndImportTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset PlayedAt = new(2026, 11, 20, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeWeb Tmdb() => new FakeWeb()
        .Json("/3/trending/movie/week", """
            {"page": 1, "total_pages": 1, "results": [
              {"id": 550, "title": "Fight Club", "release_date": "1999-10-15"}, {"id": 603, "title": "The Matrix", "release_date": "1999-03-31"}]}
            """)
        .Json("/3/movie/603", """{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "original_language": "en", "genres": [{"id": 28}]}""")
        .Json("/3/movie/550", """{"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "original_language": "en", "genres": [{"id": 18}]}""");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_wishes_and_requests_work_and_a_title_on_the_hidden_shelf_counts_as_not_there(DatabaseKind kind)
    {
        var first = await VideoSwitch.StartAsync(kind, postgres, s => FakeProviders.Use(s, Tmdb()));
        var library = await first.CreateLibraryAsync("Movies", VideoTypeNames.Movies, first.Folder("movies"));
        var movie = await first.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(first.Folder("movies"), "m.mkv"));
        await using (var db = await first.ContextAsync())
        {
            db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "603" });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal([("Fight Club", null), ("The Matrix", movie.Id)],
            Titles(await first.ReadAsync<DiscoverView>(await first.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending"))));
        await first.SetVideoAsync(false);
        await first.StopAsync();

        await using var arr = await ArrTestHost.StartOnAsync(first.Db, s => FakeProviders.Use(s, Tmdb()), ownsDatabase: true);
        arr.Arr.Scenarios.GetOrAdd("radarr.test", _ => new FakeArrScenario("requests"));
        var radarr = (await arr.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test")).Instance.Id;
        Assert.Equal(HttpStatusCode.Created, (await arr.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr}/targets",
            new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", searchOnAdd = true })).StatusCode);

        Assert.Equal([("Fight Club", (Guid?)null), ("The Matrix", null)],
            Titles(await arr.ReadAsync<DiscoverView>(await arr.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending"), HttpStatusCode.OK)));
        var title = await arr.ReadAsync<DiscoverTitleView>(await arr.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:550"), HttpStatusCode.OK);
        Assert.Equal(("Fight Club", (int?)1999, true), (title.Title, title.Year, title.Requestable));
        using (var wish = await arr.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:603" }))
            Assert.True(wish.IsSuccessStatusCode, await wish.Content.ReadAsStringAsync(Ct));
        var wishes = await arr.ReadAsync<List<DiscoverEntry>>(await arr.SendAsync(HttpMethod.Get, "/discover/watchlist"), HttpStatusCode.OK);
        Assert.Equal([("The Matrix", (Guid?)null, true)], wishes.Select(w => (w.Title, w.ItemId, w.Watchlist)));

        var request = await arr.ReadAsync<RequestView>(
            await arr.SendAsync(HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:550", is4K = false }), HttpStatusCode.OK);
        Assert.Equal((MediaRequestStatus.Sent, "Fight Club", (string?)"HD"), (request.Status, request.Title, request.TargetName));
    }

    private static List<(string Title, Guid? Item)> Titles(DiscoverView view) => [.. view.Items.Select(i => (i.Title, i.ItemId))];

    /// <summary>
    /// The first run matches "Pocket Guide"; while the addon is disabled the source gains a play of "Quiet Harbour", which
    /// lies on the shelf by then but was never matched.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_run_succeeds_without_the_types_leaves_new_items_unmatched_and_matches_them_once_back(DatabaseKind kind)
    {
        var first = await VideoSwitch.StartAsync(kind, postgres, null, AddonFixture.Full);
        var folder = first.Folder("movies");
        var library = await first.CreateLibraryAsync("Movies", VideoTypeNames.Movies, folder);
        await using (var db = await first.ContextAsync())
            await db.LibraryFolders.ExecuteUpdateAsync(u => u.SetProperty(f => f.InitialScanCompletedAt, PlayedAt), Ct);
        var pocketGuide = await first.AddItemAsync(library.Id, VideoKinds.Movie, "Pocket Guide",
            file: Path.Combine(folder, "Pocket Guide (2010)", "Pocket Guide (2010).mkv"));
        var user = await first.AddUserAsync();
        var source = (await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = "org.example.full:fullimport",
            name = "Full",
            url = "http://full.example.org",
            token = "secret",
            pathMappings = new[] { new { from = "/fullimport/movies", to = folder } },
            libraries = new[] { new { sourceLibraryKey = "1", libraryId = library.Id } },
            parallelMode = true,
        }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        await first.ReadAsync<JsonArray>(await first.SendAsync(HttpMethod.Put, $"/import/sources/{source}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)user } } }));
        await StatesAsync(first, State("1:pocket-guide", "play-1"));
        var (matched, missing) = await RunAsync(first, source);
        Assert.Equal((1L, "1:lost-reel,1:quiet-harbour"), (matched, missing));

        var disabled = await first.RestartWithVideoAsync(false);
        var quietHarbour = await disabled.AddItemAsync(library.Id, VideoKinds.Movie, "Quiet Harbour",
            file: Path.Combine(folder, "Quiet Harbour (2004)", "Quiet Harbour (2004).mkv"));
        await StatesAsync(disabled, State("1:pocket-guide", "play-1"), State("1:quiet-harbour", "play-2"));
        (matched, missing) = await RunAsync(disabled, source);
        Assert.Equal((1L, "1:lost-reel,1:quiet-harbour"), (matched, missing));
        Assert.Equal([(pocketGuide.Id, 1)], await PlaysAsync(disabled, user));

        await using var back = await disabled.RestartWithVideoAsync(true);
        await StatesAsync(back, State("1:pocket-guide", "play-1"), State("1:quiet-harbour", "play-2"));
        (matched, missing) = await RunAsync(back, source);
        Assert.Equal((2L, "1:lost-reel"), (matched, missing));
        Assert.Equal(new[] { (pocketGuide.Id, 1), (quietHarbour.Id, 1) }.OrderBy(p => p.Item1), await PlaysAsync(back, user));
    }

    private static object State(string item, string play) => new
    {
        sourceItemKey = item,
        watched = true,
        watchedAt = PlayedAt,
        playCount = 1,
        lastPlayedAt = PlayedAt,
        positionTicks = 0,
        rating = (int?)null,
        plays = new[] { new { sourceKey = play, playedAt = PlayedAt } },
    };

    private static async Task StatesAsync(ItemHost host, params object[] states)
    {
        using var stored = await host.FullAsync(HttpMethod.Put, "import/states", new { accounts = new Dictionary<string, object[]> { ["owner"] = states } });
        Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
    }

    /// <summary>A run by hand that has to succeed: the number of matched items and the source items reported as <c>noMatch</c>.</summary>
    private static async Task<(long Matched, string Unmatched)> RunAsync(ItemHost host, Guid source)
    {
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = source, dryRun = false, watchlist = false }), HttpStatusCode.Accepted);
        var job = accepted["jobId"]!.GetValue<Guid>();
        await host.WaitForJobAsync(job);
        var listed = (await host.JsonAsync($"/import/runs?importSourceId={source}")).AsArray().Single(r => r!["jobId"]?.GetValue<Guid>() == job)!;
        var run = await host.JsonAsync($"/import/runs/{listed["id"]!.GetValue<Guid>()}");
        Assert.Equal("succeeded", (string)run["status"]!);
        var library = Assert.Single(run["report"]!["libraries"]!.AsArray())!;
        var unmatched = run["report"]!["unmatchedItems"]!.AsArray();
        Assert.All(unmatched, u => Assert.Equal("noMatch", (string)u!["reason"]!));
        return ((long)library["items"]! - (long)library["unmatched"]! - (long)library["conflicts"]!,
            string.Join(',', unmatched.Select(u => (string)u!["sourceItemKey"]!).Order(StringComparer.Ordinal)));
    }

    private static async Task<List<(Guid Item, int Plays)>> PlaysAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        var events = await db.PlayEvents.AsNoTracking().Where(p => p.UserId == user && p.ItemId != null).Select(p => p.ItemId!.Value).ToListAsync(Ct);
        return [.. events.CountBy(i => i).Select(c => (c.Key, c.Value)).OrderBy(p => p.Key)];
    }
}
