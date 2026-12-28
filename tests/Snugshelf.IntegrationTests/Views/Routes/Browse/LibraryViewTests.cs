using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Views.Kinds.Library;
using static Snugshelf.IntegrationTests.Views.Routes.Browse.HomeViewTests;

namespace Snugshelf.IntegrationTests.Views.Routes.Browse;

/// <summary>
/// The library views of movie and show libraries (VIEWS.md 8.2, 8.4 Regal example, plan T9): every tab through the
/// kit, the Regal structure and filters, the Stoebern tab only with a catalogue provider, clip libraries without views (404), hidden
/// libraries 404. Both providers.
/// </summary>
public sealed class LibraryViewTests(PostgresFixture postgres)
{
    private static string[] Keys(JsonObject document) =>
        [.. Section(document, ShelfLibraryViewBuilder.TabsSection)["block"]!["props"]!["tabs"]!.AsArray().Select(t => t!["key"]!.GetValue<string>())];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_tab_passes_the_kit_and_the_shelf_has_the_structure_of_the_example(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        await BrowseSeed.AddAsync(scene.Host, scene.MoviesId,
            new SeedItem("Blade Runner", Year: 1982, Genres: ["Science Fiction"]), new SeedItem("Casablanca", Year: 1942, Genres: ["Drama"]));
        var library = $"library/{scene.MoviesId}";

        foreach (var tab in new[] { "", "/start", "/shelf", "/collections", "/genres", "/shelf?sort=year&desc=true&genre=Drama&watched=false" })
            await scene.Kit.AssertRouteAsync(library + tab, scene.User);

        var shelf = await scene.Kit.GetAsync(library + "/shelf", KitCatalogue.Full, scene.User);
        Assert.Equal(("tabs", "Filme"), (shelf["kind"]!.GetValue<string>(), shelf["title"]!.GetValue<string>()));
        Assert.Equal([ShelfLibraryViewBuilder.TabsSection, ShelfLibraryViewBuilder.FiltersSection, ShelfLibraryViewBuilder.GridSection], SectionIds(shelf));
        var tabs = Section(shelf, ShelfLibraryViewBuilder.TabsSection)["block"]!["props"]!;
        Assert.Equal("shelf", tabs["selected"]!.GetValue<string>());
        Assert.Equal(["start", "shelf", "collections", "genres"], Keys(shelf));
        Assert.Equal(["Start", "Regal", "Kollektionen", "Genres"], tabs["tabs"]!.AsArray().Select(t => t!["label"]!.GetValue<string>()));
        Assert.Equal($"{library}/collections", tabs["tabs"]![2]!["route"]!.GetValue<string>());
        var filters = Section(shelf, ShelfLibraryViewBuilder.FiltersSection)["block"]!;
        Assert.Equal(("filterBar", "title"), (filters["type"]!.GetValue<string>(), filters["props"]!["sort"]!.GetValue<string>()));
        Assert.Equal(["Titel", "Eingeräumt am", "Jahr", "Bewertung", "Erscheinungsdatum"],
            filters["props"]!["sortOptions"]!.AsArray().Select(o => o!["label"]!.GetValue<string>()));
        Assert.Equal($"/api/v1/items/facets?libraryId={scene.MoviesId}&kind=movie", filters["props"]!["facetsUrl"]!.GetValue<string>());
        Assert.Equal((true, $"{library}/shelf"), (filters["action"]!["replace"]!.GetValue<bool>(), filters["action"]!["route"]!.GetValue<string>()));
        Assert.Equal(["", "Drama", "Science Fiction"],
            filters["props"]!["filters"]![0]!["options"]!.AsArray().Select(o => o!["value"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        var grid = Section(shelf, ShelfLibraryViewBuilder.GridSection);
        Assert.Equal(("posterGrid", true), (grid["block"]!["type"]!.GetValue<string>(), grid["block"]!["props"]!["letterIndex"]!.GetValue<bool>()));
        Assert.Equal("userState.watched", grid["block"]!["item"]!["props"]!["watched"]!["$bind"]!.GetValue<string>());
        Assert.Equal("view.route", grid["block"]!["item"]!["action"]!["route"]!["$bind"]!.GetValue<string>());
        Assert.Equal(["Arrival", "Blade Runner", "Casablanca"], grid["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal(("listItems", $"/api/v1/items?libraryId={scene.MoviesId}&kind=movie&sort=title&limit=60"),
            (grid["data"]!["source"]!["operation"]!.GetValue<string>(), grid["data"]!["source"]!["url"]!.GetValue<string>()));
        Assert.Equal([$"library-changed:{scene.MoviesId}", "item-state", "addons-changed", "user-language"], grid["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal($"item/{scene.Arrival.Id}", grid["data"]!["items"]![0]!["view"]!["route"]!.GetValue<string>());

        var filtered = Section(await scene.Kit.GetAsync(library + "/shelf?sort=year&desc=true&genre=Drama&sort2=x", KitCatalogue.Full, scene.User),
            ShelfLibraryViewBuilder.GridSection);
        Assert.Equal(["Casablanca"], filtered["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal($"/api/v1/items?libraryId={scene.MoviesId}&kind=movie&sort=year&desc=true&genre=Drama&limit=60",
            filtered["data"]!["source"]!["url"]!.GetValue<string>());
        var unknown = Section(await scene.Kit.GetAsync(library + "/shelf?sort=bogus&genre=Western", KitCatalogue.Full, scene.User), ShelfLibraryViewBuilder.GridSection);
        Assert.Equal(3, unknown["data"]!["items"]!.AsArray().Count);

        var genres = await scene.Kit.GetAsync(library + "/genres", KitCatalogue.Full, scene.User);
        var drama = Section(genres, "genre-0");
        Assert.Contains(SectionIds(genres), id => id.StartsWith("genre-", StringComparison.Ordinal));
        var titles = SectionIds(genres).Where(id => id.StartsWith("genre-", StringComparison.Ordinal)).Select(id => Section(genres, id)["title"]!.GetValue<string>());
        Assert.Equal(["Drama · 1 Titel", "Science Fiction · 1 Titel"], titles.Order(StringComparer.Ordinal));
        Assert.Equal("hubRow", drama["block"]!["type"]!.GetValue<string>());
        var english = await scene.Kit.GetAsync(library + "/genres", KitCatalogue.Full, scene.User, "en");
        Assert.Contains("Drama · 1 title", english["sections"]!.AsArray().Select(x => x!["title"]?.GetValue<string>()));

        Assert.Equal("start", Section(await scene.Kit.GetAsync(library, KitCatalogue.Full, scene.User), ShelfLibraryViewBuilder.TabsSection)
            ["block"]!["props"]!["selected"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clip_library_has_no_views_and_answers_not_found_on_every_route_and_section(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var clips = await scene.Host.CreateLibraryAsync("Clips", VideoTypeNames.Clips, scene.Host.Folder("clips"));
        var library = $"library/{clips.Id}";

        foreach (var route in new[] { library, $"{library}/start", $"{library}/shelf", $"{library}/browse", $"{library}/collections", $"{library}/genres", $"{library}/bogus" })
        {
            using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.Admin.Auth);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
            Assert.Equal((route, HttpStatusCode.NotFound, "view.not_found"), (route, response.StatusCode, body["code"]!.GetValue<string>()));
        }
        using var section = await scene.Kit.SendAsync($"{library}/shelf", KitCatalogue.Full, scene.Admin.Auth, section: ShelfLibraryViewBuilder.GridSection);
        Assert.Equal(HttpStatusCode.NotFound, section.StatusCode);
        using var movies = await scene.Kit.SendAsync($"library/{scene.MoviesId}", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.OK, movies.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Browse_exists_only_with_a_catalogue_provider_and_redirects_to_start_without_one(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var library = $"library/{scene.MoviesId}";

        var redirect = await scene.Kit.GetAsync(library + "/browse", KitCatalogue.Full, scene.User);
        Assert.Equal(($"{library}/start", 0), (redirect["redirect"]!.GetValue<string>(), redirect["sections"]!.AsArray().Count));
        Assert.DoesNotContain("browse", Keys(await scene.Kit.GetAsync(library + "/start", KitCatalogue.Full, scene.User)));

        var web = new FakeWeb().Json("/3/trending/movie/week", """{"page": 1, "total_pages": 2, "results": [{"id": 603, "title": "The Matrix", "release_date": "1999-03-31"}]}""");
        await scene.RestartAsync(s => FakeProviders.Use(s, web));
        Assert.Equal(["start", "browse", "shelf", "collections", "genres"], Keys(await scene.Kit.GetAsync(library + "/start", KitCatalogue.Full, scene.User)));
        var documents = await scene.Kit.AssertRouteAsync(library + "/browse", scene.User);
        var browse = documents[KitCatalogue.Full];
        Assert.Null(browse["redirect"]);
        var trending = Section(browse, "movies-trending");
        Assert.Equal("Im Trend", trending["title"]!.GetValue<string>());
        Assert.Equal(("/api/v1/discover?category=movies&list=trending&kind=movie&page=1", "/api/v1/discover?category=movies&list=trending&kind=movie&page=2"),
            (trending["data"]!["source"]!["url"]!.GetValue<string>(), trending["data"]!["source"]!["next"]!.GetValue<string>()));
        Assert.Equal("discover/movie/tmdb:603", trending["data"]!["items"]![0]!["view"]!["route"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_hidden_library_answers_not_found_on_every_tab_and_an_unknown_tab_too(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        foreach (var route in new[] { $"library/{scene.HiddenId}", $"library/{scene.HiddenId}/shelf", $"library/{scene.HiddenId}/genres", $"library/{scene.MoviesId}/bogus" })
        {
            using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        using var section = await scene.Kit.SendAsync($"library/{scene.HiddenId}/shelf", KitCatalogue.Full, scene.User.Auth, section: ShelfLibraryViewBuilder.GridSection);
        Assert.Equal(HttpStatusCode.NotFound, section.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Collections_tab_lists_the_collections_and_offers_the_create_form(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        using var created = await scene.Host.SendAsync(HttpMethod.Post, "/collections",
            new { libraryId = scene.MoviesId, name = "Abend", kind = "manual", itemIds = new[] { scene.Arrival.Id } }, scene.User.Id);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var documents = await scene.Kit.AssertRouteAsync($"library/{scene.MoviesId}/collections", scene.User);
        var full = documents[KitCatalogue.Full];
        var list = Section(full, ShelfLibraryViewBuilder.Collections);
        Assert.Equal(["Abend"], list["data"]!["items"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));
        Assert.Equal("1 Titel", list["data"]!["items"]![0]!["labels"]!["subtitle"]!.GetValue<string>());
        var form = Section(full, ShelfLibraryViewBuilder.CreateSection)["block"]!;
        Assert.Equal(("createCollection", "POST", "/api/v1/collections"),
            (form["action"]!["operation"]!.GetValue<string>(), form["action"]!["method"]!.GetValue<string>(), form["action"]!["url"]!.GetValue<string>()));
        Assert.Equal(scene.MoviesId.ToString(), form["props"]!["values"]!["libraryId"]!.GetValue<string>());
    }
}
