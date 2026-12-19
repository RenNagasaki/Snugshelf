using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Requests;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Routes.Browse;
using static Snugshelf.IntegrationTests.Views.Routes.Browse.HomeViewTests;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Views.Routes.Browse;

/// <summary>
/// The routes <c>discover</c>, <c>discover/{kind}/{catalogueId}</c>, the request sheet and <c>requests</c> (VIEWS.md 8.2,
/// 8.4 requests example, plan T9): kit rules, store policy and admin field rule, advanced request fields. Both providers.
/// </summary>
public sealed class DiscoverViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(RequestRig Rig, ViewTestKit Kit, KitUser Jane, KitUser Bob, KitUser Admin, Guid RequestId);

    /// <summary>
    /// A standard target HD and a 4K target UHD; jane (4K, auto-approve, advanced right) has a 4K request of The Matrix (603) sent with overrides and downloading at
    /// 40 %; bob may request standard only; The Matrix is a popular movie.
    /// </summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var rig = await RequestRig.StartAsync(kind, postgres);
        var instance = await rig.InstanceAsync(ArrKind.Radarr, "radarr4k.test");
        await rig.TargetAsync(instance, new
        {
            name = "UHD", is4K = true, isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 },
            minimumAvailability = ArrMinimumAvailability.InCinemas, searchOnAdd = true,
        });
        await rig.RadarrAsync();
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var jane = await rig.UserAsync("jane", u => (u.CanRequest4K, u.AutoApprove4K, u.CanRequestAdvanced) = (true, true, true), movies);
        var bob = await rig.UserAsync("bob", u => u.CanRequest = true, movies);
        rig.Tmdb.Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}]}""");
        var request = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(jane,
            new { kind = "movie", catalogueId = "tmdb:603", is4K = true, qualityProfileId = 9, rootFolderPath = "/movies", tags = new[] { 3 } }));
        var row = await rig.RowAsync(request.Id);
        rig.Scenario("radarr4k.test").Queue.Add(new JsonObject { ["id"] = 1, ["movieId"] = ArrRows.EntryOf(row), ["size"] = 1000, ["sizeleft"] = 600 });
        await rig.Sync.RunAsync(Ct);
        var kit = await ViewTestKit.CreateAsync(rig.Running.Host, rig.Running.Client, TestAuth.User(jane));
        return new Scene(rig, kit, new KitUser(jane, false), new KitUser(bob, false), new KitUser(rig.AdminId, true), request.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Requests_lists_only_own_requests_and_under_apple_carries_the_values_of_the_example(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;

        var documents = await scene.Kit.AssertRouteAsync(RequestsViewRoute.Route, scene.Jane);
        var apple = documents[KitCatalogue.Apple];
        Assert.Equal("Meine Anfragen", apple["title"]!.GetValue<string>());
        var mine = Section(apple, RequestsViewRoute.MineSection);
        var card = mine["block"]!["item"]!["children"]![0]!;
        Assert.Equal(("list", "requestCard", "labels.status", "labels.quality"),
            (mine["block"]!["type"]!.GetValue<string>(), card["type"]!.GetValue<string>(),
             card["props"]!["status"]!["$bind"]!.GetValue<string>(), card["props"]!["quality"]!["$bind"]!.GetValue<string>()));
        var withdraw = mine["block"]!["item"]!["children"]![1]!["action"]!;
        Assert.Equal(("cancelRequest", "DELETE", "view.actions.cancel.url", "Diese Anfrage zurückziehen?", RequestsViewRoute.MineSection),
            (withdraw["operation"]!.GetValue<string>(), withdraw["method"]!.GetValue<string>(), withdraw["url"]!["$bind"]!.GetValue<string>(),
             withdraw["confirm"]!["message"]!.GetValue<string>(), withdraw["then"]!["sections"]![0]!.GetValue<string>()));
        Assert.Equal(("listRequests", "/api/v1/requests?page=1"),
            (mine["data"]!["source"]!["operation"]!.GetValue<string>(), mine["data"]!["source"]!["url"]!.GetValue<string>()));
        Assert.Equal(["request-changed", "user-language"], mine["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        var entry = mine["data"]!["items"]!.AsArray().Single()!;
        Assert.Equal(("The Matrix", "sent", true, false),
            (entry["title"]!.GetValue<string>(), entry["status"]!.GetValue<string>(), entry["is4K"]!.GetValue<bool>(), entry["targetFallback"]!.GetValue<bool>()));
        foreach (var field in new[] { "targetId", "targetName", "qualityProfileId", "rootFolderPath", "tags", "failureCode", "progress" })
            Assert.True(entry[field] is null, $"{field}: {entry[field]?.ToJsonString()}");
        Assert.Equal(("Angefragt", "4K"), (entry["labels"]!["status"]!.GetValue<string>(), entry["labels"]!["quality"]!.GetValue<string>()));
        Assert.Null(entry["view"]!["actions"]);

        var full = Section(documents[KitCatalogue.Full], RequestsViewRoute.MineSection)["data"]!["items"]![0]!;
        Assert.Equal((0.4, "Gesendet"), (full["progress"]!.GetValue<double>(), full["labels"]!["status"]!.GetValue<string>()));
        Assert.Null(full["targetName"]);

        var admin = await scene.Kit.AssertRouteAsync(RequestsViewRoute.Route, scene.Admin);
        var adminMine = Section(admin[KitCatalogue.Full], RequestsViewRoute.MineSection);
        Assert.Empty(adminMine["data"]!["items"]!.AsArray());
        Assert.Equal("Du hast noch nichts angefragt.", adminMine["empty"]!["props"]!["title"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admin_on_a_client_without_the_admin_capability_sees_no_request_target_values(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        using var own = await rig.AsAdminAsync(HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:550", is4K = true, qualityProfileId = 9 });
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        var withoutAdmin = Section(await scene.Kit.GetAsync(RequestsViewRoute.Route, KitCatalogue.Primitive, scene.Admin), RequestsViewRoute.MineSection);
        var entry = withoutAdmin["data"]!["items"]!.AsArray().Single()!;
        Assert.Equal("Fight Club", entry["title"]!.GetValue<string>());
        Assert.Equal((null, null, null, null, null, false),
            (entry["targetId"]?.ToJsonString(), entry["targetName"]?.ToJsonString(), entry["qualityProfileId"]?.ToJsonString(),
             entry["rootFolderPath"]?.ToJsonString(), entry["tags"]?.ToJsonString(), entry["targetFallback"]!.GetValue<bool>()));
        var withAdmin = Section(await scene.Kit.GetAsync(RequestsViewRoute.Route, KitCatalogue.Full, scene.Admin), RequestsViewRoute.MineSection);
        Assert.Equal(9, withAdmin["data"]!["items"]![0]!["qualityProfileId"]!.GetValue<int>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_and_the_title_page_pass_the_kit_and_carry_the_store_policy(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;

        var discover = await scene.Kit.AssertRouteAsync(DiscoverViewRoute.Route, scene.Jane);
        var popular = Section(discover[KitCatalogue.Full], "movies-popular");
        Assert.Equal("Filme: Beliebt", popular["title"]!.GetValue<string>());
        Assert.Equal("/api/v1/discover?category=movies&list=popular&kind=movie&page=1", popular["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Equal(SearchViewRoute.FieldSection, SectionIds(discover[KitCatalogue.Full])[0]);
        Assert.Equal(RequestsViewRoute.Route, discover[KitCatalogue.Full]["toolbar"]![0]!["action"]!["route"]!.GetValue<string>());
        var appleState = Section(discover[KitCatalogue.Apple], "movies-popular")["data"]!["items"]![0]!["availability"]!["uhd"]!;
        Assert.Equal(("requested", null), (appleState["state"]!.GetValue<string>(), appleState["progress"]?.ToJsonString()));

        var title = await scene.Kit.AssertRouteAsync("discover/movie/tmdb:603", scene.Jane);
        var page = title[KitCatalogue.Full];
        Assert.Equal("The Matrix", page["title"]!.GetValue<string>());
        Assert.Equal([DiscoverTitleViewRoute.HeaderSection, DiscoverTitleViewRoute.ActionsSection], SectionIds(page));
        var buttons = Section(page, DiscoverTitleViewRoute.ActionsSection)["block"]!["children"]!.AsArray();
        Assert.Equal(["Anfragen", "Merkregal"], buttons.Select(b => b!["props"]!["label"]!.GetValue<string>()));
        Assert.Equal("discover/movie/tmdb:603/request", buttons[0]!["action"]!["route"]!.GetValue<string>());
        Assert.Equal(("addWish", "removeWish"), (buttons[1]!["action"]!["on"]!["operation"]!.GetValue<string>(), buttons[1]!["action"]!["off"]!["operation"]!.GetValue<string>()));

        var bobPage = await scene.Kit.GetAsync("discover/movie/tmdb:603", KitCatalogue.Full, scene.Bob);
        Assert.Equal(["Anfragen", "Merkregal"], Section(bobPage, DiscoverTitleViewRoute.ActionsSection)["block"]!["children"]!.AsArray()
            .Select(b => b!["props"]!["label"]!.GetValue<string>()));

        foreach (var route in new[] { "discover/film/603", "discover/movie/abc", "discover/movie/tmdb:603/request/x", "discover/movie/603", "discover/movie/603/request",
                     "discover/movie/tmdb:abc", "discover/movie/other:603", "discover/movie/other:603/request" })
        {
            using var bad = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.Jane.Auth);
            Assert.Equal(HttpStatusCode.NotFound, bad.StatusCode);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_own_request_can_be_withdrawn_from_the_title_page(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(scene.Bob.Id, new { kind = "movie", catalogueId = "tmdb:550", is4K = false }));
        Assert.Equal(MediaRequestStatus.Pending, pending.Status);

        var page = (await scene.Kit.AssertRouteAsync("discover/movie/tmdb:550", scene.Bob))[KitCatalogue.Full];
        var withdraw = Section(page, DiscoverTitleViewRoute.ActionsSection)["block"]!["children"]!.AsArray().Last()!;
        Assert.Equal("Anfrage zurückziehen", withdraw["props"]!["label"]!.GetValue<string>());
        Assert.Equal(("cancelRequest", "DELETE", $"/api/v1/requests/{pending.Id}", "Die Anfrage für Fight Club zurückziehen?"),
            (withdraw["action"]!["operation"]!.GetValue<string>(), withdraw["action"]!["method"]!.GetValue<string>(),
             withdraw["action"]!["url"]!.GetValue<string>(), withdraw["action"]!["confirm"]!["message"]!.GetValue<string>()));
        var janePage = await scene.Kit.GetAsync("discover/movie/tmdb:550", KitCatalogue.Full, scene.Jane);
        Assert.DoesNotContain("Anfrage zurückziehen", janePage.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_title_page_offers_withdraw_for_exactly_the_own_pending_and_failed_requests_of_the_title_also_past_the_first_page(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var older = RequestRig.Start.AddDays(-1);
        var pending = await rig.AddRowAsync(scene.Bob.Id, r => (r.Status, r.CatalogueKey, r.CreatedAt) = (MediaRequestStatus.Pending, "550", older));
        var failed = await rig.AddRowAsync(scene.Bob.Id, r => (r.Status, r.CatalogueKey, r.CreatedAt) = (MediaRequestStatus.Failed, "550", older));
        await rig.AddRowAsync(scene.Bob.Id, r => (r.Status, r.CatalogueKey, r.CreatedAt) = (MediaRequestStatus.Approved, "550", older));
        await rig.AddRowAsync(scene.Bob.Id, r => (r.Status, r.CatalogueKey, r.CreatedAt) = (MediaRequestStatus.Pending, "551", older));
        await rig.AddRowAsync(scene.Bob.Id, r => (r.Kind, r.Status, r.CatalogueKey, r.CreatedAt) = (DiscoverKind.Show, MediaRequestStatus.Pending, "550", older));
        var janes = await rig.AddRowAsync(scene.Jane.Id, r => (r.Status, r.CatalogueKey, r.CreatedAt) = (MediaRequestStatus.Pending, "550", older));
        for (var i = 0; i < 50; i++)
            await rig.AddRowAsync(scene.Bob.Id, r => (r.Status, r.CatalogueKey) = (MediaRequestStatus.Approved, "1"));

        static List<string> Withdraws(JsonObject page) =>
            [.. Section(page, DiscoverTitleViewRoute.ActionsSection)["block"]!["children"]!.AsArray()
                .Where(b => b!["action"]?["operation"]?.GetValue<string>() == "cancelRequest")
                .Select(b => b!["action"]!["url"]!.GetValue<string>())];
        var bob = (await scene.Kit.AssertRouteAsync("discover/movie/tmdb:550", scene.Bob))[KitCatalogue.Full];
        Assert.Equal(new[] { $"/api/v1/requests/{pending.Id}", $"/api/v1/requests/{failed.Id}" }.Order(), Withdraws(bob).Order());
        Assert.Equal([$"/api/v1/requests/{janes.Id}"], Withdraws(await scene.Kit.GetAsync("discover/movie/tmdb:550", KitCatalogue.Full, scene.Jane)));
        Assert.Empty(Withdraws(await scene.Kit.GetAsync("discover/movie/tmdb:550", KitCatalogue.Full, scene.Admin)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Requests_offer_withdraw_only_on_own_pending_requests_and_it_withdraws(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(scene.Bob.Id, new { kind = "movie", catalogueId = "tmdb:550", is4K = false }));

        var bob = Section((await scene.Kit.AssertRouteAsync(RequestsViewRoute.Route, scene.Bob))[KitCatalogue.Full], RequestsViewRoute.MineSection);
        var jane = Section(await scene.Kit.GetAsync(RequestsViewRoute.Route, KitCatalogue.Full, scene.Jane), RequestsViewRoute.MineSection);

        var entry = Assert.Single(bob["data"]!["items"]!.AsArray())!;
        Assert.Equal((pending.Id.ToString(), $"/api/v1/requests/{pending.Id}"),
            (entry["id"]!.GetValue<string>(), entry["view"]!["actions"]!["cancel"]!["url"]!.GetValue<string>()));
        Assert.Null(Assert.Single(jane["data"]!["items"]!.AsArray())!["view"]!["actions"]);

        using var withdraw = await rig.AsUserAsync(scene.Bob.Id, HttpMethod.Delete, entry["view"]!["actions"]!["cancel"]!["url"]!.GetValue<string>()["/api/v1".Length..]);
        Assert.Equal(HttpStatusCode.NoContent, withdraw.StatusCode);
        var after = Section(await scene.Kit.GetAsync(RequestsViewRoute.Route, KitCatalogue.Full, scene.Bob), RequestsViewRoute.MineSection);
        Assert.Empty(after["data"]!["items"]!.AsArray());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_sheet_of_movie_tmdb_603_submits_the_catalogue_id(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;

        var sheet = (await scene.Kit.AssertRouteAsync("discover/movie/tmdb:603/request", scene.Bob))[KitCatalogue.Full];

        Assert.Equal("The Matrix anfragen", sheet["title"]!.GetValue<string>());
        var form = Section(sheet, RequestSheetViewRoute.FormSection)["block"]!;
        Assert.Equal(("createRequest", "/api/v1/requests"), (form["action"]!["operation"]!.GetValue<string>(), form["action"]!["url"]!.GetValue<string>()));
        Assert.Equal("""{"kind":"movie","catalogueId":"tmdb:603","is4K":false}""", form["props"]!["values"]!.ToJsonString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_sheet_carries_advanced_fields_only_for_an_admin_capable_admin_and_never_under_apple(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        static IReadOnlyList<string> Fields(JsonObject document) =>
            [.. Section(document, RequestSheetViewRoute.FormSection)["block"]!["children"]!.AsArray().Select(f => f!["props"]!["name"]!.GetValue<string>())];
        string[] advanced = ["targetId", "qualityProfileId", "rootFolderPath", "tags"];

        var admin = await scene.Kit.AssertRouteAsync("discover/movie/tmdb:550/request", scene.Admin);
        var full = admin[KitCatalogue.Full];
        Assert.Equal("sheet", full["kind"]!.GetValue<string>());
        Assert.Equal("Fight Club anfragen", full["title"]!.GetValue<string>());
        Assert.Equal(["is4K", .. advanced], Fields(full));
        var form = Section(full, RequestSheetViewRoute.FormSection)["block"]!;
        Assert.Equal(("requestForm", "createRequest", "POST", "/api/v1/requests"),
            (form["type"]!.GetValue<string>(), form["action"]!["operation"]!.GetValue<string>(), form["action"]!["method"]!.GetValue<string>(),
             form["action"]!["url"]!.GetValue<string>()));
        Assert.Equal(("movie", "tmdb:550", false),
            (form["props"]!["values"]!["kind"]!.GetValue<string>(), form["props"]!["values"]!["catalogueId"]!.GetValue<string>(), form["props"]!["values"]!["is4K"]!.GetValue<bool>()));
        Assert.Equal("HD (Vorgabe)", Section(full, RequestSheetViewRoute.FormSection)["block"]!["children"]![1]!["props"]!["options"]![0]!["label"]!.GetValue<string>());
        foreach (var catalogue in new[] { KitCatalogue.Apple, KitCatalogue.Tv, KitCatalogue.Primitive })
            Assert.Equal(["is4K"], Fields(admin[catalogue]));

        var jane = await scene.Kit.AssertRouteAsync("discover/movie/tmdb:550/request", scene.Jane);
        Assert.Equal(["is4K"], Fields(jane[KitCatalogue.Full]));
        var bob = await scene.Kit.GetAsync("discover/movie/tmdb:550/request", KitCatalogue.Full, scene.Bob);
        Assert.Empty(Fields(bob));
        Assert.False(Section(bob, RequestSheetViewRoute.FormSection)["block"]!["props"]!["values"]!["is4K"]!.GetValue<bool>());
        await using (var db = await rig.ContextAsync())
        {
            var row = await db.Users.FindAsync([scene.Bob.Id], Ct);
            (row!.CanRequest, row.CanRequest4K) = (false, true);
            await db.SaveChangesAsync(Ct);
        }
        var uhdOnly = await scene.Kit.GetAsync("discover/movie/tmdb:550/request", KitCatalogue.Full, scene.Bob);
        Assert.Empty(Fields(uhdOnly));
        Assert.True(Section(uhdOnly, RequestSheetViewRoute.FormSection)["block"]!["props"]!["values"]!["is4K"]!.GetValue<bool>());

        await using (var db = await rig.ContextAsync())
        {
            var row = await db.Users.FindAsync([scene.Bob.Id], Ct);
            row!.CanRequest4K = false;
            await db.SaveChangesAsync(Ct);
        }
        var none = await scene.Kit.GetAsync("discover/movie/tmdb:550/request", KitCatalogue.Full, scene.Bob);
        Assert.Equal(["forbidden"], SectionIds(none));
        Assert.Equal("Du darfst diesen Titel nicht anfragen.", Section(none, "forbidden")["block"]!["props"]!["title"]!.GetValue<string>());
    }
}
