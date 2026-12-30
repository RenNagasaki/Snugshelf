using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Home;

/// <summary>
/// The Stoebern tab lists of the library tabs (D155): TMDB on_the_air and airing_today (with <c>Server:TimeZone</c>), the
/// anime current season from a recorded AniList answer through the Fribb mapping and the TMDB search, and the library
/// setting "Anime". Both providers.
/// </summary>
public sealed class LibraryBrowseTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ShowsPage = """
        {"page": 1, "total_pages": 1, "results": [{"id": 1399, "name": "Thrones", "first_air_date": "2011-04-17", "poster_path": "/got.jpg"}]}
        """;

    private const string TodayPage = """
        {"page": 1, "total_pages": 1, "results": [{"id": 4614, "name": "NCIS", "first_air_date": "2003-09-23"}]}
        """;

    /// <summary>AniList ids 1 and 7 map to the same show, 2 to a movie array, 3 is found by its English title, 4 by nothing, 8 is music.</summary>
    private const string Season = """
        {"data": {"Page": {"pageInfo": {"hasNextPage": false}, "media": [
          {"id": 1, "format": "TV", "title": {"english": "Mapped Show", "romaji": "Mappu"}, "startDate": {"year": 2026}, "seasonYear": 2027},
          {"id": 2, "format": "MOVIE", "title": {"english": null, "romaji": "Eiga"}, "startDate": {"year": 2027}},
          {"id": 3, "format": "TV", "title": {"english": "Found Show", "romaji": "Mitsuketa"}, "startDate": {"year": 2027}},
          {"id": 4, "format": "TV", "title": {"english": "Nowhere", "romaji": "Doko"}, "startDate": {"year": 2027}},
          {"id": 7, "format": "TV_SHORT", "title": {"english": "Mapped Show Shorts", "romaji": null}, "startDate": {"year": 2027}},
          {"id": 8, "format": "MUSIC", "title": {"english": "Song", "romaji": null}, "startDate": {"year": 2027}}
        ]}}}
        """;

    private const string MappingPath = "/Fribb/anime-lists/master/anime-list-full.json";

    private const string Mapping = """
        [{"anilist_id": 1, "themoviedb_id": {"tv": 1001}}, {"anilist_id": 2, "themoviedb_id": {"movie": [2001, 2002]}},
         {"anilist_id": 7, "themoviedb_id": {"tv": 1001}}, {"anilist_id": 9, "type": "TV"}]
        """;

    private static async Task<List<string>> TitlesAsync(ItemHost host, string query) =>
        [.. (await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?" + query))).Items.Select(i => i.Title)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task On_the_air_and_airing_today_ask_their_tmdb_lists_with_the_server_time_zone(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/tv/on_the_air", ShowsPage).Json("/3/tv/airing_today", TodayPage);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var settings = host.Host.Services.GetRequiredService<SnugshelfSettings>();
        settings.Server.TimeZone = "Europe/Berlin";

        Assert.Equal(["Thrones"], await TitlesAsync(host, "category=shows&list=onTheAir"));
        Assert.Equal(["NCIS"], await TitlesAsync(host, "category=shows&list=airingToday"));
        Assert.Contains(web.Requests, r => r.StartsWith("/3/tv/airing_today?timezone=Europe%2FBerlin&", StringComparison.Ordinal));

        settings.Server.TimeZone = "America/New_York";
        Assert.Equal(["NCIS"], await TitlesAsync(host, "category=shows&list=airingToday"));
        Assert.Contains(web.Requests, r => r.StartsWith("/3/tv/airing_today?timezone=America%2FNew_York&", StringComparison.Ordinal));

        var calls = web.Calls;
        Assert.Empty(await TitlesAsync(host, "category=movies&list=onTheAir"));
        Assert.Empty(await TitlesAsync(host, "category=movies&list=airingToday"));
        Assert.Empty(await TitlesAsync(host, "category=movies&list=currentSeason"));
        Assert.Equal(calls, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Anime_on_the_air_and_airing_today_filter_discover_tv_to_anime_in_the_server_time_zone(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .JsonFor("/3/discover/tv", "timezone=Europe/Berlin", TodayPage)
            .JsonFor("/3/discover/tv", "timezone=Asia/Tokyo", ShowsPage)
            .Json("/3/discover/tv", ShowsPage);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var settings = host.Host.Services.GetRequiredService<SnugshelfSettings>();
        settings.Server.TimeZone = "Europe/Berlin";

        Assert.Equal(["Thrones"], await TitlesAsync(host, "category=anime&kind=show&list=onTheAir"));
        var onTheAir = Assert.Single(web.Requests);
        Assert.StartsWith("/3/discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=", onTheAir, StringComparison.Ordinal);
        Assert.DoesNotContain("timezone=", onTheAir, StringComparison.Ordinal);

        Assert.Equal(["NCIS"], await TitlesAsync(host, "category=anime&kind=show&list=airingToday"));
        var today = web.Requests[^1];
        Assert.StartsWith("/3/discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=", today, StringComparison.Ordinal);
        Assert.Contains("&timezone=Europe%2FBerlin&", today, StringComparison.Ordinal);
        Assert.Equal(["NCIS"], await TitlesAsync(host, "category=anime&kind=show&list=airingToday"));
        Assert.Equal(2, web.Calls);

        // Another zone is another "today": the cached Berlin page must not answer it.
        settings.Server.TimeZone = "Asia/Tokyo";
        Assert.Equal(["Thrones"], await TitlesAsync(host, "category=anime&kind=show&list=airingToday"));
        Assert.Contains("&timezone=Asia%2FTokyo&", web.Requests[^1], StringComparison.Ordinal);

        var calls = web.Calls;
        Assert.Empty(await TitlesAsync(host, "category=anime&kind=movie&list=onTheAir"));
        Assert.Empty(await TitlesAsync(host, "category=anime&kind=movie&list=airingToday"));
        Assert.Equal(calls, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_current_season_maps_through_fribb_then_searches_and_drops_the_rest(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/tv/1001", """{"id": 1001, "name": "Mapped Show", "first_air_date": "2026-10-01", "poster_path": "/m.jpg"}""")
            .Json("/3/movie/2001", """{"id": 2001, "title": "Mapped Movie", "release_date": "2027-02-01"}""")
            .JsonFor("/3/search/tv", "query=Found Show", """{"results": [{"id": 3002, "name": "Found Show", "first_air_date": "2026-01-01"}, {"id": 3001, "name": "Found Show", "first_air_date": "2027-01-08"}]}""");
        var anilist = new FakeWeb().Json("/", Season);
        await using var host = await ItemHost.StartAsync(kind, postgres,
            s => FakeProviders.Use(s, web, aniList: anilist, animeMapping: new FakeWeb().Json(MappingPath, Mapping)));
        await FakeProviders.RunAnimeMappingAsync(host);

        Assert.Equal(["Mapped Show", "Found Show"], await TitlesAsync(host, "category=anime&list=currentSeason&kind=show"));
        Assert.Equal(["Mapped Movie"], await TitlesAsync(host, "category=anime&list=currentSeason&kind=movie"));
        var page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=anime&list=currentSeason&kind=show"));
        Assert.Equal(["1001", "3001"], page.Items.Select(i => i.CatalogueId.Key));
        Assert.Equal((1, 1), (page.Page, page.TotalPages));
        // Cached for six hours: the second and third list asked AniList no more.
        Assert.Equal(1, anilist.Calls);
        Assert.DoesNotContain(web.Requests, r => r.Contains("Song", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task AniList_refusing_with_429_gives_503_and_no_second_call_while_it_waits(DatabaseKind kind)
    {
        var web = new FakeWeb();
        var anilist = new RateLimitedAniList();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, aniList: anilist));

        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var response = await host.SendAsync(HttpMethod.Get, "/discover?category=anime&list=currentSeason");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(response));
        }
        Assert.Equal(1, anilist.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_anime_switch_is_stored_for_movies_and_shows_and_refused_elsewhere(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shows = await host.CreateLibraryAsync("Anime", ItemHost.Shows, host.Folder("anime"), new { Anime = true });
        Assert.True(shows.Settings["Anime"]!.GetValue<bool>());

        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var updated = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{movies.Id}",
            new { name = "Movies", folders = new[] { host.Folder("movies") }, settings = new { anime = true } }));
        Assert.True(updated.Settings["Anime"]!.GetValue<bool>());
        var read = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Get, $"/libraries/{movies.Id}"));
        Assert.True(read.Settings["Anime"]!.GetValue<bool>());
        await using (var db = await host.ContextAsync())
        {
            var stored = await db.Libraries.Where(l => l.Id == movies.Id).Select(l => l.Settings).SingleAsync(Ct);
            Assert.Equal(JsonValueKind.True, JsonDocument.Parse(stored!).RootElement.GetProperty("Anime").ValueKind);
        }

        foreach (var (type, settings) in new (string, object)[] { (ItemHost.Movies, new { Anime = "yes" }), (ItemHost.Shows, new { Anime = 1 }), ("clips", new { Anime = true }) })
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/libraries",
                new { name = $"Bad {type}", type, folders = new[] { host.Folder("bad-" + type + Guid.NewGuid().ToString("N")) }, settings });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("item.setting_invalid", await ItemHost.CodeAsync(response));
        }
    }

    private sealed class RateLimitedAniList : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("""{"errors":[{"message":"Too Many Requests."}]}""") };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            response.Headers.Add("X-RateLimit-Remaining", "0");
            return Task.FromResult(response);
        }
    }
}
