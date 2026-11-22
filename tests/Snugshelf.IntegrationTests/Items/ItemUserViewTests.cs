using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Events;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>/items</c> für User (M2 Welle 0b): nur über <c>VisibleItemsFor</c>, Admin-Felder nur für Admins, Karten mit Serie und
/// Benutzerstatus, <c>ETag</c> nach D17, 501 der Platzhalter, Client-Events mit Drossel. Auf beiden Providern.
/// </summary>
public sealed class ItemUserViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> UserWithAccessAsync(ItemHost host, Guid libraryId)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { libraryId } })).StatusCode);
        return user;
    }

    private static async Task<(Guid Library, Item Show, Item Season, Item Episode, Item Movie)> SeedAsync(ItemHost host)
    {
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(shows.Id, ItemKind.Show, "Dark");
        var season = await host.AddItemAsync(shows.Id, ItemKind.Season, "Staffel 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(shows.Id, ItemKind.Episode, "Geheimnisse", season.Id, Path.Combine(host.Folder("shows"), "e1.mkv"), 1);
        await host.AddItemAsync(shows.Id, ItemKind.Episode, "Lügen", season.Id, Path.Combine(host.Folder("shows"), "e2.mkv"), 2);
        var hidden = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(hidden.Id, ItemKind.Movie, "Hidden", file: Path.Combine(host.Folder("movies"), "m.mkv"));
        await using var db = await host.ContextAsync();
        db.ItemImages.Add(new ItemImage { ItemId = episode.Id, Kind = ImageKind.Thumb, Path = "x/thumb" });
        await db.SaveChangesAsync(Ct);
        return (shows.Id, show, season, episode, movie);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_read_only_visible_items_without_admin_fields(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, season, episode, movie) = await SeedAsync(host);
        var user = await UserWithAccessAsync(host, library);
        await using (var db = await host.ContextAsync())
        {
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = episode.Id, Watched = true, PlayCount = 1, Favorite = true });
            var tombstone = new MediaVersion { ItemId = episode.Id, Name = "old", RemovedAt = DateTimeOffset.UtcNow };
            db.MediaVersions.Add(tombstone);
            await db.SaveChangesAsync(Ct);
        }

        var shows = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?parentId=" + season.Id, userId: user));
        Assert.Equal(["Geheimnisse", "Lügen"], shows.Items.Select(i => i.Title));
        var card = shows.Items[0];
        Assert.Equal(show.Id, card.ShowId);
        Assert.Equal("Dark", card.ShowTitle);
        Assert.NotNull(card.Poster);
        Assert.StartsWith("api/v1/images/", card.Poster.Url, StringComparison.Ordinal);
        Assert.True(card.UserState.Watched);
        Assert.True(card.UserState.Favorite);
        Assert.Null(card.UserState.UnwatchedCount);

        var seasons = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}/children", userId: user));
        Assert.Equal(1, Assert.Single(seasons).UserState.UnwatchedCount);
        Assert.Equal("Dark", seasons[0].ShowTitle);
        var top = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?kind=show", userId: user));
        Assert.Equal(1, Assert.Single(top.Items).UserState.UnwatchedCount);

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user));
        Assert.Null(view.LockedFields);
        Assert.Null(view.AddedAtSource);
        Assert.Null(view.RemovedAt);
        Assert.Null(view.ReactivatedAt);
        Assert.Single(view.Versions);
        Assert.Equal(1, view.UserState.PlayCount);
        var admin = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}"));
        Assert.NotNull(admin.LockedFields);
        Assert.NotNull(admin.AddedAtSource);

        // Ohne Zugriff auf die Bibliothek: 404 auf Detail und Kinder, leere Liste, includeRemoved wirkt nicht.
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/children", userId: user)).StatusCode);
        Assert.Empty((await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?kind=movie&includeRemoved=true", userId: user))).Items);
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == episode.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, DateTimeOffset.UtcNow), Ct);
        host.Host.Services.GetRequiredService<Snugshelf.Core.Items.IItemVisibilityCache>().InvalidateItems([episode.Id]);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Etag_gives_304_until_the_generation_changes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, _, season, episode, _) = await SeedAsync(host);
        var user = await UserWithAccessAsync(host, library);

        async Task<HttpResponseMessage> GetAsync(string url, EntityTagHeaderValue? tag)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
            request.Headers.Authorization = Snugshelf.Server.Tests.TestAuth.User(user);
            if (tag is not null)
                request.Headers.IfNoneMatch.Add(tag);
            return await host.Client.SendAsync(request, Ct);
        }

        foreach (var url in new[] { $"/items/{episode.Id}", $"/items/{season.Id}/children", "/items?kind=episode" })
        {
            var first = await GetAsync(url, null);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var tag = first.Headers.ETag;
            Assert.NotNull(tag);
            Assert.Equal(HttpStatusCode.NotModified, (await GetAsync(url, tag)).StatusCode);

            // Passwortwechsel oder Widerruf: neue Generation, neue Bild-URLs, also 200 statt 304.
            await using (var db = await host.ContextAsync())
                await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.TokenGeneration, x => x.TokenGeneration + 1), Ct);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(url, tag)).StatusCode);
        }
    }

    [Fact]
    public async Task Stubs_and_browse_filters_answer_501()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        foreach (var url in new[] { "/home", "/search?q=dark", "/items/facets", "/items?sort=year", "/items?watched=true", "/items?startAt=D" })
        {
            var response = await host.SendAsync(HttpMethod.Get, url);
            Assert.True(response.StatusCode == HttpStatusCode.NotImplemented, url + ": " + response.StatusCode);
            Assert.Equal("request.not_implemented", await ItemHost.CodeAsync(response));
        }
        Assert.Equal(HttpStatusCode.NotImplemented, (await host.SendAsync(HttpMethod.Put, $"/items/{Guid.CreateVersion7()}/state", new { watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/items?sort=size")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_events_are_throttled_per_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, season, episode, _) = await SeedAsync(host);
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var publisher = host.Host.Services.GetRequiredService<ItemEventPublisher>();
        var received = new List<IClientEvent>();
        using var subscription = bus.Subscribe<IClientEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });

        await publisher.PublishChangedAsync(library, [show.Id, episode.Id]);
        Assert.Equal([show.Id, episode.Id], received.OfType<ItemChangedEvent>().Select(e => e.ItemId));
        Assert.Empty(received.OfType<LibraryChangedEvent>());

        received.Clear();
        await publisher.PublishChangedAsync(library, [.. Enumerable.Range(0, 1000).Select(_ => Guid.CreateVersion7())]);
        Assert.Empty(received.OfType<ItemChangedEvent>());
        Assert.Equal(library, Assert.Single(received.OfType<LibraryChangedEvent>()).LibraryId);

        // Ein inzwischen verborgenes Item: kein Item-Event, die Listen der Bibliothek werden neu geladen.
        received.Clear();
        await publisher.PublishChangedAsync(library, [season.Id, Guid.CreateVersion7()]);
        Assert.Equal([season.Id], received.OfType<ItemChangedEvent>().Select(e => e.ItemId));
        Assert.Single(received.OfType<LibraryChangedEvent>());

        received.Clear();
        var from = Guid.CreateVersion7();
        await publisher.PublishMergedAsync(new ItemsMerged(library, [new MergedItem(from, show.Id)]));
        var merged = Assert.Single(received.OfType<ItemMergedEvent>());
        Assert.Equal(from, merged.FromItemId);
        Assert.Equal(show.Id, merged.ItemId);
    }
}
