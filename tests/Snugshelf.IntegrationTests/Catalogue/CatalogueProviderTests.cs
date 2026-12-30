using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Catalogue;

/// <summary>
/// Catalogue providers through the registry (D169 (5), (6), (10)): the bundled TMDB catalogue and the fixture addon's
/// primitive-only <c>bookdb</c> answer Discover lists, titles, details, wishes, person titles, similar titles and the
/// Discover and Stoebern views; without any active provider the ADDONS.md 9.2 row applies, and a provider that is not
/// active answers 404. Both providers.
/// </summary>
public sealed class CatalogueProviderTests(PostgresFixture postgres)
{
    private const string Books = "org.example.books";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeWeb Tmdb() => new FakeWeb()
        .Json("/3/trending/movie/week", """
            {"page": 1, "total_pages": 1, "results": [
              {"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg"}]}
            """);

    /// <summary>Every TMDB list in the order of the views, with the triple its old URLs carry.</summary>
    private static readonly (string Key, string Category, string List, string Kind)[] TmdbLists =
    [
        ("movies.trending.movie", "movies", "trending", "movie"),
        ("movies.popular.movie", "movies", "popular", "movie"),
        ("movies.top-rated.movie", "movies", "topRated", "movie"),
        ("movies.now-playing.movie", "movies", "nowPlaying", "movie"),
        ("movies.upcoming.movie", "movies", "upcoming", "movie"),
        ("shows.trending.series", "shows", "trending", "show"),
        ("shows.popular.series", "shows", "popular", "show"),
        ("shows.top-rated.series", "shows", "topRated", "show"),
        ("shows.now-playing.series", "shows", "nowPlaying", "show"),
        ("shows.on-the-air.series", "shows", "onTheAir", "show"),
        ("shows.airing-today.series", "shows", "airingToday", "show"),
        ("shows.upcoming.series", "shows", "upcoming", "show"),
        ("anime.trending.series", "anime", "trending", "show"),
        ("anime.popular.series", "anime", "popular", "show"),
        ("anime.top-rated.series", "anime", "topRated", "show"),
        ("anime.now-playing.series", "anime", "nowPlaying", "show"),
        ("anime.on-the-air.series", "anime", "onTheAir", "show"),
        ("anime.airing-today.series", "anime", "airingToday", "show"),
        ("anime.upcoming.series", "anime", "upcoming", "show"),
        ("anime.current-season.series", "anime", "currentSeason", "show"),
        ("anime.trending.movie", "anime", "trending", "movie"),
        ("anime.popular.movie", "anime", "popular", "movie"),
        ("anime.top-rated.movie", "anime", "topRated", "movie"),
        ("anime.now-playing.movie", "anime", "nowPlaying", "movie"),
        ("anime.upcoming.movie", "anime", "upcoming", "movie"),
        ("anime.current-season.movie", "anime", "currentSeason", "movie"),
    ];

    private async Task<ItemHost> StartAsync(DatabaseKind kind, bool withTmdb)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        return await AddonFixtures.StartAsync(db, s => FakeProviders.Use(s, Tmdb(), withTmdb));
    }

    private static async Task<JsonObject> GetJsonAsync(ItemHost host, string url, string language = "en", Guid? userId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    private static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    private static async Task<Item> ShowAsync(ItemHost host, Guid libraryId, string title, string bookKey)
    {
        var show = await host.AddItemAsync(libraryId, VideoKinds.Show, title);
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "bookdb", Value = bookKey });
        await db.SaveChangesAsync(Ct);
        return show;
    }

    /// <summary>A stored request of a <c>bookdb</c> title (none can be created before request backends, D169 (5)).</summary>
    private static async Task<MediaRequest> StoredRequestAsync(ItemHost host)
    {
        var request = new MediaRequest
        {
            UserId = host.AdminId, Kind = DiscoverKind.Show, CatalogueProvider = "bookdb", CatalogueKey = "harbour", Title = "Harbour Tales", Year = 1999,
            PosterPath = "harbour.png", Seasons = [1], Status = MediaRequestStatus.Pending, CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = await host.ContextAsync();
        db.MediaRequests.Add(request);
        await db.SaveChangesAsync(Ct);
        return request;
    }

    private static List<string> Ids(JsonObject document) => [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static List<string> StaleOn(JsonObject section) => [.. (section["staleOn"] as JsonArray ?? []).Select(s => s!.GetValue<string>())];

    private static List<string> NavigationKeys(JsonObject root) =>
        [.. Section(root, "navigation")["block"]!["children"]!.AsArray().Select(b => b!["props"]!["key"]!.GetValue<string>())];

    private static Task<ViewTestKit> KitAsync(ItemHost host) => ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));

    private static KitUser Admin(ItemHost host) => new(host.AdminId, true);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_lists_name_every_active_provider_with_labels_places_conditions_and_the_tmdb_legacy_triple(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: true);

        var en = await GetJsonAsync(host, "/discover/lists");
        var providers = en["providers"]!.AsArray();
        Assert.Equal([("tmdb", "TMDB"), ("bookdb", "BookDB")], providers.Select(p => (p!["id"]!.GetValue<string>(), p["label"]!.GetValue<string>())));

        var bookdb = Assert.Single(providers[1]!["lists"]!.AsArray())!;
        Assert.Equal(
            """{"key":"new-books","label":"New books","group":null,"groupLabel":null,"contentKind":"series","places":["discover","library"],"libraryCondition":null,"legacy":null}""",
            bookdb.ToJsonString());

        var tmdb = providers[0]!["lists"]!.AsArray();
        Assert.Equal(TmdbLists, tmdb.Select(l => (l!["key"]!.GetValue<string>(), l["legacy"]!["category"]!.GetValue<string>(),
            l["legacy"]!["list"]!.GetValue<string>(), l["legacy"]!["kind"]!.GetValue<string>())));
        Assert.Equal(
            """{"key":"movies.trending.movie","label":"Trending","group":"movies","groupLabel":"Movies","contentKind":"movie","places":["discover","library"],"libraryCondition":{"settingKey":"Anime","value":false},"legacy":{"category":"movies","list":"trending","kind":"movie"}}""",
            tmdb[0]!.ToJsonString());
        var season = tmdb.Single(l => l!["key"]!.GetValue<string>() == "anime.current-season.series")!;
        Assert.Equal(("""{"settingKey":"Anime","value":true}""", """["library"]""", """{"category":"anime","list":"currentSeason","kind":"show"}"""),
            (season["libraryCondition"]!.ToJsonString(), season["places"]!.ToJsonString(), season["legacy"]!.ToJsonString()));

        var de = await GetJsonAsync(host, "/discover/lists", "de");
        Assert.Equal("Neue Bücher", de["providers"]![1]!["lists"]![0]!["label"]!.GetValue<string>());
        Assert.Equal(("Im Trend", "Filme"), (de["providers"]![0]!["lists"]![0]!["label"]!.GetValue<string>(), de["providers"]![0]!["lists"]![0]!["groupLabel"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_old_tmdb_list_url_answers_the_same_titles_as_its_key(DatabaseKind kind)
    {
        var aniList = new FakeWeb().Json("/", """
            {"data": {"Page": {"pageInfo": {"hasNextPage": false}, "media": [
              {"id": 1, "format": "TV", "title": {"english": "Season Show", "romaji": null}, "startDate": {"year": 2026}},
              {"id": 2, "format": "MOVIE", "title": {"english": "Season Movie", "romaji": null}, "startDate": {"year": 2026}}
            ]}}}
            """);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new EchoTmdb(), aniList: aniList));

        var answered = new List<(string Title, string ListKey)>();
        foreach (var (key, category, list, contentKind) in TmdbLists)
        {
            var byTriple = await TitleAsync($"/discover?category={category}&list={list}&kind={contentKind}");
            Assert.Equal((key, byTriple), (key, await TitleAsync($"/discover?provider=tmdb&list={key}")));
            answered.Add((byTriple, key));
        }
        // TMDB has one list for both keys of these pairs; every other key asks for its own.
        Assert.Equal(
        [
            "shows.now-playing.series, shows.on-the-air.series",
            "anime.trending.series, anime.popular.series",
            "anime.trending.movie, anime.popular.movie",
        ], answered.GroupBy(a => a.Title, a => a.ListKey).Where(g => g.Count() > 1).Select(g => string.Join(", ", g)));

        async Task<string> TitleAsync(string url) => Assert.Single((await GetJsonAsync(host, url))["items"]!.AsArray())!["title"]!.GetValue<string>();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_list_pages_by_provider_and_key_and_an_inactive_tmdb_answers_like_an_unknown_list(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);

        var page = await GetJsonAsync(host, "/discover?provider=bookdb&list=new-books");
        Assert.Equal(
            [("bookdb:long-road", "The Long Road", 2001), ("bookdb:harbour", "Harbour Tales", 1999)],
            page["items"]!.AsArray().Select(i => (i!["catalogueId"]!.GetValue<string>(), i["title"]!.GetValue<string>(), i["year"]!.GetValue<int>())));
        Assert.Equal((1, 1), (page["page"]!.GetValue<int>(), page["totalPages"]!.GetValue<int>()));
        Assert.Empty((await GetJsonAsync(host, "/discover?provider=bookdb&list=new-books&page=2"))["items"]!.AsArray());

        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb&list=old-books")));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?provider=tmdb&list=movies.trending.movie")));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending")));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:603")));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb")));
        Assert.Equal(["bookdb"], (await GetJsonAsync(host, "/discover/lists"))["providers"]!.AsArray().Select(p => p!["id"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_title_of_an_addon_catalogue_has_details_a_wish_person_titles_and_similar_titles_but_no_request(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);

        var title = await GetJsonAsync(host, "/discover/show/bookdb:long-road");
        Assert.Equal(("The Long Road", "[1,2]"),
            (title["title"]!.GetValue<string>(), new JsonArray([.. title["seasons"]!.AsArray().Select(s => (JsonNode)s!["number"]!.GetValue<int>())]).ToJsonString()));

        var details = await GetJsonAsync(host, "/discover/show/bookdb:long-road/details");
        var writer = Assert.Single(details["crew"]!.AsArray())!;
        Assert.Equal(("Ada Writer", "writer"), (writer["name"]!.GetValue<string>(), writer["kind"]!.GetValue<string>()));
        var personId = writer["personId"]!.GetValue<Guid>();

        var person = await GetJsonAsync(host, $"/people/{personId}");
        Assert.Equal("Writes long books.", person["biography"]!.GetValue<string>());
        var titles = await GetArrayAsync(host, $"/people/{personId}/titles");
        Assert.Equal(["bookdb:long-road", "bookdb:harbour"], titles.Select(t => t!["catalogueId"]!.GetValue<string>()));

        var wish = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "bookdb:harbour" }));
        Assert.Equal(("bookdb:harbour", "Harbour Tales", true), (wish["catalogueId"]!.GetValue<string>(), wish["title"]!.GetValue<string>(), wish["watchlist"]!.GetValue<bool>()));
        var listedWish = Assert.Single(await GetArrayAsync(host, "/discover/watchlist"))!;
        Assert.StartsWith("api/v1/images/provider/bookdb/harbour.png?", listedWish["posterUrl"]!.GetValue<string>(), StringComparison.Ordinal);

        // No request backend is active (no *arr service, decision 15 of m8-ext-requests-managers).
        var request = await host.SendAsync(HttpMethod.Post, "/requests", new { kind = "show", catalogueId = "bookdb:long-road", is4K = false, seasons = new[] { 1 } });
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), (request.StatusCode, await ItemHost.CodeAsync(request)));

        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var road = await ShowAsync(host, library.Id, "The Long Road", "long-road");
        await ShowAsync(host, library.Id, "Harbour Tales", "harbour");
        var similar = await GetArrayAsync(host, $"/items/{road.Id}/similar");
        Assert.Equal(["Harbour Tales"], similar.Select(c => c!["title"]!.GetValue<string>()));

        var view = await (await KitAsync(host)).GetAsync("discover/show/bookdb:long-road", KitCatalogue.Full, Admin(host), "en");
        var actions = Section(view, "actions")["block"]!["children"]!.AsArray();
        Assert.DoesNotContain(actions, b => b!["action"]?["route"]?.GetValue<string>() == "discover/show/bookdb:long-road/request");
    }

    private static async Task<JsonArray> GetArrayAsync(ItemHost host, string url, Guid? userId = null)
    {
        using var response = await host.SendAsync(HttpMethod.Get, url, userId: userId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!.AsArray();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_groups_rows_per_provider_and_the_stoebern_tab_shows_the_lists_of_the_library_providers(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: true);
        var kit = await KitAsync(host);
        var admin = Admin(host);

        var discover = (await kit.AssertRouteAsync("discover", admin, "en"))[KitCatalogue.Full];
        Assert.Equal(["provider-tmdb", "movies-trending", "provider-bookdb", "bookdb-new-books"], Ids(discover).Skip(1));
        Assert.Equal("BookDB", Section(discover, "provider-bookdb")["block"]!["props"]!["text"]!.GetValue<string>());
        var books = Section(discover, "bookdb-new-books");
        Assert.Equal("New books", books["title"]!.GetValue<string>());
        Assert.Equal("/api/v1/discover?provider=bookdb&list=new-books&page=1", books["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Contains("addons-changed", StaleOn(books));
        Assert.Contains("addons-changed", StaleOn(Section(discover, "movies-trending")));

        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var browse = (await kit.AssertRouteAsync($"library/{shows.Id}/browse", admin, "en"))[KitCatalogue.Full];
        Assert.DoesNotContain("bookdb-new-books", Ids(browse));
        Assert.DoesNotContain("movies-trending", Ids(browse));
        var booksLibrary = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        Assert.Equal(["tabs", "bookdb-new-books"], Ids((await kit.AssertRouteAsync($"library/{booksLibrary.Id}/browse", admin, "en"))[KitCatalogue.Full]));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movieBrowse = (await kit.AssertRouteAsync($"library/{movies.Id}/browse", admin, "en"))[KitCatalogue.Full];
        Assert.Contains("movies-trending", Ids(movieBrowse));
        Assert.DoesNotContain("bookdb-new-books", Ids(movieBrowse));
        Assert.DoesNotContain("provider-tmdb", Ids(movieBrowse));
    }

    private static List<(string Key, string Label, string Route)> Tabs(JsonObject document) =>
        [.. Section(document, "tabs")["block"]!["props"]!["tabs"]!.AsArray()
            .Select(t => (t!["key"]!.GetValue<string>(), t["label"]!.GetValue<string>(), t["route"]!.GetValue<string>()))];

    private static string Selected(JsonObject document) => Section(document, "tabs")["block"]!["props"]!["selected"]!.GetValue<string>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_books_library_has_a_stoebern_tab_with_the_bookdb_list_while_the_addon_is_enabled(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);
        var kit = await KitAsync(host);
        var admin = Admin(host);
        var books = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        var browseRoute = $"library/{books.Id}/browse";

        var start = (await kit.AssertRouteAsync($"library/{books.Id}", admin, "en"))[KitCatalogue.Full];
        Assert.Equal(
        [
            ("library", "Start", $"library/{books.Id}"),
            ("browse", "Browse", browseRoute),
            ($"addon:{Books}:authors", "Authors", $"library/{books.Id}/addon/{Books}/authors"),
        ], Tabs(start));
        Assert.Equal("library", Selected(start));

        var browse = (await kit.AssertRouteAsync(browseRoute, admin, "de"))[KitCatalogue.Full];
        Assert.Equal(["tabs", "bookdb-new-books"], Ids(browse));
        Assert.Equal(("tabs", "Books", "browse", "Stöbern"),
            (browse["kind"]!.GetValue<string>(), browse["title"]!.GetValue<string>(), Selected(browse), Tabs(browse)[1].Label));
        var row = Section(browse, "bookdb-new-books");
        Assert.Equal(("Neue Bücher", "/api/v1/discover?provider=bookdb&list=new-books&page=1"),
            (row["title"]!.GetValue<string>(), row["data"]!["source"]!["url"]!.GetValue<string>()));
        Assert.Equal(["bookdb:long-road", "bookdb:harbour"], row["data"]!["items"]!.AsArray().Select(t => t!["catalogueId"]!.GetValue<string>()));
        Assert.Contains("addons-changed", StaleOn(row));
        Assert.Contains("addons-changed", StaleOn(Section(browse, "tabs")));
        var single = await kit.GetAsync(browseRoute, KitCatalogue.Full, admin, "en", section: "bookdb-new-books");
        Assert.Equal(("bookdb-new-books", "New books"), (single["id"]!.GetValue<string>(), single["title"]!.GetValue<string>()));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{Books}/enabled", new { enabled = false })).StatusCode);
        var redirected = await kit.GetAsync(browseRoute, KitCatalogue.Full, admin, "en");
        Assert.Equal($"library/{books.Id}", redirected["redirect"]!.GetValue<string>());
        var withoutAddon = await kit.GetAsync($"library/{books.Id}", KitCatalogue.Full, admin, "en");
        Assert.DoesNotContain("tabs", Ids(withoutAddon));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_the_tmdb_key_a_bookdb_title_has_no_request_and_answers_404_once_its_addon_is_disabled(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: true);
        var stored = await StoredRequestAsync(host);

        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"),
            await ProblemAsync(host.SendAsync(HttpMethod.Post, "/requests", new { kind = "show", catalogueId = "bookdb:long-road", is4K = false, seasons = new[] { 1 } })));
        var view = await (await KitAsync(host)).GetAsync("discover/show/bookdb:long-road", KitCatalogue.Full, Admin(host), "en");
        var actions = Section(view, "actions")["block"]!["children"]!.AsArray();
        Assert.DoesNotContain(actions, b => b!["action"]?["route"]?.GetValue<string>() == "discover/show/bookdb:long-road/request");
        var request = Assert.Single((await GetJsonAsync(host, "/requests?scope=all"))["items"]!.AsArray())!;
        Assert.Equal((stored.Id, "bookdb:harbour"), (request["id"]!.GetValue<Guid>(), request["catalogueId"]!.GetValue<string>()));
        Assert.StartsWith("api/v1/images/provider/bookdb/harbour.png?", request["posterUrl"]!.GetValue<string>(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{Books}/enabled", new { enabled = false })).StatusCode);

        var gone = (HttpStatusCode.NotFound, "discover.not_found");
        Assert.Equal(gone, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road")));
        Assert.Equal(gone, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road/details")));
        Assert.Equal(gone, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb&list=new-books")));
        Assert.Equal(["tmdb"], (await GetJsonAsync(host, "/discover/lists"))["providers"]!.AsArray().Select(p => p!["id"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_an_active_catalogue_provider_every_discover_operation_answers_409_and_the_views_drop_their_entries(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var road = await ShowAsync(host, library.Id, "The Long Road", "long-road");
        var details = await GetJsonAsync(host, "/discover/show/bookdb:long-road/details");
        var personId = details["crew"]![0]!["personId"]!.GetValue<Guid>();
        await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "bookdb:harbour" }));
        var reader = await host.AddUserAsync();
        var sent = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/recommendations", new { kind = "show", catalogueId = "bookdb:harbour", userIds = new[] { reader } }));
        Assert.Null(sent["results"]![0]!["code"]?.GetValue<string>());
        var stored = await StoredRequestAsync(host);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{Books}/enabled", new { enabled = false })).StatusCode);

        var off = (HttpStatusCode.Conflict, "feature.unavailable");
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb&list=new-books")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road/details")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "bookdb:long-road" })));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/people/{personId}/titles")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/items/{road.Id}/similar")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Post, "/requests", new { kind = "show", catalogueId = "bookdb:long-road", is4K = false, seasons = new[] { 1 } })));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Get, "/recommendations/recipients?kind=show&catalogueId=bookdb:long-road")));
        Assert.Equal(off, await ProblemAsync(host.SendAsync(HttpMethod.Post, "/recommendations", new { kind = "show", catalogueId = "bookdb:long-road", userIds = new[] { reader } })));
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), await ProblemAsync(host.SendAsync(HttpMethod.Get, "/discover/show/long-road")));

        Assert.Empty((await GetJsonAsync(host, "/discover/lists"))["providers"]!.AsArray());
        Assert.Equal(["bookdb:harbour"], (await GetArrayAsync(host, "/discover/watchlist")).Select(w => w!["catalogueId"]!.GetValue<string>()));
        Assert.Equal([(stored.Id, "bookdb:harbour")],
            (await GetJsonAsync(host, "/requests?scope=all"))["items"]!.AsArray().Select(r => (r!["id"]!.GetValue<Guid>(), r["catalogueId"]!.GetValue<string>())));
        Assert.Equal(["bookdb:harbour"], (await GetArrayAsync(host, "/recommendations", reader)).Select(r => r!["catalogueId"]!.GetValue<string>()));
        var person = await GetJsonAsync(host, $"/people/{personId}");
        Assert.Null(person["biography"]?.GetValue<string>());

        var kit = await KitAsync(host);
        var admin = Admin(host);
        var root = (await kit.AssertRouteAsync("root", admin, "en"))[KitCatalogue.Full];
        Assert.DoesNotContain("discover", NavigationKeys(root));
        using var discover = await kit.SendAsync("discover", KitCatalogue.Full, admin.Auth, "en");
        Assert.Equal(HttpStatusCode.NotFound, discover.StatusCode);
        var browse = await kit.GetAsync($"library/{library.Id}/browse", KitCatalogue.Full, admin, "en");
        Assert.Contains($"library/{library.Id}/start", browse["redirect"]!.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>Answers every list with one title named after the request, and every search with the searched title.</summary>
    private sealed class EchoTmdb : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var name = QueryHelpers.ParseQuery(uri.Query).TryGetValue("query", out var searched) ? searched.ToString() : uri.PathAndQuery;
            var page = new JsonObject
            {
                ["page"] = 1,
                ["total_pages"] = 1,
                ["results"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1, ["title"] = name, ["name"] = name, ["release_date"] = "2026-01-01", ["first_air_date"] = "2026-01-01",
                }),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.ToJsonString()) });
        }
    }
}
