using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Kinds.Library;

namespace Snugshelf.IntegrationTests.Views.LibraryViews;

/// <summary>
/// The shelf view as the default library view of addon types (work package m8-video-addon, scope 4), with
/// <see cref="ZinesAddon"/>: a listed top-level kind and no library view of its own gets the shelf with its sub-routes and
/// the addon's library tab in the one switcher and keeps it, without that tab, while the addon is disabled until the next
/// start; a type without a listed top-level kind keeps the plain grid. Own views and types not registered at this start:
/// <see cref="AddonViewTests"/>. Both providers.
/// </summary>
public sealed class AddonShelfViewTests(PostgresFixture postgres)
{
    private const string Contrib = LoaderContributionTests.AddonId;
    private const string CoversKey = "addon:" + Contrib + ":covers";
    private const string CoversRoute = "addon/" + Contrib + "/covers";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, ViewTestKit Kit, KitUser Admin, Guid Zines, Guid Scraps, Guid Issue) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<Scene> StartAsync(DatabaseKind kind)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ZinesAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray(ZinesAddon.Zines, ZinesAddon.Scraps),
            ["engines"] = new JsonArray(Engines.PageReader),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.zines": "Zines", "libraryTypes.scraps": "Scraps" }""" }, ">=1.4 <2");
        var host = await AddonFixtures.StartAsync(db, null, ("Library:FileWatcher", "false"));
        var zines = await host.CreateLibraryAsync("Zines", ZinesAddon.Zines, host.Folder("zines"));
        var scraps = await host.CreateLibraryAsync("Scraps", ZinesAddon.Scraps, host.Folder("scraps"));
        var issue = await host.AddItemAsync(zines.Id, ItemKind.Parse("booklet"), "Issue One", file: Path.Combine(host.Folder("zines"), "one.pdf"));
        await using (var context = await host.ContextAsync())
        {
            var genre = new Genre { Name = "Punk", NameKey = "punk" };
            context.AddRange(genre, new ItemGenre { ItemId = issue.Id, GenreId = genre.Id });
            await context.SaveChangesAsync(Ct);
        }
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        return new Scene(host, kit, new KitUser(host.AdminId, true), zines.Id, scraps.Id, issue.Id);
    }

    private static List<string> Ids(JsonObject document) => [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static (string Selected, List<(string Key, string Label, string Route)> Tabs) Switcher(JsonObject section)
    {
        var props = section["block"]!["props"]!;
        return (props["selected"]!.GetValue<string>(), [.. props["tabs"]!.AsArray()
            .Select(t => (t!["key"]!.GetValue<string>(), t["label"]!.GetValue<string>(), t["route"]!.GetValue<string>()))]);
    }

    private static List<(string, string, string)> ShelfTabs(Guid library, bool browse) =>
    [
        ("start", "Start", $"library/{library}/start"),
        .. browse ? [("browse", "Browse", $"library/{library}/browse")] : Array.Empty<(string, string, string)>(),
        ("shelf", "Shelf", $"library/{library}/shelf"),
        ("collections", "Collections", $"library/{library}/collections"),
        ("genres", "Genres", $"library/{library}/genres"),
        (CoversKey, "Covers", $"library/{library}/{CoversRoute}"),
    ];

    private static async Task<HttpStatusCode> StatusAsync(Scene scene, string route, KitUser user, string? section = null)
    {
        using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, user.Auth, section: section);
        return response.StatusCode;
    }

    private static async Task DisableAsync(Scene scene, string addonId)
    {
        using var response = await scene.Host.SendAsync(HttpMethod.Put, $"/addons/{addonId}/enabled", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_shelf_route_answers_for_an_addon_type_with_the_addon_tab_once_in_the_same_switcher(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        var library = $"library/{scene.Zines}";
        var expected = ShelfTabs(scene.Zines, browse: true);

        foreach (var (sub, selected, own) in new (string, string, string[])[]
        {
            ("/browse", "browse", ["bookdb-new-books"]),
            ("/shelf", "shelf", [ShelfLibraryViewBuilder.FiltersSection, ShelfLibraryViewBuilder.GridSection]),
            ("/collections", "collections", [ShelfLibraryViewBuilder.Collections, ShelfLibraryViewBuilder.CreateSection]),
            ("/genres", "genres", ["genre-0"]),
            ("/" + CoversRoute, CoversKey, ["covers"]),
        })
        {
            var documents = await scene.Kit.AssertRouteAsync(library + sub, scene.Admin, "en");
            foreach (var catalogue in new[] { KitCatalogue.Full, KitCatalogue.Apple, KitCatalogue.Tv })
            {
                Assert.Equal(["tabs", .. own], Ids(documents[catalogue]));
                AssertSwitcher(expected, selected, Section(documents[catalogue], "tabs"));
            }
            Assert.Equal("tabs", documents[KitCatalogue.Full]["kind"]!.GetValue<string>());
            Assert.Contains("addons-changed", Section(documents[KitCatalogue.Full], "tabs")["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
            AssertSwitcher(expected, selected, await scene.Kit.GetAsync(library + sub, KitCatalogue.Full, scene.Admin, "en", section: "tabs"));
        }

        foreach (var route in new[] { library, library + "/start" })
        {
            var start = (await scene.Kit.AssertRouteAsync(route, scene.Admin, "en"))[KitCatalogue.Full];
            AssertSwitcher(expected, "start", Section(start, "tabs"));
            Assert.Contains($"recently-added-{scene.Zines}", Ids(start));
        }

        var grid = Section(await scene.Kit.GetAsync(library + "/shelf", KitCatalogue.Full, scene.Admin, "en"), ShelfLibraryViewBuilder.GridSection);
        var url = $"/api/v1/items?libraryId={scene.Zines}&kind=booklet&sort=title&limit=60";
        Assert.Equal(url, grid["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Equal([scene.Issue], grid["data"]!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        using var listed = await scene.Host.SendAsync(HttpMethod.Get, url["/api/v1".Length..]);
        Assert.Equal([scene.Issue], JsonNode.Parse(await listed.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        Assert.Equal("Punk · 1 title",
            Section(await scene.Kit.GetAsync(library + "/genres", KitCatalogue.Full, scene.Admin, "en"), "genre-0")["title"]!.GetValue<string>());

        var stranger = new KitUser(await scene.Host.AddUserAsync(), false);
        foreach (var sub in new[] { "", "/shelf", "/" + CoversRoute })
            Assert.Equal((sub, HttpStatusCode.NotFound), (sub, await StatusAsync(scene, library + sub, stranger)));
        foreach (var sub in new[] { "/bogus", $"/addon/{Contrib}/missing", $"/addon/org.example.books/covers" })
            Assert.Equal((sub, HttpStatusCode.NotFound), (sub, await StatusAsync(scene, library + sub, scene.Admin)));
    }

    private static void AssertSwitcher(List<(string, string, string)> tabs, string selected, JsonObject section)
    {
        var switcher = Switcher(section);
        Assert.Equal(tabs, switcher.Tabs);
        Assert.Equal(selected, switcher.Selected);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_catalogue_list_browse_redirects_to_start_and_the_switcher_leaves_it_out(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        await DisableAsync(scene, AddonFixture.Library.Id);

        var redirect = await scene.Kit.GetAsync($"library/{scene.Zines}/browse", KitCatalogue.Full, scene.Admin, "en");
        Assert.Equal(($"library/{scene.Zines}/start", 0), (redirect["redirect"]!.GetValue<string>(), redirect["sections"]!.AsArray().Count));
        foreach (var (sub, selected) in new[] { ("/shelf", "shelf"), ("/" + CoversRoute, CoversKey) })
        {
            var document = await scene.Kit.GetAsync($"library/{scene.Zines}{sub}", KitCatalogue.Full, scene.Admin, "en");
            AssertSwitcher(ShelfTabs(scene.Zines, browse: false), selected, Section(document, "tabs"));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Disabling_the_addon_at_runtime_keeps_the_shelf_and_drops_only_its_tab(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        await DisableAsync(scene, Contrib);
        var library = $"library/{scene.Zines}";
        var tabs = ShelfTabs(scene.Zines, browse: true).SkipLast(1).ToList();

        foreach (var (sub, selected) in new[]
        {
            ("", "start"), ("/start", "start"), ("/browse", "browse"), ("/shelf", "shelf"), ("/collections", "collections"), ("/genres", "genres"),
        })
        {
            var document = (await scene.Kit.AssertRouteAsync(library + sub, scene.Admin, "en"))[KitCatalogue.Full];
            AssertSwitcher(tabs, selected, Section(document, "tabs"));
        }

        var shelf = await scene.Kit.GetAsync(library + "/shelf", KitCatalogue.Full, scene.Admin, "en");
        Assert.Equal([scene.Issue], Section(shelf, ShelfLibraryViewBuilder.GridSection)["data"]!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(scene, $"{library}/{CoversRoute}", scene.Admin));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_type_without_a_listed_top_level_kind_keeps_the_plain_grid_under_the_host_switcher(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        var library = $"library/{scene.Scraps}";
        List<(string, string, string)> tabs = [(LibraryViewRouteBase.StartTabKey, "Start", library), (CoversKey, "Covers", $"{library}/{CoversRoute}")];

        var start = (await scene.Kit.AssertRouteAsync(library, scene.Admin, "en"))[KitCatalogue.Full];
        var covers = (await scene.Kit.AssertRouteAsync($"{library}/{CoversRoute}", scene.Admin, "en"))[KitCatalogue.Full];

        Assert.Equal(["tabs", "grid"], Ids(start));
        Assert.Equal(["tabs", "covers"], Ids(covers));
        AssertSwitcher(tabs, LibraryViewRouteBase.StartTabKey, Section(start, "tabs"));
        AssertSwitcher(tabs, CoversKey, Section(covers, "tabs"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(scene, library + "/shelf", scene.Admin));
    }
}

/// <summary>
/// Two library types without library views: <c>zines</c> (the listed <c>booklet</c> of the Library fixture, provider
/// <c>bookdb</c>) and <c>scraps</c> (only its entries are listed), each with the tab <c>covers</c>; <c>zines</c> also has the
/// tab <c>silent</c>, which never answers a document.
/// </summary>
public sealed class ZinesAddon : IAddon
{
    public const string Zines = "zines";
    public const string Scraps = "scraps";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLibraryType<ZinesType>(Zines);
        builder.AddLibraryType<ScrapsType>(Scraps);
        builder.AddLibraryTab<CoversTab>(Zines, "covers");
        builder.AddLibraryTab<NoView>(Zines, "silent");
        builder.AddLibraryTab<CoversTab>(Scraps, "covers");
    }

    public sealed class ZinesType : TestLibraryType, ILibraryType
    {
        public override string Name => Zines;

        public override IReadOnlyList<KindDescriptor> Kinds { get; } =
            [new("booklet", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader)];

        IReadOnlyList<string> ILibraryType.DefaultMetadataProviders { get; } = ["bookdb"];
    }

    public sealed class ScrapsType : TestLibraryType
    {
        public override string Name => Scraps;

        public override IReadOnlyList<KindDescriptor> Kinds { get; } =
        [
            new("scrap-box", KindRole.Series, KindFlags.None),
            new("scrap-bundle", KindRole.SeriesGroup, KindFlags.None),
            new("scrap", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader),
        ];
    }

    public sealed class CoversTab : IViewContributor
    {
        public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var block = new Block { Type = "text", V = 1, Props = ValueMap.Of(("text", "Every cover")) };
            return Task.FromResult<ViewDocument?>(request.Document("Covers", ViewKind.Page, [new ViewSection { Id = "covers", Block = block }]));
        }
    }
}
