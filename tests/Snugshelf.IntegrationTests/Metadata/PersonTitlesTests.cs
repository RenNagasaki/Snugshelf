using Snugshelf.Core.Catalogue;
using System.Globalization;
using System.Net;
using System.Text;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.People;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>Person page of people only Discover knows and <c>GET /people/{id}/titles</c> (D149), on both providers.</summary>
public sealed class PersonTitlesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string CreditsJson = """
        {"id": 500, "cast": [
          {"id": 603, "media_type": "movie", "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "vote_average": 8.2, "vote_count": 100},
          {"id": 77, "media_type": "movie", "title": "Adult film", "release_date": "2001-01-01", "adult": true},
          {"id": 10, "media_type": "tv", "name": "Late Talk", "first_air_date": "2010-01-01", "genre_ids": [35, 10767]},
          {"id": 11, "media_type": "tv", "name": "Evening News", "first_air_date": "2011-01-01", "genre_ids": [10763]},
          {"id": 12, "media_type": "tv", "name": "Dark", "first_air_date": "2017-12-01", "genre_ids": [18]},
          {"id": 13, "media_type": "movie", "title": "Untitled Project"},
          {"id": 14, "media_type": "movie", "title": "alpha", "release_date": "2017-05-01"}
        ], "crew": [
          {"id": 603, "media_type": "movie", "title": "The Matrix", "release_date": "1999-03-31", "department": "Directing", "job": "Director"},
          {"id": 20, "media_type": "movie", "title": "Written Film", "release_date": "2005-02-02", "department": "Writing", "job": "Screenplay"},
          {"id": 21, "media_type": "movie", "title": "Sound Film", "release_date": "2006-02-02", "department": "Sound", "job": "Boom Operator"},
          {"id": 12, "media_type": "tv", "name": "Dark", "first_air_date": "2017-12-01", "department": "Writing", "job": "Writer"}
        ]}
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_are_filtered_deduplicated_sorted_and_carry_the_item_on_the_shelf(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/person/500/combined_credits", CreditsJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var matrix = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("The Matrix", Year: 1999)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var person = new Person { Name = "Discover Only", NameKey = "discover only", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", CatalogueSeenAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            db.People.Add(person);
            db.ExternalIds.Add(new ExternalId { ItemId = matrix.Id, Provider = "tmdb", Value = "603" });
            await db.SaveChangesAsync(Ct);
        }

        var page = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}", userId: user));
        Assert.Equal((person.Id, "Discover Only"), (page.Id, page.Name));
        Assert.Empty(page.Items);

        var titles = await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}/titles", userId: user));
        Assert.Equal(
            [
                (DiscoverKind.Movie, "14", "alpha", (int?)2017), (DiscoverKind.Show, "12", "Dark", 2017), (DiscoverKind.Movie, "20", "Written Film", 2005),
                (DiscoverKind.Movie, "603", "The Matrix", 1999), (DiscoverKind.Movie, "13", "Untitled Project", null),
            ],
            titles.Select(t => (t.Kind, t.CatalogueId.Key, t.Title, t.Year)));
        var onShelf = titles.Single(t => t.CatalogueId.Key == "603");
        Assert.Equal((matrix.Id, 82), (onShelf.ItemId, onShelf.Rating));
        Assert.StartsWith("api/v1/images/tmdb/matrix.jpg?st=", onShelf.PosterUrl, StringComparison.Ordinal);
        Assert.Equal([null, null, null, null], titles.Where(t => t.CatalogueId.Key != "603").Select(t => t.ItemId));
        Assert.All(titles, t => Assert.NotNull(t.Availability));

        // Cached per person and language: TMDB down changes nothing for 30 minutes.
        var calls = web.Requests.Count(r => r.Contains("combined_credits", StringComparison.Ordinal));
        web.Down = true;
        var again = await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}/titles", userId: user));
        Assert.Equal(titles.Select(t => t.CatalogueId.Key), again.Select(t => t.CatalogueId.Key));
        Assert.Equal(calls, web.Requests.Count(r => r.Contains("combined_credits", StringComparison.Ordinal)));
        Assert.Equal(1, calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_answer_304_for_the_same_etag(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/person/500/combined_credits", CreditsJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var person = new Person { Name = "Discover Only", NameKey = "discover only", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", CatalogueSeenAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            db.People.Add(person);
            await db.SaveChangesAsync(Ct);
        }

        var first = await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}/titles", userId: user);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var conditional = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/people/{person.Id}/titles");
        conditional.Headers.Authorization = TestAuth.User(user);
        conditional.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await host.Client.SendAsync(conditional, Ct)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_are_capped_at_200_newest_first(DatabaseKind kind)
    {
        var cast = new StringBuilder();
        for (var i = 0; i < 210; i++)
        {
            if (i > 0)
                cast.Append(',');
            cast.Append(CultureInfo.InvariantCulture,
                $$"""{"id": {{1000 + i}}, "media_type": "movie", "title": "Film {{i:D3}}", "release_date": "{{1800 + i}}-01-01"}""");
        }
        cast.Append(""",{"id": 5000, "media_type": "movie", "title": "No Year"}""");
        var web = new FakeWeb().Json("/3/person/500/combined_credits", $$"""{"cast": [{{cast}}], "crew": []}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var person = new Person { Name = "Busy Actor", NameKey = "busy actor", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", CatalogueSeenAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            db.People.Add(person);
            await db.SaveChangesAsync(Ct);
        }

        var titles = await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}/titles"));

        Assert.Equal(200, titles.Count);
        Assert.Equal(("Film 209", (int?)2009), (titles[0].Title, titles[0].Year));
        Assert.Equal(("Film 010", (int?)1810), (titles[^1].Title, titles[^1].Year));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_tmdb_id_titles_are_empty_and_without_items_the_person_is_not_found(DatabaseKind kind)
    {
        var web = new FakeWeb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var speed = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Speed", Year: 1994)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var local = new Person { Name = "Local Actor", NameKey = "local actor" };
        var nobody = new Person { Name = "Nobody", NameKey = "nobody", CatalogueSeenAt = DateTimeOffset.UtcNow };
        var unseen = new Person { Name = "Unseen", NameKey = "unseen", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "600" };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(local, nobody, unseen);
            db.Credits.Add(new Credit { ItemId = speed.Id, PersonId = local.Id, Kind = CreditKind.Actor, Order = 0 });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Empty(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, $"/people/{local.Id}/titles", userId: user)));
        Assert.Equal(0, web.Calls);

        foreach (var id in new[] { nobody.Id, unseen.Id, Guid.CreateVersion7() })
        {
            foreach (var path in new[] { $"/people/{id}", $"/people/{id}/titles" })
            {
                var missing = await host.SendAsync(HttpMethod.Get, path, userId: user);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
                Assert.Equal(PersonService.NotFoundCode, await ItemHost.CodeAsync(missing));
            }
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_answer_503_while_tmdb_is_down_and_409_while_no_catalogue_provider_is_active(DatabaseKind kind)
    {
        foreach (var (configured, status, code) in new[]
                 {
                     (true, HttpStatusCode.ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice),
                     (false, HttpStatusCode.Conflict, "feature.unavailable"),
                 })
        {
            var web = new FakeWeb { Down = true };
            await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: configured));
            var person = new Person { Name = "Discover Only", NameKey = "discover only", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", CatalogueSeenAt = DateTimeOffset.UtcNow };
            await using (var db = await host.ContextAsync())
            {
                db.People.Add(person);
                await db.SaveChangesAsync(Ct);
            }

            var response = await host.SendAsync(HttpMethod.Get, $"/people/{person.Id}/titles");

            Assert.Equal((status, code), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
    }
}
