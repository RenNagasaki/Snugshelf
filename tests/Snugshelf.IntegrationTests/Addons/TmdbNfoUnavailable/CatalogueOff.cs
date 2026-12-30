using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>ADDONS.md 9.2 without a catalogue provider, the same from the moment <c>snugshelf.tmdb</c> is disabled and after the restart.</summary>
internal static class CatalogueOff
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task AssertOperationsAsync(TmdbNfoScene scene)
    {
        var actor = await PersonAsync(scene, "Keanu Reeves");
        (HttpMethod Method, string Url, object? Body)[] calls =
        [
            (HttpMethod.Get, "/discover?category=movies&list=trending", null),
            (HttpMethod.Get, "/discover/movie/tmdb:603", null),
            (HttpMethod.Get, "/discover/movie/tmdb:603/details", null),
            (HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:551" }),
            (HttpMethod.Get, $"/people/{actor}/titles", null),
            (HttpMethod.Get, $"/items/{scene.Matrix}/similar", null),
            (HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:603", is4K = false }),
            (HttpMethod.Post, "/recommendations", new { kind = "movie", catalogueId = "tmdb:551", userIds = new[] { scene.Friend } }),
        ];
        var answers = new List<(string, HttpStatusCode, string)>();
        foreach (var (method, url, body) in calls)
        {
            var (status, code) = await scene.ProblemAsync(method, url, body, scene.Reader);
            answers.Add((url, status, code));
        }
        Assert.Equal(calls.Select(c => (c.Url, HttpStatusCode.Conflict, "feature.unavailable")), answers);

        Assert.Empty((await scene.JsonAsync("/discover/lists", scene.Reader))["providers"]!.AsArray());
        var extras = await scene.JsonAsync($"/items/{scene.Matrix}/extras", scene.Reader);
        Assert.Equal((0, 0), (extras["trailers"]!.AsArray().Count, extras["gallery"]!.AsArray().Count));
        var person = await scene.JsonAsync($"/people/{actor}", scene.Reader);
        Assert.Equal(("Keanu Reeves", null), ((string?)person["name"], (string?)person["biography"]));
    }

    public static async Task AssertStoredEntriesAsync(TmdbNfoScene scene)
    {
        // A request puts its title on the watchlist of its user.
        Assert.Equal(["tmdb:1500", "tmdb:550"], CatalogueIds(await scene.JsonAsync("/discover/watchlist", scene.Reader)).Order(StringComparer.Ordinal));
        Assert.Equal(["tmdb:550"], CatalogueIds(await scene.JsonAsync("/recommendations", scene.Reader)));
        var requests = (await scene.JsonAsync("/requests?scope=all"))["items"]!.AsArray().Select(r => $"{r!["id"]} {r["catalogueId"]} {r["status"]}");
        Assert.Equal(
            new[] { $"{scene.PendingMovie} tmdb:550 pending", $"{scene.PendingShow} tmdb:1500 pending", $"{scene.FailedMovie} tmdb:551 failed" }.Order(StringComparer.Ordinal),
            requests.Order(StringComparer.Ordinal));
    }

    public static async Task AssertViewsAsync(TmdbNfoScene scene)
    {
        var kit = await ViewTestKit.CreateAsync(scene.Host.Host, scene.Host.Client, TestAuth.Admin(scene.Host.AdminId));
        var reader = new KitUser(scene.Reader, Admin: false);
        var root = (await kit.AssertRouteAsync("root", reader, "en"))[KitCatalogue.Full];
        var entries = root["sections"]!.AsArray().Single(s => (string)s!["id"]! == "navigation")!["block"]!["children"]!.AsArray().Select(b => (string)b!["props"]!["key"]!);
        Assert.DoesNotContain("discover", entries);
        using (var discover = await kit.SendAsync("discover", KitCatalogue.Full, reader.Auth, "en"))
            Assert.Equal(HttpStatusCode.NotFound, discover.StatusCode);
        foreach (var library in new[] { scene.Movies, scene.Shows })
        {
            var browse = await kit.GetAsync($"library/{library}/browse", KitCatalogue.Full, reader, "en");
            Assert.Contains($"library/{library}/start", browse["redirect"]!.ToJsonString(), StringComparison.Ordinal);
        }
        foreach (var route in new[] { "home", "watchlist", $"library/{scene.Movies}/start", $"item/{scene.Matrix}", $"item/{scene.Harbor}", $"item/{scene.HarborSeason}", $"item/{scene.Departure}" })
            await kit.AssertRouteAsync(route, reader, "en");
    }

    /// <summary>A library title goes to a friend, with its TMDB id as the catalogue id.</summary>
    public static async Task AssertLibraryTitleCanBeRecommendedAsync(TmdbNfoScene scene)
    {
        await scene.RecommendAsync(new { itemId = scene.Dune, userIds = new[] { scene.Friend } });
        var received = Assert.Single((await scene.JsonAsync("/recommendations", scene.Friend)).AsArray())!;
        Assert.Equal(("tmdb:438631", scene.Dune), ((string)received["catalogueId"]!, (Guid)received["item"]!["id"]!));
    }

    /// <summary>The poster of a title is still delivered from the cache.</summary>
    public static async Task AssertPosterIsDeliveredAsync(TmdbNfoScene scene)
    {
        var images = (await scene.JsonAsync($"/items/{scene.Matrix}", scene.Reader))["images"]!.AsArray();
        var url = (string)images.Single(i => (string)i!["kind"]! == "poster")!["url"]!;
        using var poster = await scene.Host.Client.GetAsync(new Uri("/" + url, UriKind.Relative), Ct);
        Assert.Equal((HttpStatusCode.OK, "image"), (poster.StatusCode, poster.Content.Headers.ContentType!.MediaType!.Split('/')[0]));
    }

    private static IEnumerable<string> CatalogueIds(JsonNode list) => list.AsArray().Select(e => (string)e!["catalogueId"]!);

    private static async Task<Guid> PersonAsync(TmdbNfoScene scene, string name)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.People.Where(p => p.Name == name).Select(p => p.Id).SingleAsync(Ct);
    }
}
