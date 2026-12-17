using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Catalogue;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Engine;

namespace Snugshelf.IntegrationTests.Views.Engine;

/// <summary>
/// <c>getRootView</c>, <c>getView</c>, <c>getViewSection</c> (VIEWS.md 3, D163, plan T8): catalogue errors, query rules,
/// 404 for unknown, malformed and hidden routes, the ETag over body, language and catalogue hash, the runtime URL guard,
/// absolute hand-off URLs and the core item and library views through the kit. Both providers.
/// </summary>
public sealed class ViewEndpointTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Status, string? Code)> CodeAsync(HttpResponseMessage response)
    {
        var (status, code, _) = await ProblemAsync(response);
        return (status, code);
    }

    private static async Task<(int Status, string? Code, JsonObject? Body)> ProblemAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        var body = text.Length == 0 ? null : JsonNode.Parse(text) as JsonObject;
        return ((int)response.StatusCode, body?["code"]?.GetValue<string>(), body);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_header_the_answer_is_400_and_an_unknown_hash_is_409(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var route = $"item/{scene.Arrival.Id}";

        using var none = await scene.Kit.SendAsync(route, null, scene.User.Auth);
        Assert.Equal((400, "view.catalogue_required"), await CodeAsync(none));
        using var noneRoot = await scene.Kit.SendAsync("root", null, scene.User.Auth);
        Assert.Equal((400, "view.catalogue_required"), await CodeAsync(noneRoot));

        var known = scene.Kit.Hash(KitCatalogue.Full);
        var unknown = known[..^1] + (known[^1] == '0' ? '1' : '0');
        using var stale = await scene.Kit.SendAsync(route, null, scene.User.Auth, catalogueHash: unknown);
        Assert.Equal((409, "catalogue.unknown"), await CodeAsync(stale));
        using var staleSection = await scene.Kit.SendAsync(route, null, scene.User.Auth, section: "header", catalogueHash: unknown);
        Assert.Equal((409, "catalogue.unknown"), await CodeAsync(staleSection));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_catalogue_without_a_served_format_gets_406_with_the_minimum_client_version(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        await scene.RestartAsync(s => s.AddSingleton<IViewFormats>(new ViewFormats([2], new Dictionary<string, string> { ["web"] = "2.0.0" })));

        using var response = await scene.Kit.SendAsync($"item/{scene.Arrival.Id}", KitCatalogue.Full, scene.User.Auth);
        var (status, code, body) = await ProblemAsync(response);
        Assert.Equal((406, "view.format_unsupported"), (status, code));
        Assert.Equal("2.0.0", body!["minClientVersion"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Query_parameters_other_than_one_route_are_400(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var route = $"item/{scene.Arrival.Id}";

        using var extra = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, rawQuery: "sort=title");
        Assert.Equal((400, "request.invalid"), await CodeAsync(extra));
        using var twice = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, rawQuery: "route=home");
        Assert.Equal((400, "request.invalid"), await CodeAsync(twice));
        using var rootQuery = await scene.Kit.SendAsync("root", KitCatalogue.Full, scene.User.Auth, rawQuery: "route=root");
        Assert.Equal((400, "request.invalid"), await CodeAsync(rootQuery));

        using var missing = new HttpRequestMessage(HttpMethod.Get, "/api/v1/views");
        missing.Headers.Authorization = scene.User.Auth;
        missing.Headers.Add(ClientCatalogueContext.HeaderName, scene.Kit.Hash(KitCatalogue.Full));
        using var noRoute = await scene.Host.Client.SendAsync(missing, Ct);
        Assert.Equal((400, "request.invalid"), await CodeAsync(noRoute));

        using var withQuery = await scene.Kit.SendAsync($"library/{scene.MoviesId}?sort=title", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.OK, withQuery.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_malformed_and_hidden_routes_are_404_on_view_and_section(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        string[] routes =
        [
            "nothing/here", "item", "item/not-a-guid", $"item/{scene.Arrival.Id}/extra", "item/../root", "item/%2e%2e", $"item/{Guid.CreateVersion7()}",
            $"item/{scene.Secret.Id}", $"library/{scene.HiddenId}", $"library/{scene.HiddenId}/shelf", "", "/root", new string('a', 2100),
        ];
        foreach (var route in routes)
        {
            using var view = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth);
            var expected = route.Length == 0 ? (400, "request.invalid") : (404, ViewErrors.NotFound);
            Assert.True((await CodeAsync(view)) == expected, $"view '{route[..Math.Min(40, route.Length)]}': {(int)view.StatusCode}");
        }
        using var hiddenSection = await scene.Kit.SendAsync($"item/{scene.Secret.Id}", KitCatalogue.Full, scene.User.Auth, section: "header");
        Assert.Equal((404, ViewErrors.NotFound), await CodeAsync(hiddenSection));
        using var unknownSection = await scene.Kit.SendAsync($"item/{scene.Arrival.Id}", KitCatalogue.Full, scene.User.Auth, section: "nothing");
        Assert.Equal((404, ViewErrors.NotFound), await CodeAsync(unknownSection));

        using var adminSees = await scene.Kit.SendAsync($"item/{scene.Secret.Id}", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.OK, adminSees.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_old_id_of_a_merged_item_is_404(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var duplicate = await scene.Host.AddItemAsync(scene.MoviesId, VideoKinds.Movie, "Arrival");
        using (var before = await scene.Kit.SendAsync($"item/{duplicate.Id}", KitCatalogue.Full, scene.User.Auth))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        await using (var db = await scene.Host.ContextAsync())
        {
            db.Items.Remove(db.Items.Single(i => i.Id == duplicate.Id));
            await db.SaveChangesAsync(Ct);
        }

        using var view = await scene.Kit.SendAsync($"item/{duplicate.Id}", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal((404, ViewErrors.NotFound), await CodeAsync(view));
        using var section = await scene.Kit.SendAsync($"item/{duplicate.Id}", KitCatalogue.Full, scene.User.Auth, section: "header");
        Assert.Equal((404, ViewErrors.NotFound), await CodeAsync(section));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_etag_covers_language_catalogue_hash_and_image_window_and_revalidates_with_304(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var route = $"item/{scene.Arrival.Id}";
        var twin = ViewTestKit.Body(KitCatalogue.Full);
        twin["client"]!["name"] = "kit-full-twin";
        using var register = CatalogueSamples.Register(CatalogueSamples.Bytes(twin), scene.User.Auth);
        using var registered = await scene.Host.Client.SendAsync(register, Ct);
        var twinHash = JsonNode.Parse(await registered.Content.ReadAsStringAsync(Ct))!["hash"]!.GetValue<string>();
        Assert.NotEqual(scene.Kit.Hash(KitCatalogue.Full), twinHash);

        using var de = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de");
        using var en = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "en");
        using var twinDe = await scene.Kit.SendAsync(route, null, scene.User.Auth, "de", catalogueHash: twinHash);
        foreach (var response in new[] { de, en, twinDe })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(["Accept-Language", "Snugshelf-Catalogue"], response.Headers.Vary.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries)).Order());
            Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true, NoStore: false, MaxAge: null });
        }
        var etagDe = de.Headers.ETag!;
        Assert.Equal(await de.Content.ReadAsStringAsync(Ct), await twinDe.Content.ReadAsStringAsync(Ct));
        Assert.NotEqual(etagDe.Tag, twinDe.Headers.ETag!.Tag);
        Assert.NotEqual(etagDe.Tag, en.Headers.ETag!.Tag);
        Assert.Contains("?st=", await de.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        using var same = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de", ifNoneMatch: etagDe);
        Assert.Equal(HttpStatusCode.NotModified, same.StatusCode);
        Assert.Equal(etagDe.Tag, same.Headers.ETag!.Tag);
        using var otherLanguage = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "en", ifNoneMatch: etagDe);
        Assert.Equal(HttpStatusCode.OK, otherLanguage.StatusCode);
        using var section = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de", section: "header");
        var sectionEtag = section.Headers.ETag!;
        using var sectionAgain = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de", section: "header", ifNoneMatch: sectionEtag);
        Assert.Equal(HttpStatusCode.NotModified, sectionAgain.StatusCode);

        scene.Time.Advance(TimeSpan.FromHours(6));
        using var nextWindow = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de", ifNoneMatch: etagDe);
        Assert.Equal(HttpStatusCode.OK, nextWindow.StatusCode);
        Assert.NotEqual(etagDe.Tag, nextWindow.Headers.ETag!.Tag);
        using var nextSection = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth, "de", section: "header", ifNoneMatch: sectionEtag);
        Assert.Equal(HttpStatusCode.OK, nextSection.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_runtime_guard_removes_sources_and_actions_that_are_no_operation_and_handoffs_become_absolute(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => s.AddSingleton<IViewRoute, GuardTestRoute>());
        var document = await scene.Kit.GetAsync($"test/guard/{scene.Arrival.Id}", KitCatalogue.Full, scene.User);

        Assert.Equal(["header", "actions"], document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        var buttons = document["sections"]![1]!["block"]!["children"]!.AsArray();
        Assert.Equal(["Good", "Web", "Listen"], buttons.Select(b => b!["props"]!["label"]!.GetValue<string>()));
        Assert.Equal(new Uri(scene.Host.Client.BaseAddress!, GuardTestRoute.HandoffPath).ToString(), buttons[1]!["action"]!["url"]!.GetValue<string>());
        Assert.Equal("/api/v1/items/" + scene.Arrival.Id + "/state", buttons[0]!["action"]!["url"]!.GetValue<string>());
        Assert.Equal("audio-player", buttons[2]!["action"]!["engine"]!.GetValue<string>());

        var primitive = await scene.Kit.GetAsync($"test/guard/{scene.Arrival.Id}", KitCatalogue.Primitive, scene.User);
        var listen = primitive["sections"]![1]!["block"]!["children"]!.AsArray().Single(b => b!["props"]!["label"]!.GetValue<string>() == "Listen")!;
        Assert.Equal("handoff", listen["action"]!["type"]!.GetValue<string>());
        Assert.Equal(new Uri(scene.Host.Client.BaseAddress!, $"/item/{scene.Arrival.Id}").ToString(), listen["action"]!["url"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_core_item_and_library_views_pass_the_kit(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var item = await scene.Kit.AssertRouteAsync($"item/{scene.Arrival.Id}", scene.User);
        var full = item[KitCatalogue.Full];
        Assert.Equal("Arrival", full["title"]!.GetValue<string>());
        Assert.Equal(["header", "actions"], full["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        var play = full["sections"]![1]!["block"]!["children"]![0]!;
        Assert.Equal("Abspielen", play["props"]!["label"]!.GetValue<string>());
        Assert.Equal("video-player", play["action"]!["engine"]!.GetValue<string>());
        Assert.Equal(scene.Arrival.Id.ToString(), play["action"]!["params"]!["itemId"]!.GetValue<string>());
        Assert.DoesNotContain(item[KitCatalogue.Primitive].ToJsonString(), "video-player", StringComparison.Ordinal);

        var library = await scene.Kit.AssertRouteAsync($"library/{scene.MoviesId}/shelf", scene.User, "en");
        var grid = library[KitCatalogue.Full]["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == "grid")!;
        Assert.Equal(["Arrival"], grid["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal($"/api/v1/items?libraryId={scene.MoviesId}&kind=movie&sort=title&limit=60", grid["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Contains($"library-changed:{scene.MoviesId}", grid["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Contains("user-language", grid["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));

        using var unknownSub = await scene.Kit.SendAsync($"library/{scene.MoviesId}/nothing", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal((404, ViewErrors.NotFound), await CodeAsync(unknownSub));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_signed_in_user_the_answer_is_401(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/views/root");
        request.Headers.Add(ClientCatalogueContext.HeaderName, scene.Kit.Hash(KitCatalogue.Full));
        using var response = await scene.Host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
