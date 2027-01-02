using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Import.Watchlists;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// The catalogue id <see cref="WatchlistApplier"/> takes from the external ids of a source: the entries are what an import
/// source reads from the watchlist of the owner and of a friend. Both providers.
/// </summary>
public sealed class WatchlistApplierTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WatchlistEntry Entry(DiscoverKind kind, string title, int year, params (string Provider, string Value)[] ids) =>
        new(kind, title, year, [.. ids.Select(i => new WatchlistExternalId(i.Provider, i.Value))], At);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_title_becomes_a_wish_under_its_tmdb_id_and_one_without_is_skipped(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var friend = await host.AddUserAsync();
        var applier = host.Host.Services.GetRequiredService<WatchlistApplier>();
        WatchlistEntry[] owned =
        [
            Entry(DiscoverKind.Movie, "Moor", 2001, ("tmdb", "501"), ("imdb", "tt0000501")),
            Entry(DiscoverKind.Show, "Basalt", 2010, ("tvdb", "9001"), ("tvdb", "9002"), ("tmdb", "902")),
            Entry(DiscoverKind.Movie, "Nebel", 1999, ("imdb", "tt0000777")),
        ];

        var ofOwner = await applier.ApplyAsync(host.AdminId, owned, false, Ct);
        var ofFriend = await applier.ApplyAsync(friend, [Entry(DiscoverKind.Movie, "Ufer", 2020, ("tmdb", "777"))], false, Ct);

        Assert.Equal((0L, 2L, 0L), (ofOwner.OnShelf, ofOwner.Wishes, ofOwner.Unchanged));
        Assert.Equal([new WatchlistSkipped("Nebel", 1999, DiscoverKind.Movie)], ofOwner.Skipped);
        Assert.Equal((0L, 1L, 0L, 0), (ofFriend.OnShelf, ofFriend.Wishes, ofFriend.Unchanged, ofFriend.Skipped.Count));
        await using var db = await host.ContextAsync();
        var wishes = await db.WatchlistWishes.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(
            [
                (host.AdminId, DiscoverKind.Movie, "tmdb", "501", "Moor", At),
                (friend, DiscoverKind.Movie, "tmdb", "777", "Ufer", At),
                (host.AdminId, DiscoverKind.Show, "tmdb", "902", "Basalt", At),
            ],
            wishes.OrderBy(w => w.CatalogueKey, StringComparer.Ordinal)
                .Select(w => (w.UserId, w.Kind, w.CatalogueProvider, w.CatalogueKey, w.Title, w.AddedAt)));
    }
}
