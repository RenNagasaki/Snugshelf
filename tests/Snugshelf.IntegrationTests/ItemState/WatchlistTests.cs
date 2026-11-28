using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.ItemState;

/// <summary>
/// Merkliste (D122): <c>PUT /items/{id}/state {watchlist}</c> setzt und nimmt nur das Item selbst, der Hub <c>watchlist</c>
/// auf <c>GET /home</c> zeigt zuletzt gemerkte zuerst und nur sichtbare Items. Auf beiden Providern.
/// </summary>
public sealed class WatchlistTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<UserStateView> SetAsync(ItemHost host, Guid itemId, Guid userId, bool watchlist) =>
        await host.ReadAsync<UserStateView>(await host.SendAsync(HttpMethod.Put, $"/items/{itemId}/state", new { watchlist }, userId));

    private static async Task<List<string>> WatchlistAsync(ItemHost host, Guid userId)
    {
        var home = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home", userId: userId));
        return home.Hubs.SingleOrDefault(h => h.Key == WatchlistHub.Key) is { } hub ? [.. hub.Items.Select(i => i.Title)] : [];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watchlist_lists_visible_items_newest_first_and_can_be_cleared(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var items = await BrowseSeed.AddAsync(host, movies.Id,
            new SeedItem("First", AgeRating: 0), new SeedItem("Second", AgeRating: 0), new SeedItem("Third", AgeRating: 0));
        var secret = (await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("Secret", AgeRating: 0)))[0];
        var user = await ItemStateSeed.UserWithAccessAsync(host, movies.Id, new { maxAge = 12 });

        Assert.Empty(await WatchlistAsync(host, user));
        var first = await SetAsync(host, items[0].Id, user, true);
        Assert.True(first.Watchlist);
        await SetAsync(host, items[1].Id, user, true);
        await SetAsync(host, items[2].Id, user, true);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Put, $"/items/{secret.Id}/state", new { watchlist = true }, user)).StatusCode);
        await using (var db = await host.ContextAsync())
        {
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = secret.Id, WatchlistAddedAt = DateTimeOffset.UtcNow.AddDays(1) });
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == items[1].Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 18), Ct);
        }
        BrowseSeed.InvalidateVisibility(host);

        Assert.Equal(["Third", "First"], await WatchlistAsync(host, user));
        var hub = (await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home", userId: user))).Hubs.Single(h => h.Key == WatchlistHub.Key);
        Assert.Null(hub.LibraryId);
        Assert.All(hub.Items, i => Assert.True(i.UserState.Watchlist));

        // Erneut setzen ändert den Zeitpunkt nicht, Entfernen nimmt das Item heraus.
        Assert.True((await SetAsync(host, items[0].Id, user, true)).Watchlist);
        Assert.Equal(["Third", "First"], await WatchlistAsync(host, user));
        Assert.False((await SetAsync(host, items[2].Id, user, false)).Watchlist);
        Assert.Equal(["First"], await WatchlistAsync(host, user));

        // Die Merkliste gehört dem User: ein anderer sieht sie nicht.
        var other = await ItemStateSeed.UserWithAccessAsync(host, movies.Id);
        Assert.Empty(await WatchlistAsync(host, other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watchlist_on_a_show_marks_only_the_show(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, show, season) = await ItemStateSeed.SeasonWithEpisodesAsync(host, 2);
        var user = await ItemStateSeed.UserWithAccessAsync(host, libraryId);

        var state = await SetAsync(host, show.Id, user, true);

        Assert.True(state.Watchlist);
        await using var db = await host.ContextAsync();
        var marked = await db.UserItemStates.Where(s => s.UserId == user && s.WatchlistAddedAt != null).Select(s => s.ItemId).ToListAsync(Ct);
        Assert.Equal([show.Id], marked);
        Assert.False(await db.UserItemStates.AnyAsync(s => s.ItemId == season.Id, Ct));
        Assert.Equal(["Lang"], await WatchlistAsync(host, user));
    }
}
