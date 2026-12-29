using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// View contributions through contract 1.3.0 (D168 (2) to (5)) with the Library fixture <c>org.example.books</c>: item and
/// library views of its kinds and type, the library tab, routes, slot sections, the navigation entry and the settings tab,
/// the URL guard for addon operations, the admin-only section, slot order and sidebar position, a runtime disable without
/// restart, a library of a type that is not registered, a failing route and a late slot section. Both providers.
/// </summary>
public sealed class AddonViewTests(PostgresFixture postgres)
{
    private const string Books = "org.example.books";

    private const string YouTubeTab = "addon:" + AddonFixtures.YouTubeId + ":youtube";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, ViewTestKit Kit, KitUser Admin, Guid Library, Guid Series, Guid Book, Guid Booklet) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool enabled = true,
        Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library, enabled);
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.MetadataRefresh));
            services?.Invoke(s);
        }, ("Library:FileWatcher", "false"));
        var folder = host.Folder("books");
        Guid library;
        await using (var context = await host.ContextAsync())
        {
            var row = new Library { Name = "Books", Type = "books", CreatedAt = DateTimeOffset.UtcNow };
            row.Folders.Add(new LibraryFolder { Path = folder });
            context.Libraries.Add(row);
            await context.SaveChangesAsync(Ct);
            library = row.Id;
        }
        var series = await host.AddItemAsync(library, ItemKind.Parse("book-series"), "Saga");
        var volume = await host.AddItemAsync(library, ItemKind.Parse("book-volume"), "Volume 01", series.Id, index: 1);
        var book = await host.AddItemAsync(library, ItemKind.Parse("book"), "First", volume.Id, Path.Combine(folder, "Saga", "First.pdf"), 1);
        var booklet = await host.AddItemAsync(library, ItemKind.Parse("booklet"), "Pamphlet", file: Path.Combine(folder, "Pamphlet.pdf"));
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        return new Scene(host, kit, new KitUser(host.AdminId, true), library, series.Id, book.Id, booklet.Id);
    }

    private static List<string> Ids(JsonObject document) => [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static List<string> StaleOn(JsonObject section) => [.. (section["staleOn"] as JsonArray ?? []).Select(s => s!.GetValue<string>())];

    private static List<(string Key, string Label, string Route)> Tabs(JsonObject document) =>
        [.. Section(document, "tabs")["block"]!["props"]!["tabs"]!.AsArray()
            .Select(t => (t!["key"]!.GetValue<string>(), t["label"]!.GetValue<string>(), t["route"]!.GetValue<string>()))];

    private static List<(string Key, string Route)> Navigation(JsonObject root) =>
        [.. Section(root, RootViewRoute.NavigationSection)["block"]!["children"]!.AsArray()
            .Select(b => (b!["props"]!["key"]!.GetValue<string>(), b["action"]!["route"]!.GetValue<string>()))];

    private static string Text(JsonObject section) => section["block"]!["props"]!["text"]!.GetValue<string>();

    private static (string Operation, string Url, string Empty) Source(JsonObject section) =>
        (section["data"]!["source"]!["operation"]!.GetValue<string>(), section["data"]!["source"]!["url"]!.GetValue<string>(),
            section["empty"]!["props"]!["text"]!.GetValue<string>());

    private const string NothingYet = "Nothing here yet.";

    private static readonly Guid SampleBook = new("6d1f0a52-3c47-4b8e-9a0e-2f5b7c9d1e30");

    private static async Task<HttpResponseMessage> SetEnabledAsync(Scene scene, bool enabled) =>
        await scene.Host.SendAsync(HttpMethod.Put, $"/addons/{Books}/enabled", new { enabled });

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_views_place_the_slot_sections_in_order_and_show_the_admin_section_only_with_admin_capability(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);

        var book = await scene.Kit.AssertRouteAsync($"item/{scene.Book}", scene.Admin, "en");
        var booklet = await scene.Kit.AssertRouteAsync($"item/{scene.Booklet}", scene.Admin, "en");

        string[] common = ["header", $"{Books}:about", $"{Books}:shelf", $"{Books}:related", "details", $"{Books}:notes"];
        Assert.Equal([.. common, $"{Books}:admin"], Ids(book[KitCatalogue.Full]));
        foreach (var catalogue in new[] { KitCatalogue.Primitive, KitCatalogue.Apple, KitCatalogue.Tv })
            Assert.Equal(common, Ids(book[catalogue]));
        Assert.Equal([.. common, $"{Books}:admin"], Ids(booklet[KitCatalogue.Full]));
        var primitive = book[KitCatalogue.Primitive];
        Assert.Equal("First", primitive["title"]!.GetValue<string>());
        Assert.Equal(("text", "First"), (Section(primitive, "header")["block"]!["type"]!.GetValue<string>(), Text(Section(primitive, "header"))));
        Assert.Equal("On the shelf", Text(Section(primitive, $"{Books}:shelf")));
        var detailsUrl = $"/api/v1/addons/{Books}/books/{scene.Book:D}/details";
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            Assert.Equal(($"{Books}:details", detailsUrl, NothingYet), Source(Section(book[catalogue], "details")));
            Assert.Equal(($"{Books}:details", detailsUrl, NothingYet), Source(Section(book[catalogue], $"{Books}:about")));
            Assert.Equal(($"{Books}:details", $"/api/v1/addons/{Books}/books/{scene.Booklet:D}/details", NothingYet),
                Source(Section(booklet[catalogue], "details")));
        }
        Assert.Equal(("Details", "About this book"),
            (Section(primitive, "details")["title"]!.GetValue<string>(), Section(primitive, $"{Books}:about")["title"]!.GetValue<string>()));
        Assert.True(scene.Kit.OperationMatches($"{Books}:details", "GET", $"/api/v1/addons/{Books}/books/{scene.Book:D}/details"));
        Assert.False(scene.Kit.OperationMatches($"{Books}:details", "POST", $"/api/v1/addons/{Books}/books/{scene.Book:D}/details"));
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(primitive, "header")));

        var user = new KitUser(await scene.Host.AddUserAsync(), false);
        await using (var context = await scene.Host.ContextAsync())
        {
            context.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user.Id, LibraryId = scene.Library });
            await context.SaveChangesAsync(Ct);
        }
        Assert.DoesNotContain($"{Books}:admin", Ids(await scene.Kit.GetAsync($"item/{scene.Book}", KitCatalogue.Full, user, "en")));
        var section = await scene.Kit.GetAsync($"item/{scene.Book}", KitCatalogue.Primitive, scene.Admin, "en", section: $"{Books}:notes");
        Assert.Equal(($"{Books}:notes", "Notes"), (section["id"]!.GetValue<string>(), Text(section)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_library_view_carries_the_tab_switcher_and_the_tab_answers_below_its_addon_sub_route(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var tabRoute = $"library/{scene.Library}/addon/{Books}/authors";

        var library = await scene.Kit.AssertRouteAsync($"library/{scene.Library}", scene.Admin, "en");
        var tab = await scene.Kit.AssertRouteAsync(tabRoute, scene.Admin, "en");

        var expectedTabs = new List<(string, string, string)>
        {
            ("library", "Start", $"library/{scene.Library}"),
            ("browse", "Browse", $"library/{scene.Library}/browse"),
            ($"addon:{Books}:authors", "Authors", tabRoute),
        };
        var listUrl = $"/api/v1/items?libraryId={scene.Library:D}";
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            Assert.Equal(["tabs", "books"], Ids(library[catalogue]));
            Assert.Equal(["tabs", "authors"], Ids(tab[catalogue]));
            Assert.Equal(("listItems", listUrl, NothingYet), Source(Section(library[catalogue], "books")));
            Assert.Equal(("listItems", listUrl, NothingYet), Source(Section(tab[catalogue], "authors")));
        }
        Assert.Equal(("Your books", "Authors"), (Section(library[KitCatalogue.Full], "books")["title"]!.GetValue<string>(),
            Section(tab[KitCatalogue.Full], "authors")["title"]!.GetValue<string>()));
        foreach (var catalogue in new[] { KitCatalogue.Full, KitCatalogue.Apple, KitCatalogue.Tv })
            Assert.Equal(expectedTabs, Tabs(library[catalogue]));
        var primitive = library[KitCatalogue.Full];
        Assert.Equal(("tabs", "Books"), (primitive["kind"]!.GetValue<string>(), primitive["title"]!.GetValue<string>()));
        Assert.Equal("library", Section(primitive, "tabs")["block"]!["props"]!["selected"]!.GetValue<string>());
        Assert.Equal($"addon:{Books}:authors", Section(tab[KitCatalogue.Full], "tabs")["block"]!["props"]!["selected"]!.GetValue<string>());
        Assert.Equal("Authors", tab[KitCatalogue.Primitive]["title"]!.GetValue<string>());
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(primitive, "tabs")));
        Assert.Equal(HttpStatusCode.NotFound,
            (await scene.Kit.SendAsync($"library/{scene.Library}/addon/{Books}/missing", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Routes_navigation_settings_and_search_resolve_and_the_guard_removes_a_foreign_addon_operation(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);

        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var stats = await scene.Kit.GetAsync($"addon/{Books}/stats", catalogue, scene.Admin, "en");
            scene.Kit.AssertDocument(stats, catalogue, "en");
            Assert.Equal(["count", "probe", "sample"], Ids(stats));
            Assert.Equal(($"{Books}:details", $"/api/v1/addons/{Books}/books/{SampleBook:D}/details", NothingYet),
                Source(Section(stats, "sample")));
            Assert.Equal(("Reading stats", "3 books"), (stats["title"]!.GetValue<string>(), Text(Section(stats, "count"))));
            Assert.Equal("books fixture stats", Text(Section(stats, "probe")));
            Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(stats, "count")));
        }

        var settings = await scene.Kit.AssertRouteAsync($"addon/{Books}/settings/books", scene.Admin, "en");
        var core = await scene.Kit.AssertRouteAsync("settings/account", scene.Admin, "en");
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
            Assert.Equal(["tabs", "hint"], Ids(settings[catalogue]));
        foreach (var catalogue in new[] { KitCatalogue.Full, KitCatalogue.Apple, KitCatalogue.Tv })
        {
            Assert.Equal(($"addon:{Books}:books", "Books", $"addon/{Books}/settings/books"), Tabs(settings[catalogue])[^1]);
            Assert.Equal(Tabs(settings[catalogue]), Tabs(core[catalogue]));
            Assert.Equal(YouTubeTab, Tabs(core[catalogue])[^2].Key);
        }
        Assert.Equal($"addon:{Books}:books", Section(settings[KitCatalogue.Full], "tabs")["block"]!["props"]!["selected"]!.GetValue<string>());
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(core[KitCatalogue.Full], "tabs")));

        var root = await scene.Kit.AssertRouteAsync(RootViewRoute.Route, scene.Admin, "en");
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var navigation = Navigation(root[catalogue]);
            Assert.Equal(($"addon:{Books}:stats", $"addon/{Books}/stats"), navigation[^1]);
            Assert.Equal("notifications", navigation[^2].Key);
        }

        var search = await scene.Kit.AssertRouteAsync("search?q=Saga", scene.Admin, "en");
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
            Assert.Equal(($"{Books}:books", "Books"), (Ids(search[catalogue])[^1], Text(Section(search[catalogue], $"{Books}:books"))));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_navigation_entry_follows_the_sidebar_order(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var stored = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/sidebar-order", new { order = new[] { $"addon:{Books}:stats", "search" } });
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);

        var navigation = Navigation(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin, "en"));

        Assert.Equal([$"addon:{Books}:stats", "search", "home"], navigation.Take(3).Select(e => e.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Host_content_cannot_name_an_addon_operation_and_only_its_owner_may(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var guard = scene.Host.Host.Services.GetRequiredService<ViewUrlGuard>();
        ViewSection Details(string id) => new()
        {
            Id = id,
            Block = new Block { Type = "text", V = 1, Props = ValueMap.Of(("text", "x")) },
            Data = new SectionData
            {
                Model = "BookDetails",
                Source = new DataSource { Operation = $"{Books}:details", Url = $"/api/v1/addons/{Books}/books/{scene.Book:D}/details" },
            },
        };
        var document = new ViewDocument
        {
            Format = 1,
            Route = "test",
            Lang = "en",
            Title = "Guard",
            Kind = ViewKind.Page,
            Sections = [Details("host"), Details("owner").OwnedBy(Books), Details("foreign").OwnedBy("org.example.other")],
        };

        var guarded = guard.Apply(document);

        Assert.Equal(["owner"], guarded.Sections.Select(s => s.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_host_route_naming_an_addon_operation_loses_that_section_over_http(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres, services: s => s.AddSingleton<IViewRoute, HostNamesAddonRoute>());

        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var document = await scene.Kit.GetAsync($"{HostNamesAddonRoute.Prefix}/{scene.Book}", catalogue, scene.Admin, "en");
            scene.Kit.AssertDocument(document, catalogue, "en");
            Assert.Equal(["children", "note"], Ids(document));
            Assert.Equal(("getItemChildren", $"/api/v1/items/{scene.Book:D}/children", HostNamesAddonRoute.EmptyText),
                Source(Section(document, "children")));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Disabling_at_runtime_takes_the_contributions_away_at_once_and_sends_addons_changed(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var events = new List<AddonsChangedEvent>();
        using var subscription = scene.Host.Host.Services.GetRequiredService<IEventBus>().Subscribe<AddonsChangedEvent>(e =>
        {
            lock (events)
                events.Add(e);
        });
        Assert.Equal(HttpStatusCode.OK, (await scene.Kit.SendAsync($"addon/{Books}/stats", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);

        var disabled = await SetEnabledAsync(scene, false);

        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        lock (events)
            Assert.Equal([new AddonsChangedEvent(Books, false)], events);
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Kit.SendAsync($"addon/{Books}/stats", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await scene.Kit.SendAsync($"addon/{Books}/settings/books", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);
        var item = await scene.Kit.AssertRouteAsync($"item/{scene.Booklet}", scene.Admin, "en");
        var full = item[KitCatalogue.Full];
        Assert.Equal(["header", "actions"], Ids(full));
        Assert.Equal(("engine", "page-reader"), (Section(full, "actions")["block"]!["children"]![0]!["action"]!["type"]!.GetValue<string>(),
            Section(full, "actions")["block"]!["children"]![0]!["action"]!["engine"]!.GetValue<string>()));
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(full, "header")));
        var library = await scene.Kit.AssertRouteAsync($"library/{scene.Library}", scene.Admin, "en");
        Assert.Equal(["grid"], Ids(library[KitCatalogue.Full]));
        var root = await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin, "en");
        Assert.DoesNotContain(Navigation(root), e => e.Key.StartsWith("addon:", StringComparison.Ordinal));
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(root, RootViewRoute.NavigationSection)));
        Assert.DoesNotContain(Tabs(await scene.Kit.GetAsync("settings/account", KitCatalogue.Full, scene.Admin, "en")),
            t => t.Key != YouTubeTab && t.Key.StartsWith("addon:", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.OK, (await SetEnabledAsync(scene, true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await scene.Kit.SendAsync($"addon/{Books}/stats", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);
        lock (events)
            Assert.Equal([new AddonsChangedEvent(Books, false), new AddonsChangedEvent(Books, true)], events);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admin_root_shows_a_library_of_a_type_not_registered_at_this_start_with_the_core_views(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres, enabled: false);

        var root = await scene.Kit.AssertRouteAsync(RootViewRoute.Route, scene.Admin, "en");
        var library = await scene.Kit.AssertRouteAsync($"library/{scene.Library}", scene.Admin, "en");

        Assert.Contains(($"library:{scene.Library}", $"library/{scene.Library}"), Navigation(root[KitCatalogue.Full]));
        Assert.DoesNotContain(Navigation(root[KitCatalogue.Full]), e => e.Key.StartsWith("addon:", StringComparison.Ordinal));
        Assert.DoesNotContain(ClientEventTypes.AddonsChanged, StaleOn(Section(root[KitCatalogue.Full], RootViewRoute.NavigationSection)));
        Assert.Equal("Books", library[KitCatalogue.Full]["title"]!.GetValue<string>());
        Assert.Equal(["grid"], Ids(library[KitCatalogue.Full]));
        Assert.Contains(ClientEventTypes.AddonsChanged, StaleOn(Section(library[KitCatalogue.Full], "grid")));
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Kit.SendAsync($"addon/{Books}/stats", KitCatalogue.Full, scene.Admin.Auth)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_addon_route_answers_500_with_the_addon_id_and_its_site_text(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);

        using var german = await scene.Kit.SendAsync($"addon/{Books}/fail", KitCatalogue.Full, scene.Admin.Auth, "de");
        using var english = await scene.Kit.SendAsync($"addon/{Books}/fail", KitCatalogue.Full, scene.Admin.Auth, "en");

        Assert.Equal(("server.internal_error", Books, "Ein Addon konnte diese Seite nicht aufbauen. Versuch es später noch einmal oder frag einen Admin."),
            await FailureAsync(german));
        Assert.Equal(("server.internal_error", Books, "An addon could not build this page. Try again later or ask an admin."), await FailureAsync(english));
    }

    private static async Task<(string Code, string AddonId, string Detail)> FailureAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (problem["code"]!.GetValue<string>(), problem["addonId"]!.GetValue<string>(), problem["detail"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_slot_section_later_than_five_seconds_is_left_out(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Host.AddonAsync(HttpMethod.Put, Books, "switches/slow")).StatusCode);

        var item = await scene.Kit.GetAsync($"item/{scene.Book}", KitCatalogue.Primitive, scene.Admin, "en");

        Assert.Equal(["header", $"{Books}:about", $"{Books}:shelf", "details", $"{Books}:notes"], Ids(item));
    }
}

/// <summary>
/// <c>test/host-names-addon/{id}</c>: host content (no addon owner) with a section on the books addon's own
/// <c>details</c>, which the guard must remove, next to a host source section and a text section, both kept.
/// </summary>
internal sealed class HostNamesAddonRoute : IViewRoute
{
    public const string Prefix = "test/host-names-addon";
    public const string EmptyText = "No entries";

    public string Pattern => Prefix + "/{id:guid}";

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        var id = request.Id();
        var empty = ViewBlocks.Text(EmptyText);
        ViewSection Sourced(string sectionId, string operation, string url) =>
            ViewBlocks.Section(sectionId, ViewBlocks.Text(PropValue.Bind("title")),
                data: new SectionData { Model = "ItemCard", Source = new DataSource { Operation = operation, Url = url } }, empty: empty);
        return Task.FromResult<ViewDocument?>(request.Document("Host", ViewKind.Page,
        [
            Sourced("details", "org.example.books:details", $"/api/v1/addons/org.example.books/books/{id:D}/details"),
            Sourced("children", "getItemChildren", $"/api/v1/items/{id:D}/children"),
            ViewBlocks.Section("note", ViewBlocks.Text("Host text")),
        ]));
    }
}
