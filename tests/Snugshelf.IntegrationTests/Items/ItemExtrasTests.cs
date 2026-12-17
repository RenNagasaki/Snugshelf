using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>GET /items/{id}/extras</c> (D155 (11)): trailers in the viewer's languages, gallery and TMDB rating of a library movie or
/// show through its TMDB id; empty without one, without a key or on a TMDB failure. On both providers.
/// </summary>
public sealed partial class ItemExtrasTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string MovieJson = """
        {"adult": false, "id": 603, "title": "The Matrix", "original_language": "en", "vote_average": 8.2, "vote_count": 26000,
         "images": {
           "backdrops": [{"file_path": "/b1.jpg", "iso_639_1": null, "width": 3840, "height": 2160}],
           "posters": [{"file_path": "/p1.jpg", "iso_639_1": "en", "width": 2000, "height": 3000}]},
         "videos": {"results": [
           {"iso_639_1": "en", "name": "Official Trailer", "key": "vKQi3bBA1y8", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2019-01-01T00:00:00.000Z"},
           {"iso_639_1": "de", "name": "Deutscher Trailer", "key": "german_vid1", "site": "YouTube", "type": "Trailer", "official": false, "published_at": "2010-01-01T00:00:00.000Z"}]}}
        """;

    private const string ShowJson = """
        {"adult": false, "id": 1399, "name": "Game of Thrones", "original_language": "en", "vote_average": 8.4, "vote_count": 24000,
         "videos": {"results": [{"iso_639_1": "en", "name": "Season 1", "key": "show_trail1", "site": "YouTube", "type": "Teaser", "official": true}]}}
        """;

    private static FakeWeb Web() => new FakeWeb()
        .JsonFor("/3/movie/603", "append_to_response=images", MovieJson)
        .JsonFor("/3/tv/1399", "append_to_response=images", ShowJson);

    private static Task<HttpResponseMessage> ExtrasAsync(ItemHost host, Guid itemId, Guid userId) =>
        host.SendAsync(HttpMethod.Get, $"/items/{itemId}/extras", userId: userId);

    private static async Task TmdbIdAsync(ItemHost host, Guid itemId, string tmdbId)
    {
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = "tmdb", Value = tmdbId });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_movie_and_a_show_with_a_tmdb_id_have_ranked_trailers_a_signed_gallery_and_the_tmdb_rating(DatabaseKind kind)
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix"), new SeedItem("Thrones", VideoKinds.Show), new SeedItem("Home video"));
        var (matrix, thrones, homeVideo) = (seeded[0], seeded[1], seeded[2]);
        var hidden = (await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Hidden")))[0];
        await TmdbIdAsync(host, matrix.Id, "603");
        await TmdbIdAsync(host, thrones.Id, "1399");
        await TmdbIdAsync(host, hidden.Id, "603");
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == user, Ct);
            row.PlaybackPrefs = """{"audioLang":"ger"}""";
            await db.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, matrix.Id, user));

        Assert.Equal(["german_vid1", "vKQi3bBA1y8"], view.Trailers.Select(t => t.Key));
        Assert.Equal(("Deutscher Trailer", "Trailer", "de"), (view.Trailers[0].Name, view.Trailers[0].Type, view.Trailers[0].Language));
        Assert.Equal((82, 26000), (view.Rating, view.VoteCount));
        Assert.Equal(
            [(TmdbImageKind.Backdrop, "w300", "w1280", 3840), (TmdbImageKind.Poster, "w185", "w780", 2000)],
            view.Gallery.Select(g => (g.Kind, Size(g.ThumbUrl), Size(g.Url), g.Width ?? 0)));
        Assert.Matches(@"^api/v1/images/tmdb/b1\.jpg\?st=[^&]+&size=w1280$", view.Gallery[0].Url);
        Assert.Contains("include_video_language=de,en,null", Uri.UnescapeDataString(web.Requests.Single(r => r.StartsWith("/3/movie/603", StringComparison.Ordinal))), StringComparison.Ordinal);

        var show = await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, thrones.Id, user));
        Assert.Equal(["show_trail1"], show.Trailers.Select(t => t.Key));
        Assert.Equal((84, 24000, 0), (show.Rating, show.VoteCount, show.Gallery.Count));

        // Without a TMDB id the extras are empty and TMDB is not asked; an item the viewer cannot see is not found.
        var calls = web.Requests.Count;
        Assert.Equal(EmptyShape, Shape(await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, homeVideo.Id, user))));
        Assert.Equal(calls, web.Requests.Count);
        var notFound = await ExtrasAsync(host, hidden.Id, user);
        Assert.Equal((HttpStatusCode.NotFound, "item.not_found"), (notFound.StatusCode, await ItemHost.CodeAsync(notFound)));
        Assert.Equal(HttpStatusCode.NotFound, (await ExtrasAsync(host, Guid.NewGuid(), user)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tmdb_outage_and_a_missing_key_give_empty_extras_not_an_error(DatabaseKind kind)
    {
        var web = Web();
        await using (var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web)))
        {
            var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
            var matrix = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix")))[0];
            await TmdbIdAsync(host, matrix.Id, "603");
            var user = await BrowseSeed.UserAsync(host, movies.Id);

            web.Down = true;
            Assert.Equal(EmptyShape, Shape(await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, matrix.Id, user))));
            Assert.Contains(web.Requests, r => r.StartsWith("/3/movie/603", StringComparison.Ordinal));
            // A failure is not cached: TMDB back up, the extras come.
            web.Down = false;
            Assert.Equal(2, (await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, matrix.Id, user))).Trailers.Count);
        }

        await using (var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, Web(), withTmdb: false)))
        {
            var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
            var matrix = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix")))[0];
            await TmdbIdAsync(host, matrix.Id, "603");
            var user = await BrowseSeed.UserAsync(host, movies.Id);
            Assert.Equal(EmptyShape, Shape(await host.ReadAsync<ItemExtrasView>(await ExtrasAsync(host, matrix.Id, user))));
        }
    }

    private static readonly (int, int, int?, int) EmptyShape = (0, 0, null, 0);

    private static (int Trailers, int Gallery, int? Rating, int Votes) Shape(ItemExtrasView view) =>
        (view.Trailers.Count, view.Gallery.Count, view.Rating, view.VoteCount);

    private static string Size(string url) => SizePattern().Match(url).Groups[1].Value;

    [GeneratedRegex(@"[?&]size=(w\d+)")]
    private static partial Regex SizePattern();
}
