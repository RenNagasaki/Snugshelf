using System.Globalization;
using System.Net;
using System.Text;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Similar;

/// <summary>
/// <c>GET /items/{id}/similar</c> (<c>getSimilarItems</c>, decision 2026-12-16): TMDB recommendations mapped to visible
/// library items of the same kind, in TMDB order, at most 20; 404, 503, empty without TMDB id, cache and ETag. TMDB is a
/// <see cref="FakeWeb"/>. Both providers.
/// </summary>
public sealed class SimilarItemsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string MatrixRecommendations = """
        {"page": 1, "results": [
          {"id": 605, "media_type": "movie", "title": "Revolutions"},
          {"id": 999, "media_type": "movie", "title": "Not on a shelf"},
          {"id": 603, "media_type": "movie", "title": "The Matrix itself"},
          {"id": 700, "media_type": "movie", "title": "Hidden"},
          {"id": 701, "media_type": "movie", "title": "Removed"},
          {"id": 702, "media_type": "movie", "title": "A show with a movie id"},
          {"id": 604, "media_type": "movie", "title": "Reloaded"}]}
        """;

    private static async Task TmdbAsync(ItemHost host, params (Guid ItemId, string TmdbId)[] ids)
    {
        await using var db = await host.ContextAsync();
        foreach (var (itemId, tmdbId) in ids)
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = "tmdb", Value = tmdbId });
        await db.SaveChangesAsync(Ct);
    }

    private static int Calls(FakeWeb web) => web.Requests.Count(r => r.Contains("/recommendations", StringComparison.Ordinal));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recommendations_become_visible_library_titles_of_the_same_kind_in_tmdb_order(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603/recommendations", MatrixRecommendations);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var uhd = await host.CreateLibraryAsync("Movies 4K", ItemHost.Movies, host.Folder("uhd"));
        var hidden = await host.CreateLibraryAsync("Private", ItemHost.Movies, host.Folder("private"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id,
            new SeedItem("The Matrix"), new SeedItem("Reloaded", AddedAt: BrowseSeed.Base), new SeedItem("Revolutions"),
            new SeedItem("Removed", RemovedAt: BrowseSeed.Base));
        var (matrix, reloaded, revolutions, removed) = (seeded[0], seeded[1], seeded[2], seeded[3]);
        var matrixUhd = (await BrowseSeed.AddAsync(host, uhd.Id, new SeedItem("The Matrix 4K")))[0];
        var reloadedUhd = (await BrowseSeed.AddAsync(host, uhd.Id, new SeedItem("Reloaded 4K", AddedAt: BrowseSeed.Base.AddDays(1))))[0];
        var secret = (await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("Hidden")))[0];
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("A Show", Kind: VideoKinds.Show)))[0];
        await TmdbAsync(host, (matrix.Id, "603"), (reloaded.Id, "604"), (revolutions.Id, "605"), (removed.Id, "701"), (matrixUhd.Id, "603"),
            (reloadedUhd.Id, "604"), (secret.Id, "700"), (show.Id, "702"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, uhd.Id, shows.Id);

        var cards = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{matrix.Id}/similar", userId: user));

        Assert.Equal([(revolutions.Id, "Revolutions"), (reloaded.Id, "Reloaded")], cards.Select(c => (c.Id, c.Title)));
        var admin = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{matrix.Id}/similar"));
        Assert.Equal([revolutions.Id, secret.Id, reloaded.Id], admin.Select(c => c.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_asks_the_tv_recommendations_and_gets_only_shows(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/tv/1399/recommendations", """
            {"results": [{"id": 1400, "media_type": "tv", "name": "Next"}, {"id": 1401, "media_type": "tv", "name": "Movie with that id"}]}
            """);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var seeded = await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Thrones", Kind: VideoKinds.Show), new SeedItem("Next", Kind: VideoKinds.Show));
        var movie = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Movie with that id")))[0];
        await TmdbAsync(host, (seeded[0].Id, "1399"), (seeded[1].Id, "1400"), (movie.Id, "1401"));

        var cards = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar"));

        Assert.Equal([seeded[1].Id], cards.Select(c => c.Id));
        Assert.Contains(web.Requests, r => r.StartsWith("/3/tv/1399/recommendations?language=en-US&page=1", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task At_most_twenty_titles_come_back(DatabaseKind kind)
    {
        var results = new StringBuilder();
        for (var i = 0; i < 25; i++)
            results.Append(i == 0 ? "" : ",").Append(CultureInfo.InvariantCulture, $$"""{"id": {{1000 + i}}, "media_type": "movie", "title": "Film {{i}}"}""");
        var web = new FakeWeb().Json("/3/movie/603/recommendations", $$"""{"results": [{{results}}]}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id, [new SeedItem("The Matrix"), .. Enumerable.Range(0, 25).Select(i => new SeedItem($"Film {i}"))]);
        await TmdbAsync(host, [(seeded[0].Id, "603"), .. seeded.Skip(1).Select((item, i) => (item.Id, (1000 + i).ToString(CultureInfo.InvariantCulture)))]);

        var cards = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar"));

        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"Film {i}"), cards.Select(c => c.Title));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_and_hidden_items_are_not_found_and_items_without_a_tmdb_id_or_of_another_kind_are_empty(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603/recommendations", MatrixRecommendations);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Private", ItemHost.Movies, host.Folder("private"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var plain = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("No TMDB id")))[0];
        var secret = (await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("Hidden")))[0];
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("A Show", Kind: VideoKinds.Show)))[0];
        var season = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 1", Kind: VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        await TmdbAsync(host, (secret.Id, "603"), (season.Id, "603"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);

        var unknown = await host.SendAsync(HttpMethod.Get, $"/items/{Guid.CreateVersion7()}/similar", userId: user);
        var invisible = await host.SendAsync(HttpMethod.Get, $"/items/{secret.Id}/similar", userId: user);
        Assert.Equal((HttpStatusCode.NotFound, "item.not_found"), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.NotFound, "item.not_found"), (invisible.StatusCode, await ItemHost.CodeAsync(invisible)));
        Assert.Empty(await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{plain.Id}/similar", userId: user)));
        Assert.Empty(await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{season.Id}/similar", userId: user)));
        Assert.Equal(0, Calls(web));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_tmdb_or_when_tmdb_fails_the_answer_is_503_and_a_cached_answer_survives_an_outage(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603/recommendations", MatrixRecommendations);
        await using (var noTmdb = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false)))
        {
            var library = await noTmdb.CreateLibraryAsync("Movies", ItemHost.Movies, noTmdb.Folder("movies"));
            var matrix = (await BrowseSeed.AddAsync(noTmdb, library.Id, new SeedItem("The Matrix")))[0];
            await TmdbAsync(noTmdb, (matrix.Id, "603"));
            var response = await noTmdb.SendAsync(HttpMethod.Get, $"/items/{matrix.Id}/similar");
            Assert.Equal((HttpStatusCode.ServiceUnavailable, "metadata.provider_unavailable"), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }

        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("The Matrix"), new SeedItem("Reloaded"), new SeedItem("Speed"));
        await TmdbAsync(host, (seeded[0].Id, "603"), (seeded[1].Id, "604"), (seeded[2].Id, "1637"));
        web.Down = true;
        var down = await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "metadata.provider_unavailable"), (down.StatusCode, await ItemHost.CodeAsync(down)));

        web.Down = false;
        var first = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar"));
        var calls = Calls(web);
        web.Down = true;
        var cached = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar"));
        Assert.Equal([seeded[1].Id], first.Select(c => c.Id));
        Assert.Equal([seeded[1].Id], cached.Select(c => c.Id));
        Assert.Equal(calls, Calls(web));
        var other = await host.SendAsync(HttpMethod.Get, $"/items/{seeded[2].Id}/similar");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, other.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_answer_revalidates_with_304_and_a_new_title_changes_the_etag(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603/recommendations", MatrixRecommendations);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("The Matrix"), new SeedItem("Reloaded"), new SeedItem("Revolutions"));
        await TmdbAsync(host, (seeded[0].Id, "603"), (seeded[1].Id, "604"));
        var url = $"/api/v1/items/{seeded[0].Id}/similar";

        var first = await host.SendAsync(HttpMethod.Get, $"/items/{seeded[0].Id}/similar");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var etag = first.Headers.ETag!;
        Assert.Equal(HttpStatusCode.NotModified, (await ConditionalAsync(host, url, etag)).StatusCode);

        await TmdbAsync(host, (seeded[2].Id, "605"));
        var changed = await ConditionalAsync(host, url, etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag.Tag, changed.Headers.ETag!.Tag);
    }

    private static async Task<HttpResponseMessage> ConditionalAsync(ItemHost host, string url, System.Net.Http.Headers.EntityTagHeaderValue etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.IfNoneMatch.Add(etag);
        return await host.Client.SendAsync(request, Ct);
    }
}
