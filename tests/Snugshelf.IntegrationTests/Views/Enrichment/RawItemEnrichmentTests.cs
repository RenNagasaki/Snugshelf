using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Enrichment;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Views.Enrichment;

/// <summary>
/// Labels and <c>view</c> on raw item operations with a catalogue (VIEWS.md 4.4, 9.2) in both languages, nothing
/// without it, and the OpenAPI of the enrichment. Both providers.
/// </summary>
public sealed class RawItemEnrichmentTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, Guid User, Item Movie, Item Show, Item Episode);

    /// <summary>Arrival (2016, 116 min, FSK 12) and the show Severance with season 2 episode 4 (54 min, 23 min watched).</summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        var movie = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Arrival", Year: 2016)))[0];
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Severance", Kind: VideoKinds.Show, Year: 2022)))[0];
        var season = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 2", Kind: VideoKinds.Season, ParentId: show.Id, Index: 2)))[0];
        var episode = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Woe's Hollow", Kind: VideoKinds.Episode, ParentId: season.Id, Index: 4)))[0];
        await using (var db = await host.ContextAsync())
        {
            db.Items.Attach(movie);
            db.Items.Attach(episode);
            (movie.Runtime, movie.ContentRating) = (TimeSpan.FromMinutes(116), "FSK 12");
            (episode.Runtime, episode.ParentIndexNumber) = (TimeSpan.FromMinutes(54), 2);
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = episode.Id, PositionTicks = TimeSpan.FromMinutes(23).Ticks });
            await db.SaveChangesAsync(Ct);
        }
        return new Scene(host, user, movie, show, episode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_answers_carry_labels_in_the_request_language_and_nothing_without_the_header(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var host = scene.Host;
        var auth = TestAuth.User(scene.User);
        var catalogue = await RegisterAsync(host.Client, auth, storePolicy: null);

        var movieDe = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{scene.Movie.Id}", auth, catalogue, "de"));
        var movieEn = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{scene.Movie.Id}", auth, catalogue, "en"));
        var episodeDe = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{scene.Episode.Id}", auth, catalogue, "de"));
        var cardsEn = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items?libraryId={scene.Movie.LibraryId}", auth, catalogue, "en"));
        var episodes = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{scene.Episode.ParentId}/children", auth, catalogue, "de"));
        var plain = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{scene.Movie.Id}", auth));
        var plainCards = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items?libraryId={scene.Movie.LibraryId}", auth));

        Assert.Equal(("2016 · 1 Std. 56 Min. · FSK 12", "1 Std. 56 Min.", "FSK 12"),
            (movieDe["labels"]!["meta"]!.GetValue<string>(), movieDe["labels"]!["runtime"]!.GetValue<string>(), movieDe["labels"]!["ageRating"]!.GetValue<string>()));
        Assert.Equal("2016 · 1 hr 56 min · FSK 12", movieEn["labels"]!["meta"]!.GetValue<string>());
        Assert.Equal(("S2 E4", "noch 31 Min."), (episodeDe["labels"]!["subtitle"]!.GetValue<string>(), episodeDe["labels"]!["remaining"]!.GetValue<string>()));
        Assert.Equal(("item/" + scene.Episode.Id, 0.426), (episodeDe["view"]!["route"]!.GetValue<string>(), episodeDe["view"]!["progress"]!.GetValue<double>()));
        var card = cardsEn["items"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == scene.Movie.Id.ToString())!;
        Assert.Equal(("2016 · 1 hr 56 min", "item/" + scene.Movie.Id), (card["labels"]!["subtitle"]!.GetValue<string>(), card["view"]!["route"]!.GetValue<string>()));
        var child = episodes.AsArray().Single()!;
        Assert.Equal(("S2 E4 · noch 31 Min.", 0.426), (child["labels"]!["subtitle"]!.GetValue<string>(), child["view"]!["progress"]!.GetValue<double>()));
        Assert.False(Enriched(plain) || Enriched(plainCards));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task OpenApi_documents_labels_view_and_the_catalogue_header_on_every_enriched_schema_and_operation(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var document = await JsonAsync(await host.Client.GetAsync("/api/v1/openapi.json", Ct));
        var schemas = document["components"]!["schemas"]!.AsObject();

        var missing = new List<string>();
        foreach (var model in EnrichedModels.All)
        {
            var schema = schemas[model]!;
            var required = schema["required"]?.AsArray().Select(r => r!.GetValue<string>()).ToList() ?? [];
            if (schema["properties"]?["view"]?["$ref"]?.GetValue<string>() != "#/components/schemas/ModelView"
                || schema["properties"]?["labels"]?["additionalProperties"]?["type"]?.GetValue<string>() != "string"
                || required.Contains("labels") || required.Contains("view"))
                missing.Add(model);
        }
        var operations = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Select(o => o.Value!))
            .Where(o => o["operationId"] is not null)
            .ToDictionary(o => o["operationId"]!.GetValue<string>());
        foreach (var id in EnrichedOperations.All.Keys)
        {
            var operation = operations[id];
            var header = operation["parameters"]?.AsArray().SingleOrDefault(p => p!["name"]!.GetValue<string>() == ClientCatalogueContext.HeaderName);
            if (header is null || header["in"]!.GetValue<string>() != "header" || header["required"]?.GetValue<bool>() == true || operation["responses"]!["409"] is null)
                missing.Add(id);
        }
        Assert.Empty(missing);
        Assert.Empty(schemas["ModelView"]!["required"]?.AsArray() ?? []);
        Assert.Equal(["actions", "backdrop", "poster", "progress", "route", "webUrl"], schemas["ModelView"]!["properties"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("#/components/schemas/ModelAction", schemas["ModelView"]!["properties"]!["actions"]!["additionalProperties"]!["$ref"]!.GetValue<string>());
        Assert.Equal(["url"], schemas["ModelAction"]!["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(["body", "url"], schemas["ModelAction"]!["properties"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
    }
}
