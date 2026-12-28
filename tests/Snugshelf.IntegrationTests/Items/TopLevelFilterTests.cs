using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>topLevel</c> of <c>GET /items</c> and <c>GET /items/facets</c> (work package m8-video-addon, scope 12): only the
/// listed top-level kinds, together with every other filter and over cursor pages; without it the answers of before. Both
/// providers.
/// </summary>
public sealed class TopLevelFilterTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seeded(Guid Shows, Guid Alpha, Guid Beta, Guid Gamma, Guid Season, Guid Episode);

    private static async Task<Seeded> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var alpha = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Alpha");
        var beta = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Beta");
        var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, "Beta season", beta.Id, index: 1);
        var episode = await host.AddItemAsync(shows.Id, VideoKinds.Episode, "Beta start", season.Id, index: 1);
        var gamma = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Gamma");
        await using var context = await host.ContextAsync();
        var genre = new Genre { Name = "Drama", NameKey = "drama" };
        context.AddRange(genre, new ItemGenre { ItemId = beta.Id, GenreId = genre.Id }, new ItemGenre { ItemId = episode.Id, GenreId = genre.Id });
        await context.SaveChangesAsync(Ct);
        return new Seeded(shows.Id, alpha.Id, beta.Id, gamma.Id, season.Id, episode.Id);
    }

    private static async Task<ItemCardPage> PageAsync(ItemHost host, string query) =>
        await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?" + query));

    private static async Task<Guid[]> IdsAsync(ItemHost host, string query) => [.. (await PageAsync(host, query)).Items.Select(i => i.Id)];

    private static async Task<ItemFacets> FacetsAsync(ItemHost host, string query) =>
        await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, "/items/facets?" + query));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_true_keeps_the_listed_top_level_kinds_and_it_combines_with_the_other_filters(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        Guid[] every = [s.Alpha, s.Beta, s.Season, s.Episode, s.Gamma];

        foreach (var (query, expected) in new (string, Guid[])[]
        {
            ("", every),
            ("topLevel=false", every),
            ("topLevel=true", [s.Alpha, s.Beta, s.Gamma]),
            ($"topLevel=true&libraryId={s.Shows}", [s.Beta]),
            ("topLevel=true&kind=movie", [s.Alpha, s.Gamma]),
            ("topLevel=true&kind=season", []),
            ("topLevel=false&kind=season", [s.Season]),
            ("genre=Drama", [s.Beta, s.Episode]),
            ("topLevel=true&genre=Drama", [s.Beta]),
        })
        {
            Assert.Equal((query, string.Join(',', expected)), (query, string.Join(',', await IdsAsync(host, query))));
            Assert.Equal((query, expected.Length), (query, (await FacetsAsync(host, query)).Total));
        }

        var all = await FacetsAsync(host, "");
        var top = await FacetsAsync(host, "topLevel=true");
        Assert.Equal([("Drama", 2)], all.Genres.Select(g => (g.Value, g.Count)));
        Assert.Equal([("Drama", 1)], top.Genres.Select(g => (g.Value, g.Count)));
        Assert.Equal([("A", 1), ("B", 3), ("G", 1)], all.Letters.Select(l => (l.Value, l.Count)));
        Assert.Equal([("A", 1), ("B", 1), ("G", 1)], top.Letters.Select(l => (l.Value, l.Count)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cursor_pages_of_top_level_titles_skip_the_kinds_between_them(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        var first = await PageAsync(host, "topLevel=true&limit=2");
        var second = await PageAsync(host, "topLevel=true&limit=2&cursor=" + Uri.EscapeDataString(first.NextCursor!));

        Assert.Equal([s.Alpha, s.Beta], first.Items.Select(i => i.Id));
        Assert.Equal([s.Gamma], second.Items.Select(i => i.Id));
        Assert.Null(second.NextCursor);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invalid_value_is_refused_like_the_other_booleans(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        foreach (var path in new[] { "/items", "/items/facets" })
        {
            using var known = await host.SendAsync(HttpMethod.Get, path + "?watched=maybe");
            using var refused = await host.SendAsync(HttpMethod.Get, path + "?topLevel=maybe");
            Assert.Equal((path, HttpStatusCode.BadRequest), (path, refused.StatusCode));
            Assert.Equal((path, known.StatusCode), (path, refused.StatusCode));
            Assert.Equal(await ItemHost.CodeAsync(known), await ItemHost.CodeAsync(refused));
        }
    }
}
