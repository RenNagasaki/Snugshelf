using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.IntegrationTests.Views.Engine;

/// <summary>The <c>root</c> route (VIEWS.md 8.1, plan T8): kit rules, hidden libraries, sidebar order, unread badge, Discover and Administration rules. Both providers.</summary>
public sealed class RootViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<string> Keys(JsonObject document, string section) =>
        [.. document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == section)!["block"]!["children"]!.AsArray()
            .Select(b => b!["props"]!["key"]!.GetValue<string>())];

    private static JsonObject Entry(JsonObject document, string key) =>
        document["sections"]!.AsArray().SelectMany(s => s!["block"]!["children"]!.AsArray())
            .Single(b => b!["props"]!["key"]!.GetValue<string>() == key)!.AsObject();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Root_passes_the_kit_and_lists_only_visible_libraries(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var documents = await scene.Kit.AssertRouteAsync(RootViewRoute.Route, scene.User);
        var full = documents[KitCatalogue.Full];
        Assert.Equal(["home", $"library:{scene.MoviesId}", "watchlist", "favorites", "playlists", "search", "notifications"],
            Keys(full, RootViewRoute.NavigationSection).Where(k => k is not ("livetv" or "discover")));
        Assert.Equal(["settings", "about"], Keys(full, RootViewRoute.FootSection));
        var library = Entry(full, $"library:{scene.MoviesId}");
        Assert.Equal("Filme", library["props"]!["label"]!.GetValue<string>());
        Assert.Equal($"library/{scene.MoviesId}", library["action"]!["route"]!.GetValue<string>());
        Assert.Equal("Für dich", Entry(full, "home")["props"]!["label"]!.GetValue<string>());
        Assert.Equal(["sidebar-order", "notification", "library-changed", "user-language"],
            full["sections"]![0]!["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));

        foreach (var (catalogue, document) in documents)
        {
            var json = document.ToJsonString();
            Assert.False(json.Contains(scene.HiddenId.ToString(), StringComparison.OrdinalIgnoreCase), $"{catalogue}: hidden library id in {json}");
            Assert.False(json.Contains("Privat", StringComparison.Ordinal), $"{catalogue}: hidden library name in {json}");
        }

        var english = await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User, "en");
        Assert.Equal("For you", Entry(english, "home")["props"]!["label"]!.GetValue<string>());
        var admin = await scene.Kit.AssertRouteAsync(RootViewRoute.Route, scene.Admin);
        Assert.Contains($"library:{scene.HiddenId}", Keys(admin[KitCatalogue.Full], RootViewRoute.NavigationSection));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clip_library_appears_neither_in_root_nor_in_the_sidebar_settings_even_when_stored_in_the_order(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var clips = await scene.Host.CreateLibraryAsync("Clips", VideoTypeNames.Clips, scene.Host.Folder("clips"));
        using var put = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/sidebar-order",
            new { order = new[] { $"library:{clips.Id}", "home" } }, scene.Admin.Id);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var root = await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin);
        Assert.Equal(["home", $"library:{scene.MoviesId}", $"library:{scene.HiddenId}"],
            Keys(root, RootViewRoute.NavigationSection).Where(k => k == "home" || k.StartsWith("library:", StringComparison.Ordinal)));
        var sidebar = await scene.Kit.GetAsync("settings/sidebar", KitCatalogue.Full, scene.Admin);
        Assert.DoesNotContain(clips.Id.ToString(), sidebar.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(scene.MoviesId.ToString(), sidebar.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_sidebar_order_comes_first_unknown_keys_are_ignored_and_the_rest_keeps_the_default_order(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var before = Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), RootViewRoute.NavigationSection);
        using var put = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/sidebar-order",
            new { order = new[] { "search", "addon:unknown", $"library:{scene.HiddenId}", $"library:{scene.MoviesId}", "home" } }, scene.User.Id);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var after = Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), RootViewRoute.NavigationSection);
        string[] moved = ["search", $"library:{scene.MoviesId}", "home"];
        Assert.Equal([.. moved, .. before.Where(k => !moved.Contains(k))], after);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Notifications_carry_the_unread_count_as_badge_and_accessible_name(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var quiet = Entry(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), "notifications");
        Assert.Null(quiet["props"]!["badge"]);
        Assert.Equal("Benachrichtigungen", quiet["a11y"]!["label"]!.GetValue<string>());

        await using (var db = await scene.Host.ContextAsync())
        {
            foreach (var key in new[] { "a", "b" })
                db.UserNotifications.Add(new UserNotification { UserId = scene.User.Id, Kind = NotificationKinds.RequestAvailable, DedupeKey = key, CreatedAt = ViewScene.Start });
            db.UserNotifications.Add(new UserNotification
            {
                UserId = scene.User.Id, Kind = NotificationKinds.RequestAvailable, DedupeKey = "read", CreatedAt = ViewScene.Start, ReadAt = ViewScene.Start,
            });
            await db.SaveChangesAsync(Ct);
        }

        var busy = Entry(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), "notifications");
        Assert.Equal(2, busy["props"]!["badge"]!.GetValue<int>());
        Assert.Equal("Benachrichtigungen, 2 ungelesen", busy["a11y"]!["label"]!.GetValue<string>());
        var english = Entry(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User, "en"), "notifications");
        Assert.Equal("Notifications, 2 unread", english["a11y"]!["label"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Administration_shows_only_for_an_admin_on_an_admin_capable_client(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        Assert.Equal(["settings", "about", "admin"], Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin), RootViewRoute.FootSection));
        Assert.Equal("Verwaltung", Entry(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin), "admin")["props"]!["label"]!.GetValue<string>());
        foreach (var catalogue in new[] { KitCatalogue.Apple, KitCatalogue.Tv, KitCatalogue.Primitive })
            Assert.Equal(["settings", "about"], Keys(await scene.Kit.GetAsync(RootViewRoute.Route, catalogue, scene.Admin), RootViewRoute.FootSection));
        Assert.Equal(["settings", "about"], Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), RootViewRoute.FootSection));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_shows_only_with_a_catalogue_provider(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        Assert.DoesNotContain("discover", Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), RootViewRoute.NavigationSection));

        await scene.RestartAsync(s => FakeProviders.Use(s, new FakeWeb()));
        var keys = Keys(await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.User), RootViewRoute.NavigationSection);
        Assert.Equal("discover", keys[1]);
    }
}
