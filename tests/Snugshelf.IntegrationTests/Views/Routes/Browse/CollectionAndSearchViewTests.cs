using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Server.Views.Routes.Browse;
using static Snugshelf.IntegrationTests.Views.Routes.Browse.HomeViewTests;

namespace Snugshelf.IntegrationTests.Views.Routes.Browse;

/// <summary>The routes <c>collection/{id}</c> and <c>search</c> (VIEWS.md 8.2, plans T9 and T14). Both providers.</summary>
public sealed class CollectionAndSearchViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> CollectionAsync(ViewScene scene, Guid libraryId, Guid owner, params Guid[] itemIds)
    {
        using var created = await scene.Host.SendAsync(HttpMethod.Post, "/collections", new { libraryId, name = "Abend", kind = "manual", itemIds }, owner);
        var text = await created.Content.ReadAsStringAsync(Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, text);
        return JsonNode.Parse(text)!["id"]!.GetValue<Guid>();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_collection_shows_its_titles_and_offers_rename_delete_and_take_out_only_to_its_owner(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var id = await CollectionAsync(scene, scene.MoviesId, scene.User.Id, scene.Arrival.Id);

        var documents = await scene.Kit.AssertRouteAsync($"collection/{id}", scene.User);
        var full = documents[KitCatalogue.Full];
        Assert.Equal("Abend", full["title"]!.GetValue<string>());
        Assert.Equal([CollectionViewRoute.HeaderSection, CollectionViewRoute.GridSection, CollectionViewRoute.RenameSection, CollectionViewRoute.ActionsSection],
            SectionIds(full));
        var grid = Section(full, CollectionViewRoute.GridSection);
        Assert.Equal(["Arrival"], grid["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal($"/api/v1/items?collectionId={id}&limit=60", grid["data"]!["source"]!["url"]!.GetValue<string>());
        var template = grid["block"]!["item"]!;
        Assert.Equal(["itemCard", "button"], template["children"]!.AsArray().Select(b => b!["type"]!.GetValue<string>()));
        var remove = template["children"]![1]!;
        Assert.Equal(("Herausnehmen", "changeCollectionItems", "PUT", "view.actions.removeFromCollection.url", "view.actions.removeFromCollection.body.remove"),
            (remove["props"]!["label"]!.GetValue<string>(), remove["action"]!["operation"]!.GetValue<string>(), remove["action"]!["method"]!.GetValue<string>(),
             remove["action"]!["url"]!["$bind"]!.GetValue<string>(), remove["action"]!["body"]!["remove"]!["$bind"]!.GetValue<string>()));
        var removal = grid["data"]!["items"]![0]!["view"]!["actions"]!["removeFromCollection"]!;
        Assert.Equal(($"/api/v1/collections/{id}/items", scene.Arrival.Id.ToString()),
            (removal["url"]!.GetValue<string>(), Assert.Single(removal["body"]!["remove"]!.AsArray())!.GetValue<string>()));
        var delete = Section(full, CollectionViewRoute.ActionsSection)["block"]!["children"]![0]!["action"]!;
        Assert.Equal(("deleteCollection", "DELETE", $"/api/v1/collections/{id}", true),
            (delete["operation"]!.GetValue<string>(), delete["method"]!.GetValue<string>(), delete["url"]!.GetValue<string>(), delete["confirm"]!["destructive"]!.GetValue<bool>()));
        Assert.Equal("„Abend“ löschen? Die Titel bleiben im Regal.", delete["confirm"]!["message"]!.GetValue<string>());
        var rename = Section(full, CollectionViewRoute.RenameSection)["block"]!;
        Assert.Equal(("updateCollection", "PATCH", "Abend"),
            (rename["action"]!["operation"]!.GetValue<string>(), rename["action"]!["method"]!.GetValue<string>(), rename["props"]!["values"]!["name"]!.GetValue<string>()));

        var other = new KitUser(await Snugshelf.IntegrationTests.Browse.BrowseSeed.UserAsync(scene.Host, scene.MoviesId), Admin: false);
        using var foreign = await scene.Kit.SendAsync($"collection/{id}", KitCatalogue.Full, other.Auth);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var shared = await scene.Host.SendAsync(HttpMethod.Post, "/collections",
            new { libraryId = scene.MoviesId, name = "Für alle", kind = "manual", shared = true, itemIds = new[] { scene.Arrival.Id } });
        var sharedId = JsonNode.Parse(await shared.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<Guid>();
        var readOnly = await scene.Kit.GetAsync($"collection/{sharedId}", KitCatalogue.Full, scene.User);
        Assert.Equal([CollectionViewRoute.HeaderSection, CollectionViewRoute.GridSection], SectionIds(readOnly));
        var readOnlyGrid = Section(readOnly, CollectionViewRoute.GridSection);
        Assert.Equal("itemCard", readOnlyGrid["block"]!["item"]!["type"]!.GetValue<string>());
        Assert.Null(readOnlyGrid["data"]!["items"]![0]!["view"]!["actions"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_collection_of_a_hidden_library_answers_not_found(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var id = await CollectionAsync(scene, scene.HiddenId, scene.Host.AdminId, scene.Secret.Id);

        using var view = await scene.Kit.SendAsync($"collection/{id}", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, view.StatusCode);
        using var section = await scene.Kit.SendAsync($"collection/{id}", KitCatalogue.Full, scene.User.Auth, section: CollectionViewRoute.GridSection);
        Assert.Equal(HttpStatusCode.NotFound, section.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Search_shows_the_field_a_hint_results_per_kind_and_an_empty_state(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var start = (await scene.Kit.AssertRouteAsync("search", scene.User))[KitCatalogue.Full];
        Assert.Equal([SearchViewRoute.FieldSection, "hint"], SectionIds(start));
        var field = Section(start, SearchViewRoute.FieldSection)["block"]!;
        Assert.Equal(("searchField", "q", "search"),
            (field["type"]!.GetValue<string>(), field["props"]!["name"]!.GetValue<string>(), field["action"]!["route"]!.GetValue<string>()));

        var found = (await scene.Kit.AssertRouteAsync("search?q=arri", scene.User))[KitCatalogue.Full];
        Assert.Equal([SearchViewRoute.FieldSection, "movies"], SectionIds(found));
        var movies = Section(found, "movies");
        Assert.Equal(("Filme", "Arrival"), (movies["title"]!.GetValue<string>(), movies["data"]!["items"]![0]!["title"]!.GetValue<string>()));
        Assert.Equal("/api/v1/search?q=arri&limit=20", movies["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Equal("arri", Section(found, SearchViewRoute.FieldSection)["block"]!["props"]!["value"]!.GetValue<string>());

        var none = (await scene.Kit.AssertRouteAsync("search?q=secret", scene.User))[KitCatalogue.Full];
        Assert.Equal([SearchViewRoute.FieldSection, "empty"], SectionIds(none));
        Assert.Equal("Keine Treffer für „secret“.", Section(none, "empty")["block"]!["props"]!["title"]!.GetValue<string>());
        var adminHit = await scene.Kit.GetAsync("search?q=secret", KitCatalogue.Full, scene.Admin);
        Assert.Equal("Secret", Section(adminHit, "movies")["data"]!["items"]![0]!["title"]!.GetValue<string>());
    }
}
