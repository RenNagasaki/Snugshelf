using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.IntegrationTests.Views.Engine;

namespace Snugshelf.IntegrationTests.Similar;

/// <summary>
/// The similar titles section of the movie view (VIEWS.md 8.2): a <c>hubRow</c> over <c>getSimilarItems</c> as the last
/// section, only visible titles, left out when the list is empty or TMDB fails. Through the kit, both providers.
/// </summary>
public sealed class SimilarMovieViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task TmdbAsync(ItemHost host, params (Guid ItemId, string TmdbId)[] ids)
    {
        await using var db = await host.ContextAsync();
        foreach (var (itemId, tmdbId) in ids)
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = "tmdb", Value = tmdbId });
        await db.SaveChangesAsync(Ct);
    }

    private static List<string> SectionIds(JsonObject document) =>
        [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonObject Similar(JsonObject document) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == "similar")!.AsObject();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_movie_view_ends_with_the_visible_similar_titles(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/329865/recommendations", """
            {"results": [{"id": 1, "media_type": "movie", "title": "Secret"}, {"id": 686, "media_type": "movie", "title": "Contact"}]}
            """);
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var contact = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Contact", Year: 1997)))[0];
        await TmdbAsync(scene.Host, (scene.Arrival.Id, "329865"), (contact.Id, "686"), (scene.Secret.Id, "1"));
        var route = $"item/{scene.Arrival.Id}";

        var documents = await scene.Kit.AssertRouteAsync(route, scene.User);

        var full = documents[KitCatalogue.Full];
        Assert.Equal("similar", SectionIds(full)[^1]);
        var section = Similar(full);
        Assert.Equal("Steht gleich daneben", section["title"]!.GetValue<string>());
        Assert.Equal(("hubRow", "itemCard"), (section["block"]!["type"]!.GetValue<string>(), section["block"]!["item"]!["type"]!.GetValue<string>()));
        var source = section["data"]!["source"]!;
        Assert.Equal(("getSimilarItems", $"/api/v1/items/{scene.Arrival.Id}/similar"), (source["operation"]!.GetValue<string>(), source["url"]!.GetValue<string>()));
        var entry = Assert.Single(section["data"]!["items"]!.AsArray())!;
        Assert.Equal((contact.Id.ToString(), "Contact", $"item/{contact.Id}"),
            (entry["id"]!.GetValue<string>(), entry["title"]!.GetValue<string>(), entry["view"]!["route"]!.GetValue<string>()));
        var english = await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.User, language: "en");
        Assert.Equal("Similar titles", Similar(english)["title"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_section_is_left_out_without_a_visible_similar_title_and_when_tmdb_fails(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/movie/329865/recommendations", """{"results": [{"id": 1, "media_type": "movie", "title": "Secret"}]}""")
            .Json("/3/movie/2/recommendations", """{"results": [{"id": 329865, "media_type": "movie", "title": "Arrival"}]}""");
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var other = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Other")))[0];
        await TmdbAsync(scene.Host, (scene.Arrival.Id, "329865"), (scene.Secret.Id, "1"), (other.Id, "2"));

        var hiddenOnly = await scene.Kit.AssertRouteAsync($"item/{scene.Arrival.Id}", scene.User);
        Assert.DoesNotContain("similar", SectionIds(hiddenOnly[KitCatalogue.Full]));

        web.Down = true;
        var down = await scene.Kit.AssertRouteAsync($"item/{other.Id}", scene.User);
        Assert.DoesNotContain("similar", SectionIds(down[KitCatalogue.Full]));
        web.Down = false;
        var up = await scene.Kit.AssertRouteAsync($"item/{other.Id}", scene.User);
        Assert.Equal([scene.Arrival.Id.ToString()], Similar(up[KitCatalogue.Full])["data"]!["items"]!.AsArray().Select(e => e!["id"]!.GetValue<string>()));
    }
}
