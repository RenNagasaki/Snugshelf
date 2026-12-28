using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// ADDONS.md 4.3 and 9.2 around the switch of the bundled <c>snugshelf.video</c>: the state between disabling and the
/// restart, and the server after enabling it again. Both providers.
/// </summary>
public sealed class VideoSwitchTests(PostgresFixture postgres)
{
    private static readonly string[] ShelfRoutes = ["", "/start", "/shelf", "/collections", "/genres"];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Until_the_restart_item_pages_are_the_core_default_library_pages_stay_and_nothing_answers_500(DatabaseKind kind)
    {
        var (host, scene) = await VideoScene.StartAsync(kind, postgres);
        await using var _ = host;
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        var admin = new KitUser(host.AdminId, Admin: true);
        var reader = new KitUser(scene.Reader, Admin: false);
        var before = await LibraryPagesAsync(kit, scene, reader);
        Assert.Equal(["header", "actions", "episodes"], await SectionsAsync(kit, $"item/{scene.Season}", reader));

        await host.SetVideoAsync(false);

        var addon = (await host.JsonAsync("/addons"))["addons"]!.AsArray().Single(a => (string)a!["id"]! == AddonFixtures.VideoId)!;
        Assert.Equal((false, true), ((bool)addon["enabled"]!, (bool)addon["restartPending"]!));
        foreach (var (item, sections) in new[]
        {
            (scene.Movie, "header,actions"), (scene.Episode, "header,actions"), (scene.Clip, "header,actions"),
            (scene.Show, "header,children"), (scene.Season, "header,children"),
        })
        {
            foreach (var user in new[] { admin, reader })
                Assert.Equal((item, sections), (item, string.Join(',', await SectionsAsync(kit, $"item/{item}", user))));
        }
        Assert.Equal(before, await LibraryPagesAsync(kit, scene, reader));

        var libraries = await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries", userId: scene.Reader));
        Assert.Equal([("Clips", true), ("Films", true), ("Movies", true), ("Shows", true)], libraries.Select(l => (l.Name, l.TypeAvailable)));
        Assert.Equal("Heat", (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{scene.Movie}", userId: scene.Reader))).Title);
        await AssertNo500Async(host, kit, scene, admin, reader);
        using var scan = await host.SendAsync(HttpMethod.Post, $"/libraries/{scene.Movies}/scan");
        Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
    }

    private static async Task<List<(string Route, string Sections)>> LibraryPagesAsync(ViewTestKit kit, VideoScene scene, KitUser user)
    {
        var pages = new List<(string, string)>();
        foreach (var library in new[] { scene.Movies, scene.Shows })
        {
            foreach (var sub in ShelfRoutes)
            {
                var sections = await SectionsAsync(kit, $"library/{library}{sub}", user);
                Assert.Equal("tabs", sections[0]);
                pages.Add(($"library/{library}{sub}", string.Join(',', sections)));
            }
        }
        return pages;
    }

    private static async Task<List<string>> SectionsAsync(ViewTestKit kit, string route, KitUser user) =>
        [.. (await kit.AssertRouteAsync(route, user, "en"))[KitCatalogue.Full]["sections"]!.AsArray().Select(s => (string)s!["id"]!)];

    private static async Task AssertNo500Async(ItemHost host, ViewTestKit kit, VideoScene scene, KitUser admin, KitUser reader)
    {
        var routes = new List<string>
        {
            "root", "home", "search?q=heat", "watchlist", "favorites", "history", "playlists", "notifications", "settings", "settings/home",
            "settings/sections", "settings/sidebar", "livetv", "about", $"library/{scene.Clips}", $"library/{scene.Films}",
        };
        routes.AddRange(scene.VideoItems.SelectMany(i => new[] { $"item/{i}", $"item/{i}/review", $"item/{i}/recommend" }));
        routes.AddRange(new[] { scene.Movies, scene.Shows }.SelectMany(l => ShelfRoutes.Append("/browse").Select(sub => $"library/{l}{sub}")));
        var calls = new List<string> { "/items", "/library-types", "/libraries", "/metadata-providers", "/search?q=heat", "/home" };
        calls.AddRange(scene.VideoLibraries.SelectMany(l => new[] { $"/libraries/{l}", $"/items?libraryId={l}", $"/libraries/{l}/collections" }));
        calls.AddRange(scene.VideoItems.SelectMany(i => new[] { $"/items/{i}", $"/items/{i}/children", $"/items/{i}/similar", $"/items/{i}/extras" }));
        var failed = new List<string>();
        foreach (var user in new[] { admin, reader })
        {
            foreach (var route in routes)
            {
                foreach (var catalogue in Enum.GetValues<KitCatalogue>())
                {
                    using var response = await kit.SendAsync(route, catalogue, user.Auth);
                    if (response.StatusCode >= HttpStatusCode.InternalServerError)
                        failed.Add($"{route} {catalogue}: {response.StatusCode}");
                }
            }
            foreach (var call in calls)
            {
                using var response = await host.SendAsync(HttpMethod.Get, call, userId: user.Admin ? null : user.Id);
                if (response.StatusCode >= HttpStatusCode.InternalServerError)
                    failed.Add($"{call}: {response.StatusCode}");
            }
        }
        Assert.Empty(failed);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Enabled_again_libraries_items_states_and_pages_are_back_and_the_rule_waits_to_be_armed(DatabaseKind kind)
    {
        var (first, scene) = await VideoScene.StartAsync(kind, postgres);
        var stored = await VideoScene.StoredAsync(first, scene.Reader);
        var kit = await ViewTestKit.CreateAsync(first.Host, first.Client, TestAuth.Admin(first.AdminId));
        var reader = new KitUser(scene.Reader, Admin: false);
        var pages = await PagesAsync(kit, scene, reader);
        var rule = await first.CreateRuleAsync(new CleanupRuleInput(Name: "Old movies", Scope: CleanupScope.Movie, Action: CleanupAction.MoveToTrash,
            LibraryIds: [scene.Movies], Conditions: And(AddedOver(30))));
        Assert.False((await first.ReadAsync<CleanupRuleView>(await first.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"))).DryRun);

        var disabled = await first.RestartWithVideoAsync(false, VideoScene.Services);
        Assert.Equal(["Films"], await LibrariesAsync(disabled, scene.Reader));
        await using var host = await disabled.RestartWithVideoAsync(true, VideoScene.Services);

        Assert.Equal(["Clips", "Films", "Movies", "Shows"], await LibrariesAsync(host, scene.Reader));
        var after = await VideoScene.StoredAsync(host, scene.Reader);
        Assert.Equal(stored.Items, after.Items);
        Assert.Equal(stored.States, after.States);
        var movie = await host.JsonAsync($"/items/{scene.Movie}", scene.Reader);
        Assert.Equal(("Heat", true), ((string)movie["title"]!, (bool)movie["userState"]!["watched"]!));
        Assert.Equal(pages, await PagesAsync(kit.On(host.Host, host.Client), scene, reader));

        var waiting = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{rule.Id}"));
        Assert.Equal((true, "cleanup.rule.library_type_unavailable"), (waiting.DryRun, waiting.DryRunReason));
        var armed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        Assert.Equal((false, null), (armed.DryRun, armed.DryRunReason));
        using var scan = await host.SendAsync(HttpMethod.Post, $"/libraries/{scene.Movies}/scan");
        Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
    }

    private static async Task<List<(string Route, string Sections)>> PagesAsync(ViewTestKit kit, VideoScene scene, KitUser user)
    {
        var pages = await LibraryPagesAsync(kit, scene, user);
        foreach (var item in scene.VideoItems)
            pages.Add(($"item/{item}", string.Join(',', await SectionsAsync(kit, $"item/{item}", user))));
        return pages;
    }

    private static async Task<IEnumerable<string>> LibrariesAsync(ItemHost host, Guid user) =>
        (await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries", userId: user))).Select(l => l.Name);
}
