using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;
using static Snugshelf.IntegrationTests.Views.Routes.Other.OtherJson;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary><c>settings</c> and every <c>settings/*</c> route (VIEWS.md 8.3, plan T11). Both providers.</summary>
public sealed class SettingsViewTests(PostgresFixture postgres)
{
    private static readonly (string Key, string Route)[] Tabs =
    [
        .. new[] { "account", "sections", "playback", "languages", "notifications", "appearance", "home", "sidebar", "devices", "api-keys", "self-import", "blocked", "export" }
            .Select(key => (key, "settings/" + key)),
        ("addon:snugshelf.youtube:youtube", "addon/snugshelf.youtube/settings/youtube"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Guid Id, string Name)> BlockAnotherUserAsync(ViewScene scene)
    {
        var other = await scene.Host.AddUserAsync();
        using var response = await scene.Host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{other}", null, scene.User.Id);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = await scene.Host.ContextAsync();
        return (other, await db.Users.Where(u => u.Id == other).Select(u => u.Name).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Settings_lists_every_tab_and_the_keeps_and_history_entries(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var documents = await scene.Kit.AssertRouteAsync("settings", scene.User);
        var full = documents[KitCatalogue.Full];
        Assert.Equal("tabs", full["kind"]!.GetValue<string>());
        Assert.Equal("Einstellungen", Text(full["title"]));
        var tabs = Section(full, "tabs")["block"]!["props"]!["tabs"]!.AsArray().Select(t => t!.AsObject()).ToList();
        Assert.Equal(Tabs, tabs.Select(t => (Text(t["key"]), Text(t["route"]))));
        Assert.Equal("Fächer", Text(tabs[1]["label"]));
        Assert.Equal(["keeps", "history"], Blocks(Section(full, "more")["block"]).Where(b => b["action"] is not null).Select(b => Text(b["action"]!["route"])));

        var primitive = documents[KitCatalogue.Primitive];
        Assert.Equal(Tabs.Select(t => t.Route), Blocks(Section(primitive, "tabs")["block"]).Where(b => b["action"] is not null).Select(b => Text(b["action"]!["route"])));
        var english = await scene.Kit.GetAsync("settings", KitCatalogue.Full, scene.User, "en");
        Assert.Equal("Sections", Text(Section(english, "tabs")["block"]!["props"]!["tabs"]![1]!["label"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_contact_line_shows_only_when_the_server_has_one(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var without = await scene.Kit.GetAsync("settings", KitCatalogue.Apple, scene.User);
        Assert.DoesNotContain("contact", SectionIds(without));

        await using (var db = await scene.Host.ContextAsync())
        {
            (await db.ServerSettings.SingleAsync(Ct)).AdminContact = "admin@example.org";
            await db.SaveChangesAsync(Ct);
        }

        var with = await scene.Kit.GetAsync("settings", KitCatalogue.Apple, scene.User);
        Assert.Equal(["tabs", "more", "contact"], SectionIds(with));
        Assert.Equal("Kontakt zu den Admins: admin@example.org", Text(Section(with, "contact")["block"]!["props"]!["text"]));
        var english = await scene.Kit.GetAsync("settings", KitCatalogue.Apple, scene.User, "en");
        Assert.Equal("Admin contact: admin@example.org", Text(Section(english, "contact")["block"]!["props"]!["text"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_settings_tab_passes_the_kit_and_selects_itself(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        await BlockAnotherUserAsync(scene);
        using (var created = await scene.Host.SendAsync(HttpMethod.Post, "/users/me/api-keys", new { name = "Scripts" }, scene.User.Id))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        foreach (var (key, route) in Tabs)
        {
            var documents = await scene.Kit.AssertRouteAsync(route, scene.User);
            var full = documents[KitCatalogue.Full];
            Assert.Equal("tabs", full["kind"]!.GetValue<string>());
            Assert.Equal("tabs", SectionIds(full)[0]);
            Assert.Equal(key, Text(Section(full, "tabs")["block"]!["props"]!["selected"]));
        }
        var admin = await scene.Kit.AssertRouteAsync("settings/account", scene.Admin);
        Assert.Equal(["tabs", "profile", "password", "sign-out"], SectionIds(admin[KitCatalogue.Full]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_export_is_a_handoff_to_the_account_page_for_every_client(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var document = await scene.Kit.GetAsync("settings/export", catalogue, scene.User);
            var handoff = Assert.Single(Actions(document, "handoff"));
            Assert.Equal("http://localhost/account", Text(handoff["url"]));
            Assert.Equal("Daten exportieren", Text(handoff["label"]));
            Assert.Empty(Actions(document, "openUrl"));
            Assert.Empty(Actions(document, "call"));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Change_password_is_a_handoff_to_the_account_page_for_every_client(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var document = await scene.Kit.GetAsync("settings/account", catalogue, scene.User);
            var password = Section(document, "password");
            var handoff = Assert.Single(Blocks(password["block"]).Select(b => b["action"]).OfType<JsonObject>());
            Assert.Equal(("handoff", "http://localhost/account", "Passwort ändern"), (Text(handoff["type"]), Text(handoff["url"]), Text(handoff["label"])));
            Assert.DoesNotContain("changeOwnPassword", document.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain(AllBlocks(document), b => b["props"]?["secret"]?.GetValue<bool>() == true);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_plex_sign_in_opens_the_webui_page_and_is_a_handoff_without_a_web_engine(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var full = await scene.Kit.GetAsync("settings/self-import", KitCatalogue.Full, scene.User);
        Assert.Equal("http://localhost/account/plex", Text(Assert.Single(Actions(full, "openUrl"))["url"]));
        Assert.Empty(Actions(full, "handoff"));

        var tv = await scene.Kit.GetAsync("settings/self-import", KitCatalogue.Tv, scene.User);
        Assert.Empty(Actions(tv, "openUrl"));
        var handoff = Assert.Single(Actions(tv, "handoff"));
        Assert.Equal("http://localhost/account/plex", Text(handoff["url"]));
        Assert.Equal("Bei Plex anmelden", Text(handoff["label"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Blocked_users_are_listed_over_list_own_blocks_with_a_bound_unblock_and_an_empty_state_after_unblocking(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var (other, name) = await BlockAnotherUserAsync(scene);

        var document = (await scene.Kit.AssertRouteAsync("settings/blocked", scene.User))[KitCatalogue.Full];
        Assert.Equal(["tabs", "hint", "blocked"], SectionIds(document));
        var blocked = Section(document, "blocked");
        Assert.Equal(["user-blocks", "user-language"], blocked["staleOn"]!.AsArray().Select(s => Text(s)));
        Assert.Equal(("BlockedUserView", "listOwnBlocks", "/api/v1/users/me/blocks"),
            (Text(blocked["data"]!["model"]), Text(blocked["data"]!["source"]!["operation"]), Text(blocked["data"]!["source"]!["url"])));
        var entry = Assert.Single(blocked["data"]!["items"]!.AsArray())!;
        var url = Text(entry["view"]!["actions"]!["unblock"]!["url"]);
        Assert.Equal((name, $"/api/v1/users/me/blocks/{other}"), (Text(entry["user"]!["name"]), url));
        var unblock = Assert.Single(Blocks(blocked["block"]), b => b["action"]?["operation"]?.ToString() == "unblockUser")["action"]!;
        Assert.Equal(("DELETE", "view.actions.unblock.url", "Blockierung aufheben"),
            (Text(unblock["method"]), Text(unblock["url"]!["$bind"]), Text(Assert.Single(Blocks(blocked["block"]), b => b["action"] is not null)["props"]!["label"])));

        using (var response = await scene.Host.SendAsync(HttpMethod.Delete, url["/api/v1".Length..], null, scene.User.Id))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var after = Section(await scene.Kit.GetAsync("settings/blocked", KitCatalogue.Full, scene.User), "blocked");
        Assert.Empty(after["data"]!["items"]!.AsArray());
        Assert.Equal("Du hast niemanden blockiert.", Text(after["empty"]!["props"]!["title"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Devices_and_api_keys_are_listed_over_their_operations_and_their_bound_calls_work(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        using (var created = await scene.Host.SendAsync(HttpMethod.Post, "/users/me/api-keys", new { name = "Scripts" }, scene.User.Id))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var client = scene.Host.Client;
        var full = scene.Kit.Hash(KitCatalogue.Full);

        var devices = Section(await scene.Kit.GetAsync("settings/devices", KitCatalogue.Full, scene.User), "devices");
        Assert.Equal(("DeviceView", "listOwnDevices", "/api/v1/users/me/devices"),
            (Text(devices["data"]!["model"]), Text(devices["data"]!["source"]!["operation"]), Text(devices["data"]!["source"]!["url"])));
        var device = Assert.Single(devices["data"]!["items"]!.AsArray())!;
        var raw = Assert.Single((await JsonAsync(await SendAsync(client, HttpMethod.Get, "/users/me/devices", scene.User.Auth, full, "de"))).AsArray())!;
        Assert.True(JsonNode.DeepEquals(raw, device), $"{raw.ToJsonString()} != {device.ToJsonString()}");
        Assert.False(Enriched(await JsonAsync(await SendAsync(client, HttpMethod.Get, "/users/me/devices", scene.User.Auth))));
        Assert.False(Enriched(await JsonAsync(await SendAsync(client, HttpMethod.Get, "/users/me/api-keys", scene.User.Auth))));
        Assert.Equal(($"/api/v1/users/me/devices/{Text(device["id"])}", "Scripts"), (Text(device["view"]!["actions"]!["revoke"]!["url"]), Text(device["name"])));
        var revoke = Assert.Single(Blocks(devices["block"]), b => b["action"]?["operation"]?.ToString() == "revokeOwnDevice")["action"]!;
        Assert.Equal(("DELETE", "view.actions.revoke.url"), (Text(revoke["method"]), Text(revoke["url"]!["$bind"])));

        var keys = Section(await scene.Kit.GetAsync("settings/api-keys", KitCatalogue.Full, scene.User), "keys");
        Assert.Equal(("ApiKeyView", "listApiKeys", "/api/v1/users/me/api-keys"),
            (Text(keys["data"]!["model"]), Text(keys["data"]!["source"]!["operation"]), Text(keys["data"]!["source"]!["url"])));
        var key = Assert.Single(keys["data"]!["items"]!.AsArray())!;
        var deleteUrl = Text(key["view"]!["actions"]!["delete"]!["url"]);
        Assert.Equal($"/api/v1/users/me/api-keys/{Text(key["id"])}", deleteUrl);
        var delete = Assert.Single(Blocks(keys["block"]), b => b["action"]?["operation"]?.ToString() == "deleteApiKey")["action"]!;
        Assert.Equal(("DELETE", "view.actions.delete.url"), (Text(delete["method"]), Text(delete["url"]!["$bind"])));

        foreach (var (route, section) in new[] { ("settings/devices", "devices"), ("settings/api-keys", "keys") })
        {
            using var asApiKey = await scene.Kit.SendAsync(route, KitCatalogue.Full, TestAuth.ApiKey(scene.User.Id));
            var text = await asApiKey.Content.ReadAsStringAsync(Ct);
            Assert.True(asApiKey.StatusCode == HttpStatusCode.OK, text);
            var entry = Assert.Single(Section(JsonNode.Parse(text)!.AsObject(), section)["data"]!["items"]!.AsArray())!;
            Assert.Equal("Scripts", Text(entry["name"]));
            Assert.Null(entry["view"]!["actions"]);
        }

        using (var deleted = await SendAsync(client, HttpMethod.Delete, deleteUrl, scene.User.Auth))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Section(await scene.Kit.GetAsync("settings/api-keys", KitCatalogue.Full, scene.User), "keys")["data"]!["items"]!.AsArray());
        var noDevices = Section(await scene.Kit.GetAsync("settings/devices", KitCatalogue.Full, scene.User), "devices");
        Assert.Empty(noDevices["data"]!["items"]!.AsArray());
        Assert.Equal("Noch keine Geräte.", Text(noDevices["empty"]!["props"]!["title"]));

        await using (var db = await scene.Host.ContextAsync())
        {
            db.Devices.Add(new Device { UserId = scene.User.Id, Name = "Phone", Platform = "ios", CreatedAt = ViewScene.Start.AddDays(-2), LastSeenAt = ViewScene.Start.AddHours(-1) });
            await db.SaveChangesAsync(Ct);
        }
        var phone = Assert.Single(Section(await scene.Kit.GetAsync("settings/devices", KitCatalogue.Full, scene.User), "devices")["data"]!["items"]!.AsArray())!;
        Assert.Equal(("Phone", "ios · Zuletzt gesehen vor 1 Stunde"), (Text(phone["name"]), Text(phone["labels"]!["subtitle"])));
        using (var revoked = await SendAsync(client, HttpMethod.Delete, Text(phone["view"]!["actions"]!["revoke"]!["url"]), scene.User.Auth))
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        var afterRevoke = Assert.Single(Section(await scene.Kit.GetAsync("settings/devices", KitCatalogue.Full, scene.User), "devices")["data"]!["items"]!.AsArray())!;
        Assert.Equal((Text(phone["id"]), "ios · Widerrufen gerade eben"), (Text(afterRevoke["id"]), Text(afterRevoke["labels"]!["subtitle"])));
        Assert.Null(afterRevoke["view"]!["actions"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Home_shelves_follow_the_stored_order_and_each_button_stores_the_whole_new_list(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        using (var put = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/home-shelves",
                   new { shelves = new object[] { new { key = "watchlist", on = false }, new { key = "addon:x:y", on = true }, new { key = "featured", on = true } } }, scene.User.Id))
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var section = Section(await scene.Kit.GetAsync("settings/sections", KitCatalogue.Full, scene.User), "shelves");
        Assert.Equal(["home-shelves", "user-language"], section["staleOn"]!.AsArray().Select(s => Text(s)));
        var rows = Blocks(section["block"]).Single(b => Text(b["type"]) == "sortableList")["children"]!.AsArray()
            .Select(r => Text(r!["children"]![0]!["props"]!["text"])).ToList();
        Assert.Equal(["Merkregal", "Auf deinem Regal", "Griffbereit", "Empfohlen für dich", "Frisch eingeräumt", "Überrasch mich", "Nächste Folge", "Bald gelöscht"], rows);

        static IEnumerable<string> Keys(JsonNode body) => body["shelves"]!.AsArray().Select(s => $"{s!["key"]}:{s["on"]}");
        var show = Blocks(section["block"]).Single(b => b["props"]?["label"]?.ToString() == "Merkregal einblenden")["action"]!;
        Assert.Equal("setOwnHomeShelves", Text(show["operation"]));
        Assert.Equal("PUT", Text(show["method"]));
        Assert.Equal(["watchlist:true", "addon:x:y:true", "featured:true", "continue-watching:true", "recommendations:true", "recently-added:true", "surprise:true", "next-up:true", "soon-deleted:true"],
            Keys(show["body"]!));
        var down = Blocks(section["block"]).Single(b => b["props"]?["label"]?.ToString() == "Merkregal nach unten")["action"]!;
        Assert.Equal(["addon:x:y:true", "watchlist:false", "featured:true", "continue-watching:true", "recommendations:true", "recently-added:true", "surprise:true", "next-up:true", "soon-deleted:true"],
            Keys(down["body"]!));
        Assert.DoesNotContain(Blocks(section["block"]), b => b["props"]?["label"]?.ToString() == "Merkregal nach oben");
        Assert.DoesNotContain(Blocks(section["block"]), b => b["props"]?["label"]?.ToString() == "Bald gelöscht nach unten");

        using (var apply = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/home-shelves", new { shelves = down["body"]!["shelves"] }, scene.User.Id))
            Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        var moved = Section(await scene.Kit.GetAsync("settings/sections", KitCatalogue.Full, scene.User), "shelves");
        Assert.Contains(Blocks(moved["block"]), b => b["props"]?["label"]?.ToString() == "Merkregal nach oben");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_sidebar_tab_lists_the_root_entries_and_moves_them(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var section = Section(await scene.Kit.GetAsync("settings/sidebar", KitCatalogue.Full, scene.User), "entries");
        var rows = Blocks(section["block"]).Single(b => Text(b["type"]) == "sortableList")["children"]!.AsArray()
            .Select(r => Text(r!["children"]![0]!["props"]!["text"])).ToList();
        Assert.Equal("Für dich", rows[0]);
        Assert.Contains("Filme", rows);
        Assert.DoesNotContain("Privat", rows);

        var up = Blocks(section["block"]).Single(b => b["props"]?["label"]?.ToString() == "Filme nach oben")["action"]!;
        Assert.Equal("setOwnSidebarOrder", Text(up["operation"]));
        var order = up["body"]!["order"]!.AsArray().Select(k => Text(k)).ToList();
        Assert.Equal($"library:{scene.MoviesId}", order[0]);
        Assert.Equal("home", order[1]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Link_and_about_pass_the_kit(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var link = await scene.Kit.AssertRouteAsync("link", scene.User);
        var signIn = Section(link[KitCatalogue.Full], "code")["block"]!;
        Assert.Equal("qrSignIn", Text(signIn["type"]));
        Assert.Equal("lookupDeviceCode", Text(signIn["action"]!["operation"]));
        Assert.Equal(["approveDeviceCode", "denyDeviceCode"],
            Actions(link[KitCatalogue.Full], "submit").Select(a => Text(a["operation"])).Where(o => o != "lookupDeviceCode"));
        Assert.Equal("form", Text(Section(link[KitCatalogue.Primitive], "code")["block"]!["type"]));

        var about = await scene.Kit.AssertRouteAsync("about", scene.User);
        Assert.Equal("Über Snugshelf", Text(about[KitCatalogue.Full]["title"]));
        Assert.Equal("http://localhost/about", Text(Single(about[KitCatalogue.Tv], "handoff", "Lizenzen der Drittsoftware")["url"]));
        Assert.Empty(Actions(about[KitCatalogue.Tv], "openUrl"));
        Assert.Equal("http://localhost/about", Text(Single(about[KitCatalogue.Full], "openUrl", "Lizenzen der Drittsoftware")["url"]));
    }

    private static JsonObject Single(JsonObject document, string type, string label) =>
        AllBlocks(document).Single(b => b["action"]?["type"]?.ToString() == type && (b["props"]?["label"]?.ToString() == label || b["a11y"]?["label"]?.ToString() == label))["action"]!.AsObject();
}
