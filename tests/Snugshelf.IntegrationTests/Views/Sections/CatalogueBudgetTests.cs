using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// The catalogue-backed parts of an item page while the provider does not answer: the page comes after 3 seconds without
/// them, the running call is shared and its answer serves the next request, and what two users get from one shared call
/// is still their own. Both providers.
/// </summary>
public sealed class CatalogueBudgetTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<string> SectionIds(JsonObject document) => [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonArray Entries(JsonObject document, string section) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == section)!["data"]!["items"]!.AsArray();

    private static List<string> Ids(JsonArray entries) => [.. entries.Select(e => e!["id"]!.GetValue<string>())];

    private static List<string> Buttons(JsonObject document) =>
        [.. document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == "actions")!["block"]!["children"]!.AsArray()
            .Select(b => b!["props"]!["label"]!.GetValue<string>())];

    private static async Task CatalogueIdsAsync(ViewScene scene, params (Guid ItemId, int Id)[] ids)
    {
        await using var db = await scene.Host.ContextAsync();
        foreach (var (itemId, id) in ids)
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = "tmdb", Value = $"{id}" });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_provider_that_does_not_answer_costs_three_seconds_and_one_call_and_its_answer_serves_the_next_request(DatabaseKind kind)
    {
        var catalogue = new HeldCatalogue(686);
        await using var scene = await ViewScene.StartAsync(kind, postgres, catalogue.Use);
        var contact = await scene.Host.AddItemAsync(scene.MoviesId, scene.Arrival.Kind, "Contact");
        await CatalogueIdsAsync(scene, (scene.Arrival.Id, 603), (contact.Id, 686));
        var route = $"item/{scene.Arrival.Id}";
        Task<JsonObject> Get() => scene.Kit.GetAsync(route, KitCatalogue.Full, scene.User);

        var first = Get();
        await catalogue.HeldAsync(Ct);
        await catalogue.Clock.PageWaitsAsync(Ct);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(2.9));
        Assert.False(first.IsCompleted);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(0.1));
        var late = await first;
        Assert.Equal(["header", "actions"], SectionIds(late));
        Assert.DoesNotContain("Trailer", Buttons(late));

        var second = Get();
        var third = Get();
        await catalogue.Clock.PageWaitsAsync(Ct);
        await catalogue.Clock.PageWaitsAsync(Ct);
        catalogue.Release();

        foreach (var document in (JsonObject[])[await second, await third, await Get()])
        {
            Assert.Equal(["header", "actions", "gallery", "similar"], SectionIds(document));
            Assert.Contains("Trailer", Buttons(document));
            Assert.Equal([contact.Id.ToString()], Ids(Entries(document, "similar")));
        }
        Assert.Equal((1, 1), catalogue.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_users_who_share_a_call_get_their_own_similar_titles_and_image_urls(DatabaseKind kind)
    {
        var catalogue = new HeldCatalogue(1, 686);
        await using var scene = await ViewScene.StartAsync(kind, postgres, catalogue.Use);
        var other = await scene.Host.CreateLibraryAsync("Extra", ItemHost.Movies, scene.Host.Folder("extra"));
        var contact = await scene.Host.AddItemAsync(other.Id, scene.Arrival.Kind, "Contact");
        await CatalogueIdsAsync(scene, (scene.Arrival.Id, 603), (scene.Secret.Id, 1), (contact.Id, 686));
        var alice = new KitUser(await BrowseSeed.UserAsync(scene.Host, scene.MoviesId, scene.HiddenId), Admin: false);
        var bob = new KitUser(await BrowseSeed.UserAsync(scene.Host, scene.MoviesId, other.Id), Admin: false);
        var route = $"item/{scene.Arrival.Id}";

        var requests = new[] { alice, bob }.Select(u => scene.Kit.GetAsync(route, KitCatalogue.Full, u)).ToList();
        await catalogue.HeldAsync(Ct);
        await catalogue.Clock.PageWaitsAsync(Ct);
        await catalogue.Clock.PageWaitsAsync(Ct);
        catalogue.Release();
        var (forAlice, forBob) = (await requests[0], await requests[1]);

        Assert.Equal((1, 1), catalogue.Calls);
        Assert.Equal([scene.Secret.Id.ToString()], Ids(Entries(forAlice, "similar")));
        Assert.Equal([contact.Id.ToString()], Ids(Entries(forBob, "similar")));
        var thumbs = new Dictionary<Guid, string>();
        foreach (var (user, document) in new[] { (alice, forAlice), (bob, forBob) })
        {
            var own = await scene.Host.ReadAsync<ItemExtrasView>(await scene.Host.SendAsync(HttpMethod.Get, $"/items/{scene.Arrival.Id}/extras", userId: user.Id));
            thumbs[user.Id] = Assert.Single(Entries(document, "gallery"))!["thumbUrl"]!.GetValue<string>();
            Assert.Equal(Assert.Single(own.Gallery).ThumbUrl, thumbs[user.Id]);
        }
        Assert.NotEqual(thumbs[alice.Id], thumbs[bob.Id]);
    }
}
