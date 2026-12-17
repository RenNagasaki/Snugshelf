using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Home;

/// <summary>
/// <c>GET /home?libraryId=</c> for the library Start tab (D155): every hub but the watchlist stays inside the library,
/// the hub <c>unwatched</c> appears only with a library, seeded and stable. Both providers.
/// </summary>
public sealed class LibraryHomeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hours) => BrowseSeed.Base.AddHours(hours);

    private sealed record World(Guid User, Guid Movies, Guid Shows, Guid Hidden, Dictionary<string, Guid> Ids);

    /// <summary>
    /// Movies: Old, New, Seen (watched by the user). Shows: Dark with one episode. Hidden (no access): Secret. New, Dark
    /// and Secret are soon deleted; Dark and Secret are on the user's watchlist.
    /// </summary>
    private static async Task<World> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var ids = new Dictionary<string, Guid>();
        async Task<Guid> Add(Guid library, SeedItem seed)
        {
            var id = (await BrowseSeed.AddAsync(host, library, seed))[0].Id;
            ids[seed.Title] = id;
            return id;
        }

        await Add(movies.Id, new SeedItem("Old", AddedAt: At(1)));
        var fresh = await Add(movies.Id, new SeedItem("New", AddedAt: At(5)));
        var seen = await Add(movies.Id, new SeedItem("Seen", AddedAt: At(3)));
        var dark = await Add(shows.Id, new SeedItem("Dark", VideoKinds.Show, AddedAt: At(0)));
        var season = await Add(shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: dark, Index: 1));
        await Add(shows.Id, new SeedItem("E1", VideoKinds.Episode, ParentId: season, Index: 1, AddedAt: At(2)));
        var secret = await Add(hidden.Id, new SeedItem("Secret", AddedAt: At(9)));

        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        await BrowseSeed.StateAsync(host, user, seen, watched: true);
        await using (var db = await host.ContextAsync())
        {
            foreach (var (item, library) in new[] { (fresh, movies.Id), (dark, shows.Id), (secret, hidden.Id) })
                db.CleanupCandidates.Add(new CleanupCandidate
                {
                    ItemId = item, LibraryId = library, DeleteAt = At(100), Action = CleanupAction.MoveToTrash, State = CleanupCandidateState.Pending,
                    CreatedAt = At(0), ChangedAt = At(0),
                });
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = dark, WatchlistAddedAt = At(10) });
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = secret, WatchlistAddedAt = At(11) });
            await db.SaveChangesAsync(Ct);
        }
        return new World(user, movies.Id, shows.Id, hidden.Id, ids);
    }

    private static async Task<HomeView> HomeAsync(ItemHost host, Guid user, string query) =>
        await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home" + query, userId: user));

    private static List<string> Titles(HomeView home, string key) => [.. home.Hubs.Where(h => h.Key == key).SelectMany(h => h.Items).Select(i => i.Title)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_hub_but_the_watchlist_stays_inside_the_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);

        var movies = await HomeAsync(host, w.User, $"?libraryId={w.Movies}&seed=7");
        Assert.Equal(["New", "Seen", "Old"], Titles(movies, FeaturedHub.Key));
        Assert.Equal([w.Movies], movies.Hubs.Where(h => h.Key == RecentlyAddedHub.Key).Select(h => h.LibraryId!.Value));
        Assert.Equal(["New", "Seen", "Old"], Titles(movies, RecentlyAddedHub.Key));
        Assert.Equal(["New"], Titles(movies, CleanupHubs.SoonDeleted));
        Assert.Equal(["Dark"], Titles(movies, WatchlistHub.Key));
        var unwatched = Assert.Single(movies.Hubs, h => h.Key == UnwatchedHub.Key);
        Assert.Equal(w.Movies, unwatched.LibraryId);
        Assert.Equal(["New", "Old"], unwatched.Items.Select(i => i.Title).Order());
        Assert.Equal(RandomPick.Take([w.Ids["Old"], w.Ids["New"]], HomeEndpoints.HubLimit, 7), unwatched.Items.Select(i => i.Id));

        var shows = await HomeAsync(host, w.User, $"?libraryId={w.Shows}");
        Assert.Equal(["Dark"], Titles(shows, FeaturedHub.Key));
        Assert.Equal(["Dark"], Titles(shows, RecentlyAddedHub.Key));
        Assert.Equal(["Dark"], Titles(shows, CleanupHubs.SoonDeleted));
        Assert.Equal(["Dark"], Titles(shows, UnwatchedHub.Key));

        var all = await HomeAsync(host, w.User, "");
        Assert.DoesNotContain(all.Hubs, h => h.Key == UnwatchedHub.Key);
        Assert.Equal(["New", "Dark"], Titles(all, CleanupHubs.SoonDeleted));
        Assert.Equal(2, all.Hubs.Count(h => h.Key == RecentlyAddedHub.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_the_user_cannot_see_gives_only_the_watchlist(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);

        var hidden = await HomeAsync(host, w.User, $"?libraryId={w.Hidden}");
        Assert.Equal([WatchlistHub.Key], hidden.Hubs.Select(h => h.Key));
        Assert.Equal(["Dark"], Titles(hidden, WatchlistHub.Key));

        var unknown = await HomeAsync(host, w.User, $"?libraryId={Guid.NewGuid()}");
        Assert.Equal([WatchlistHub.Key], unknown.Hubs.Select(h => h.Key));

        var admin = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, $"/home?libraryId={w.Hidden}"));
        Assert.Equal(["Secret"], Titles(admin, FeaturedHub.Key));
        Assert.Equal(["Secret"], Titles(admin, UnwatchedHub.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_random_carousel_draws_only_from_the_library_and_unwatched_follows_the_seed(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == w.User).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.HomeCarouselRandom, true).SetProperty(x => x.HomeCarouselLibraryIds, new List<Guid> { w.Shows }), Ct);

        var movies = await HomeAsync(host, w.User, $"?libraryId={w.Movies}&seed=3");
        var featured = Assert.Single(movies.Hubs, h => h.Key == FeaturedHub.Key);
        Assert.Equal(HomeCarouselModes.Random, featured.Mode);
        Assert.Equal(RandomPick.Take([w.Ids["Old"], w.Ids["New"], w.Ids["Seen"]], FeaturedHub.Limit, 3), featured.Items.Select(i => i.Id));

        foreach (var seed in new[] { 1, 2, -9, int.MaxValue })
        {
            var first = await HomeAsync(host, w.User, $"?libraryId={w.Movies}&seed={seed}");
            var again = await HomeAsync(host, w.User, $"?libraryId={w.Movies}&seed={seed}");
            var expected = RandomPick.Take([w.Ids["Old"], w.Ids["New"]], HomeEndpoints.HubLimit, seed);
            Assert.Equal(expected, first.Hubs.Single(h => h.Key == UnwatchedHub.Key).Items.Select(i => i.Id));
            Assert.Equal(expected, again.Hubs.Single(h => h.Key == UnwatchedHub.Key).Items.Select(i => i.Id));
        }
    }
}
