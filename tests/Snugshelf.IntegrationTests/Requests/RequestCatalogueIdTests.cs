using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Catalogue ids on wishes, requests and the request-available notification (D166, work package acceptance criteria 4,
/// 6 and 7): the wire form <c>tmdb:603</c>, the stored provider and key, 400 for malformed ids, 404 for a provider no
/// catalogue serves, the tvdb alternate id of a show request and the wish uniqueness. Both providers.
/// </summary>
public sealed class RequestCatalogueIdTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wish_request_and_request_available_notification_of_movie_tmdb_603_answer_the_catalogue_id(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true, movies);

        var wish = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:603" }));
        Assert.Equal(("movie", "tmdb:603", "The Matrix"), (wish["kind"]!.GetValue<string>(), wish["catalogueId"]!.GetValue<string>(), wish["title"]!.GetValue<string>()));
        var listed = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/watchlist"));
        Assert.Equal(["tmdb:603"], listed.AsArray().Select(w => w!["catalogueId"]!.GetValue<string>()));

        var request = await JsonAsync(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:603", is4K = false }));
        Assert.Equal(("movie", "tmdb:603", "sent"), (request["kind"]!.GetValue<string>(), request["catalogueId"]!.GetValue<string>(), request["status"]!.GetValue<string>()));
        var requestId = Guid.Parse(request["id"]!.GetValue<string>());
        var row = await rig.RowAsync(requestId);
        Assert.Equal(("tmdb", "603"), (row.CatalogueProvider, row.CatalogueKey));
        Assert.Null(row.AlternateIds);
        var mine = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/requests"));
        Assert.Equal(["tmdb:603"], mine["items"]!.AsArray().Select(r => r!["catalogueId"]!.GetValue<string>()));

        await rig.Sync.RunAsync(Ct);
        foreach (var movie in rig.Scenario("radarr.test").Movies)
            movie!["hasFile"] = true;
        var item = await rig.MovieItemAsync(movies, "603", (1920, 1080));
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await rig.Sync.RunAsync(Ct)).Available);

        var target = (await NotificationAsync(rig, user))["target"]!;
        Assert.Equal((item.ToString("D"), "movie", "tmdb:603"),
            (target["itemId"]!.GetValue<string>(), target["kind"]!.GetValue<string>(), target["catalogueId"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Malformed_ids_answer_400_and_a_provider_no_catalogue_serves_answers_404(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        var invalid = (HttpStatusCode.BadRequest, "discover.id_invalid");
        var notFound = (HttpStatusCode.NotFound, "discover.not_found");

        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/movie/tmdb:abc")));
        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/movie/603")));
        Assert.Equal(notFound, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/movie/other:603")));
        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Delete, "/discover/watchlist/movie/603")));

        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:" })));
        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "603" })));
        Assert.Equal(notFound, await RequestRig.ProblemAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "other:603" })));

        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "603", is4K = false })));
        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:abc", is4K = false })));
        Assert.Equal(invalid, await RequestRig.ProblemAsync(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:a/b", is4K = false })));
        Assert.Equal(notFound, await RequestRig.ProblemAsync(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "other:603", is4K = false })));

        await using var db = await rig.ContextAsync();
        Assert.Equal((0, 0), (await db.WatchlistWishes.CountAsync(Ct), await db.MediaRequests.CountAsync(Ct)));
        Assert.Empty(rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_request_stores_the_tvdb_id_as_alternate_id_and_sonarr_gets_it(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.SonarrAsync();
        rig.Scenario("sonarr.test").Lookups.Add(RequestRig.SeriesLookup(0, 1, 2, 3));
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);

        var request = await JsonAsync(await rig.CreateAsync(user, new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons = new[] { 1 } }));

        Assert.Equal(("tmdb:1399", "sent"), (request["catalogueId"]!.GetValue<string>(), request["status"]!.GetValue<string>()));
        Assert.False(request.AsObject().ContainsKey("alternateIds"));
        var row = await rig.RowAsync(Guid.Parse(request["id"]!.GetValue<string>()));
        Assert.Equal(("tmdb", "1399"), (row.CatalogueProvider, row.CatalogueKey));
        Assert.Equal(new Dictionary<string, string> { ["tvdb"] = "121361" }, row.AlternateIds);
        Assert.Equal(121361, (int)rig.Body(HttpMethod.Post, "sonarr.test", "/api/v3/series")["tvdbId"]!);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_wish_of_the_same_title_is_refused_and_movie_and_show_with_the_same_key_are_both_kept(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        rig.Tmdb.Json("/3/tv/603", """{"id": 603, "name": "Matrix Show", "first_air_date": "2001-01-01"}""");
        var user = await rig.UserAsync("jane");

        var movie = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:603" }));
        var show = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "tmdb:603" }));
        Assert.Equal(("The Matrix", "Matrix Show"), (movie["title"]!.GetValue<string>(), show["title"]!.GetValue<string>()));
        await using (var db = await rig.ContextAsync())
        {
            var rows = await db.WatchlistWishes.AsNoTracking().OrderBy(w => w.Kind).Select(w => new { w.Kind, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(Ct);
            Assert.Equal([(DiscoverKind.Movie, "tmdb", "603"), (DiscoverKind.Show, "tmdb", "603")], rows.Select(r => (r.Kind, r.CatalogueProvider, r.CatalogueKey)));
        }

        await using (var db = await rig.ContextAsync())
        {
            db.WatchlistWishes.Add(new WatchlistWish
            {
                UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", Title = "Again", AddedAt = RequestRig.Start,
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        // The provider is part of the title: the same key of another provider is another title.
        var other = await rig.UserAsync("joe");
        await using (var db = await rig.ContextAsync())
        {
            db.WatchlistWishes.AddRange(
                new WatchlistWish { UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = "other", CatalogueKey = "603", Title = "Other", AddedAt = RequestRig.Start },
                new WatchlistWish { UserId = other, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", Title = "Joe's", AddedAt = RequestRig.Start });
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = await rig.ContextAsync())
            Assert.Equal(4, await db.WatchlistWishes.CountAsync(Ct));
    }

    private static async Task<JsonNode> NotificationAsync(RequestRig rig, Guid user)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            var page = await JsonAsync(await rig.AsUserAsync(user, HttpMethod.Get, "/notifications"));
            if (page["items"]!.AsArray().SingleOrDefault() is { } entry)
                return entry;
            if (DateTime.UtcNow > deadline)
                Assert.Fail("No notification after 30 s");
            await Task.Delay(20, Ct);
        }
    }
}
