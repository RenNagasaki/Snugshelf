using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Server.Views.Routes.Browse;

namespace Snugshelf.IntegrationTests.Views.Routes.Browse;

/// <summary>The routes <c>home</c> and <c>surprise</c> (VIEWS.md 8.2, plan T9): kit rules, home shelves order and switches, redirect and empty state. Both providers.</summary>
public sealed class HomeViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static IReadOnlyList<string> SectionIds(JsonObject document) =>
        [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    internal static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static async Task PutShelvesAsync(ViewScene scene, params object[] shelves)
    {
        using var put = await scene.Host.SendAsync(HttpMethod.Put, "/users/me/home-shelves", new { shelves }, scene.User.Id);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Home_passes_the_kit_with_featured_and_fresh_shelves_and_the_surprise_button(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var documents = await scene.Kit.AssertRouteAsync("home?seed=7", scene.User);
        var full = documents[KitCatalogue.Full];
        Assert.Equal("Für dich", full["title"]!.GetValue<string>());
        Assert.Equal(["featured", $"recently-added-{scene.MoviesId}", "surprise"], SectionIds(full));
        var fresh = Section(full, $"recently-added-{scene.MoviesId}");
        Assert.Equal("Frisch eingeräumt in Filme", fresh["title"]!.GetValue<string>());
        Assert.Equal(["Arrival"], fresh["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal("/api/v1/home?seed=7", fresh["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Equal([$"library-changed:{scene.MoviesId}", "item-state", "home-shelves", "user-blocks", "user-language"],
            fresh["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        var featured = Section(full, "featured");
        Assert.Equal("hero", featured["block"]!["type"]!.GetValue<string>());
        Assert.Equal(["item", "home-carousel", "home-shelves", "user-blocks", "user-language"], featured["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        var surpriseSection = Section(full, "surprise");
        Assert.Equal("Überrasch mich", surpriseSection["title"]!.GetValue<string>());
        Assert.Equal("Ein zufälliger Titel aus deinen Regalen", surpriseSection["block"]!["children"]![0]!["props"]!["text"]!.GetValue<string>());
        var surprise = surpriseSection["block"]!["children"]![1]!;
        Assert.Equal("surprise?seed=7", surprise["action"]!["route"]!.GetValue<string>());
        Assert.Equal("Überrasch mich", surprise["props"]!["label"]!.GetValue<string>());
        Assert.Equal("search", full["toolbar"]![0]!["action"]!["route"]!.GetValue<string>());
        foreach (var document in documents.Values)
            Assert.DoesNotContain("Secret", document.ToJsonString(), StringComparison.Ordinal);

        var english = await scene.Kit.GetAsync("home?seed=7", KitCatalogue.Full, scene.User, "en");
        Assert.Equal("Fresh on the shelf in Filme", Section(english, $"recently-added-{scene.MoviesId}")["title"]!.GetValue<string>());
        Assert.Equal("A random title from your shelves", Section(english, "surprise")["block"]!["children"]![0]!["props"]!["text"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recommendation_cards_are_bound_to_the_title_label_and_the_sender(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var movie = await SocialSeed.MovieAsync(scene.Host, scene.MoviesId, "Dune", "438631");
        var sender = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        await SocialSeed.RecommendAsync(scene.Host, sender, movie.Id, scene.User.Id, "Musst du sehen.");

        var full = (await scene.Kit.AssertRouteAsync("home?seed=7", scene.User))[KitCatalogue.Full];

        var row = Section(full, HomeSections.Recommendations);
        var card = row["block"]!["item"]!["props"]!;
        Assert.Equal(("labels.title", "from.name"), (card["title"]!["$bind"]!.GetValue<string>(), card["badge"]!["$bind"]!.GetValue<string>()));
        var entry = Assert.Single(row["data"]!["items"]!.AsArray())!;
        Assert.Equal(("Dune", await SocialSeed.NameAsync(scene.Host, sender), $"item/{movie.Id}"),
            (entry["labels"]!["title"]!.GetValue<string>(), entry["from"]!["name"]!.GetValue<string>(), entry["view"]!["route"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Home_follows_the_order_of_the_shelves_and_leaves_out_a_switched_off_one(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        await PutShelvesAsync(scene, new { key = "surprise", on = true }, new { key = "addon:x", on = true }, new { key = "recently-added", on = true },
            new { key = "featured", on = false });

        var ids = SectionIds(await scene.Kit.GetAsync("home?seed=7", KitCatalogue.Full, scene.User));
        Assert.Equal(["surprise", $"recently-added-{scene.MoviesId}"], ids);

        await PutShelvesAsync(scene, new { key = "surprise", on = false }, new { key = "recently-added", on = false }, new { key = "featured", on = false });
        var empty = await scene.Kit.GetAsync("home", KitCatalogue.Full, scene.User);
        Assert.Equal([HomeViewRoute.EmptySection], SectionIds(empty));
        Assert.Equal("Dein Regal ist noch leer.", Section(empty, HomeViewRoute.EmptySection)["block"]!["props"]!["title"]!.GetValue<string>());
        scene.Kit.AssertDocument(await scene.Kit.GetAsync("home", KitCatalogue.Primitive, scene.User), KitCatalogue.Primitive);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Surprise_redirects_to_a_visible_title_and_shows_an_empty_state_without_one(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);

        var hit = await scene.Kit.GetAsync($"surprise?seed=3&libraryId={scene.MoviesId}", KitCatalogue.Full, scene.User);
        Assert.Equal($"item/{scene.Arrival.Id}", hit["redirect"]!.GetValue<string>());
        Assert.Empty(hit["sections"]!.AsArray());
        var any = await scene.Kit.GetAsync("surprise?libraryId=not-a-guid", KitCatalogue.Primitive, scene.User);
        Assert.Equal($"item/{scene.Arrival.Id}", any["redirect"]!.GetValue<string>());

        var hidden = await scene.Kit.AssertRouteAsync($"surprise?seed=3&libraryId={scene.HiddenId}", scene.User);
        var empty = hidden[KitCatalogue.Full];
        Assert.Null(empty["redirect"]);
        Assert.Equal("Zu diesen Filtern steht nichts im Regal.", Section(empty, SurpriseViewRoute.EmptySection)["block"]!["props"]!["text"]!.GetValue<string>());
        Assert.DoesNotContain("Secret", empty.ToJsonString(), StringComparison.Ordinal);
        await using (var db = await scene.Host.ContextAsync())
        {
            var arrival = await db.Items.FindAsync([scene.Arrival.Id], Ct);
            arrival!.RemovedAt = ViewScene.Start;
            await db.SaveChangesAsync(Ct);
        }
        Assert.Null((await scene.Kit.GetAsync("surprise", KitCatalogue.Full, scene.User))["redirect"]);
    }
}
