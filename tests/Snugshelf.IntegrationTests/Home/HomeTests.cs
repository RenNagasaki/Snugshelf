using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Home;

/// <summary>
/// <c>GET /home</c> mit dem Hub „Zuletzt hinzugefügt“ (Plan <c>m2-browse</c>): nur sichtbare Bibliotheken und Items,
/// Serien nach ihrer jüngsten Episode, Reihenfolge stabil, höchstens 20 je Hub, <c>ETag</c>. Auf beiden Providern.
/// </summary>
public sealed class HomeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hours) => BrowseSeed.Base.AddHours(hours);

    private static async Task<HomeView> AllHubsAsync(ItemHost host, Guid? user = null) =>
        await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home", userId: user));

    private static async Task<HomeView> HomeAsync(ItemHost host, Guid? user = null)
    {
        var home = await AllHubsAsync(host, user);
        return home with { Hubs = [.. home.Hubs.Where(h => h.Key == RecentlyAddedHub.Key)] };
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recently_added_shows_only_visible_libraries_and_items(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("B Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("A Shows", ItemHost.Shows, host.Folder("shows"));
        var hidden = await host.CreateLibraryAsync("C Hidden", ItemHost.Movies, host.Folder("hidden"));
        var deleting = await host.CreateLibraryAsync("D Deleting", ItemHost.Movies, host.Folder("deleting"));
        var onlyAdult = await host.CreateLibraryAsync("E Adult", ItemHost.Movies, host.Folder("adult"));

        await BrowseSeed.AddAsync(host, movies.Id,
            new SeedItem("Old", AddedAt: At(1), AgeRating: 0),
            new SeedItem("New", AddedAt: At(5), AgeRating: 12),
            new SeedItem("Adult", AddedAt: At(9), AgeRating: 18),
            new SeedItem("Gone", AddedAt: At(10), AgeRating: 0, RemovedAt: DateTimeOffset.UtcNow));
        var dark = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Dark", VideoKinds.Show, AddedAt: At(0), AgeRating: 12)))[0];
        var lost = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Lost", VideoKinds.Show, AddedAt: At(8), AgeRating: 12)))[0];
        var darkSeason = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: dark.Id, Index: 1, AgeRating: 12)))[0];
        var lostSeason = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: lost.Id, Index: 1, AgeRating: 12)))[0];
        // Dark hat die jüngste Episode (Stunde 7), Lost nur eine ältere (Stunde 2): Dark vor Lost, trotz AddedAt der Serien.
        await BrowseSeed.AddAsync(host, shows.Id,
            new SeedItem("D1", VideoKinds.Episode, ParentId: darkSeason.Id, Index: 1, AddedAt: At(3), AgeRating: 12),
            new SeedItem("D2", VideoKinds.Episode, ParentId: darkSeason.Id, Index: 2, AddedAt: At(7), AgeRating: 12),
            new SeedItem("L1", VideoKinds.Episode, ParentId: lostSeason.Id, Index: 1, AddedAt: At(2), AgeRating: 12),
            new SeedItem("L2", VideoKinds.Episode, ParentId: lostSeason.Id, Index: 2, AddedAt: At(20), AgeRating: 12, RemovedAt: DateTimeOffset.UtcNow));
        await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("Secret", AddedAt: At(30), AgeRating: 0));
        await BrowseSeed.AddAsync(host, deleting.Id, new SeedItem("Doomed", AddedAt: At(30), AgeRating: 0));
        await BrowseSeed.AddAsync(host, onlyAdult.Id, new SeedItem("Only adult", AddedAt: At(30), AgeRating: 18));

        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id, deleting.Id, onlyAdult.Id);
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12), Ct);
            await db.Libraries.Where(l => l.Id == deleting.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletingAt, DateTimeOffset.UtcNow), Ct);
        }
        BrowseSeed.InvalidateVisibility(host);

        var home = await HomeAsync(host, user);
        Assert.All(home.Hubs, h => Assert.Equal(RecentlyAddedHub.Key, h.Key));
        Assert.Equal([shows.Id, movies.Id], home.Hubs.Select(h => h.LibraryId!.Value));
        Assert.Equal(["Dark", "Lost"], home.Hubs[0].Items.Select(i => i.Title));
        Assert.Equal(["New", "Old"], home.Hubs[1].Items.Select(i => i.Title));
        Assert.Equal(2, home.Hubs[0].Items[0].UserState.UnwatchedCount);

        // Stabil über Aufrufe.
        Assert.Equal(home.Hubs.SelectMany(h => h.Items).Select(i => i.Id), (await HomeAsync(host, user)).Hubs.SelectMany(h => h.Items).Select(i => i.Id));

        // Der Admin sieht alles außer entfernten Items und der Bibliothek im Löschen.
        var admin = await HomeAsync(host);
        Assert.Equal([shows.Id, movies.Id, hidden.Id, onlyAdult.Id], admin.Hubs.Select(h => h.LibraryId!.Value));
        Assert.Equal(["Adult", "New", "Old"], admin.Hubs[1].Items.Select(i => i.Title));

        // „Neu auf deinem Regal“: die neuesten Filme und Serien über alle sichtbaren Bibliotheken, ohne Bibliothek.
        var featured = Assert.Single((await AllHubsAsync(host, user)).Hubs, h => h.Key == FeaturedHub.Key);
        Assert.Null(featured.LibraryId);
        Assert.Equal(["Dark", "New", "Lost", "Old"], featured.Items.Select(i => i.Title));

        // Ohne Bibliothek: keine Hubs.
        var stranger = await host.AddUserAsync();
        Assert.Empty((await AllHubsAsync(host, stranger)).Hubs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Featured_takes_the_five_newest_across_libraries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"));
        var b = await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"));
        await BrowseSeed.AddAsync(host, a.Id, [.. new[] { 1, 4, 6, 8 }.Select(n => new SeedItem($"A{n}", AddedAt: At(n)))]);
        await BrowseSeed.AddAsync(host, b.Id, [.. new[] { 2, 3, 5, 7 }.Select(n => new SeedItem($"B{n}", AddedAt: At(n)))]);

        var featured = Assert.Single((await AllHubsAsync(host)).Hubs, h => h.Key == FeaturedHub.Key);
        Assert.Equal(["A8", "B7", "A6", "B5", "A4"], featured.Items.Select(i => i.Title));
    }

    /// <summary>D125: <c>featuredLibraryIds</c> schränkt den Hub ein, weiter nur auf sichtbare Bibliotheken, leer = alle.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Featured_takes_only_the_configured_libraries_the_viewer_sees(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"));
        var b = await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"));
        await BrowseSeed.AddAsync(host, a.Id, [.. new[] { 1, 4, 6, 8 }.Select(n => new SeedItem($"A{n}", AddedAt: At(n)))]);
        await BrowseSeed.AddAsync(host, b.Id, [.. new[] { 2, 3, 5, 7 }.Select(n => new SeedItem($"B{n}", AddedAt: At(n)))]);
        var onlyA = await BrowseSeed.UserAsync(host, a.Id);
        async Task<string[]> FeaturedAsync(Guid? user = null) =>
            (await AllHubsAsync(host, user)).Hubs.SingleOrDefault(h => h.Key == FeaturedHub.Key)?.Items.Select(i => i.Title).ToArray() ?? [];

        var saved = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", featuredLibraryIds = new[] { b.Id } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        Assert.Equal(["B7", "B5", "B3", "B2"], await FeaturedAsync());
        Assert.Empty(await FeaturedAsync(onlyA));

        await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", featuredLibraryIds = Array.Empty<Guid>() });
        Assert.Equal(["A8", "B7", "A6", "B5", "A4"], await FeaturedAsync());
        Assert.Equal(["A8", "A6", "A4", "A1"], await FeaturedAsync(onlyA));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_hub_holds_at_most_twenty_items_newest_first(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await BrowseSeed.AddAsync(host, movies.Id, [.. Enumerable.Range(0, 25).Select(n => new SeedItem($"M{n:00}", AddedAt: At(n)))]);
        var hub = Assert.Single((await HomeAsync(host)).Hubs);
        Assert.Equal(HomeEndpoints.HubLimit, hub.Items.Count);
        Assert.Equal(Enumerable.Range(5, 20).Reverse().Select(n => $"M{n:00}"), hub.Items.Select(i => i.Title));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Etag_gives_304_until_the_generation_changes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Poster", Year: 2000)))[0];
        await using (var db = await host.ContextAsync())
        {
            db.ItemImages.Add(new ItemImage { ItemId = movie.Id, Kind = ImageKind.Poster, Path = "x/poster" });
            await db.SaveChangesAsync(Ct);
        }
        var user = await BrowseSeed.UserAsync(host, movies.Id);

        async Task<HttpResponseMessage> GetAsync(string url, EntityTagHeaderValue? tag)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
            request.Headers.Authorization = TestAuth.User(user);
            if (tag is not null)
                request.Headers.IfNoneMatch.Add(tag);
            return await host.Client.SendAsync(request, Ct);
        }

        foreach (var url in new[] { "/home", $"/items?libraryId={movies.Id}&sort=year&desc=true" })
        {
            var first = await GetAsync(url, null);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var tag = first.Headers.ETag;
            Assert.NotNull(tag);
            Assert.Equal(HttpStatusCode.NotModified, (await GetAsync(url, tag)).StatusCode);
            await using (var db = await host.ContextAsync())
                await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.TokenGeneration, x => x.TokenGeneration + 1), Ct);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(url, tag)).StatusCode);
        }
    }
}
