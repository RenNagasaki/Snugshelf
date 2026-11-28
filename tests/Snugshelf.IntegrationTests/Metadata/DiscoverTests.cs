using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>Biografien von Personen und Discover samt Merkliste für Titel außerhalb des Regals (D127), auf beiden Providern.</summary>
public sealed class DiscoverTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string PersonJson = """
        {"id": 6384, "name": "Keanu Reeves", "biography": "Keanu Charles Reeves is a Canadian actor.", "birthday": "1964-09-02",
         "deathday": null, "place_of_birth": "Beirut, Lebanon", "known_for_department": "Acting"}
        """;

    private const string TrendingJson = """
        {"page": 1, "total_pages": 900, "results": [
          {"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "overview": "A hacker.", "poster_path": "/matrix.jpg", "vote_average": 8.2, "vote_count": 20000},
          {"id": 245891, "title": "John Wick", "release_date": "2014-10-22", "poster_path": "../evil.jpg", "vote_average": 7.4, "vote_count": 10},
          {"id": 77, "title": "Adult film", "adult": true},
          {"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg"}
        ]}
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Person_page_shows_the_biography_from_tmdb_and_keeps_it(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/person/6384", PersonJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Speed", Year: 1994)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var reeves = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", TmdbId = "6384" };
        var local = new Person { Name = "Local Actor", NameKey = "local actor" };
        var gone = new Person { Name = "Gone", NameKey = "gone", TmdbId = "999" };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(reeves, local, gone);
            db.Credits.AddRange(
                new Credit { ItemId = movie.Id, PersonId = reeves.Id, Kind = CreditKind.Actor, Order = 0 },
                new Credit { ItemId = movie.Id, PersonId = local.Id, Kind = CreditKind.Actor, Order = 1 },
                new Credit { ItemId = movie.Id, PersonId = gone.Id, Kind = CreditKind.Actor, Order = 2 });
            await db.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{reeves.Id}", userId: user));
        Assert.Equal("Keanu Charles Reeves is a Canadian actor.", view.Biography);
        Assert.Equal(new DateOnly(1964, 9, 2), view.BirthDate);
        Assert.Null(view.DeathDate);
        Assert.Equal("Beirut, Lebanon", view.BirthPlace);
        Assert.Equal("Acting", view.KnownFor);
        Assert.Equal(["Speed"], view.Items.Select(i => i.Title));

        // Gespeichert: der zweite Aufruf fragt TMDB nicht erneut, auch wenn TMDB inzwischen ausfällt.
        var calls = web.Calls;
        web.Down = true;
        var again = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{reeves.Id}", userId: user));
        Assert.Equal(view.Biography, again.Biography);
        Assert.Equal(calls, web.Calls);

        // Ohne TMDB-ID kein Abruf, bei Ausfall die Seite ohne Angaben und beim nächsten Mal ein neuer Versuch.
        Assert.Null((await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{local.Id}", userId: user))).Biography);
        Assert.Equal(calls, web.Calls);
        Assert.Null((await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{gone.Id}", userId: user))).Biography);
        await using (var db = await host.ContextAsync())
            Assert.Null(await db.People.Where(p => p.Id == gone.Id).Select(p => p.DetailsFetchedAt).SingleAsync(Ct));

        // 404 bei TMDB: gemerkt als abgefragt ohne Angaben.
        web.Down = false;
        Assert.Null((await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{gone.Id}", userId: user))).Biography);
        await using (var db = await host.ContextAsync())
            Assert.NotNull(await db.People.Where(p => p.Id == gone.Id).Select(p => p.DetailsFetchedAt).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_marks_titles_in_visible_libraries_and_watchlist_wishes(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/trending/movie/week", TrendingJson)
            .Json("/3/movie/550", """{"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg"}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var matrix = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix (local)", Year: 1999)))[0];
        var wick = (await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("John Wick", Year: 2014)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        await using (var db = await host.ContextAsync())
        {
            db.ExternalIds.AddRange(new ExternalId { ItemId = matrix.Id, Provider = "tmdb", Value = "603" }, new ExternalId { ItemId = wick.Id, Provider = "tmdb", Value = "245891" });
            await db.SaveChangesAsync(Ct);
        }

        var page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending", userId: user));
        Assert.Equal(500, page.TotalPages);
        Assert.Equal(["The Matrix", "John Wick", "Fight Club"], page.Items.Select(i => i.Title));
        Assert.Equal([matrix.Id, null, null], page.Items.Select(i => i.ItemId));
        Assert.Equal([82, 74, null], page.Items.Select(i => i.Rating));
        Assert.StartsWith("api/v1/images/tmdb/matrix.jpg?st=", page.Items[0].PosterUrl, StringComparison.Ordinal);
        Assert.Null(page.Items[1].PosterUrl);
        Assert.All(page.Items, i => Assert.False(i.Watchlist));

        // Ein Titel im Regal wird am Item gemerkt, einer außerhalb als Eintrag mit den Angaben von TMDB.
        var atItem = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "603" }, user));
        Assert.Equal(matrix.Id, atItem.ItemId);
        var wish = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "550" }, user));
        Assert.Equal(("Fight Club", 1999, (Guid?)null), (wish.Title, wish.Year, wish.ItemId));
        var again = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "550" }, user));
        Assert.Equal(wish.AddedAt, again.AddedAt);
        await using (var db = await host.ContextAsync())
            Assert.Equal(DiscoverKind.Movie, (await db.WatchlistWishes.SingleAsync(Ct)).Kind);

        // Die Liste kommt beim zweiten Mal aus dem Speicher, der Abgleich ist trotzdem frisch.
        var calls = web.Calls;
        page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending", userId: user));
        Assert.Equal([true, false, true], page.Items.Select(i => i.Watchlist));
        Assert.Equal(calls, web.Calls);
        var wishes = await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user));
        Assert.Equal(["Fight Club"], wishes.Select(w => w.Title));
        var marked = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?watchlist=true", userId: user));
        Assert.Equal([matrix.Id], marked.Items.Select(i => i.Id));

        // Ein anderer User sieht den Eintrag nicht.
        var other = await BrowseSeed.UserAsync(host, movies.Id);
        Assert.Empty(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: other)));

        // Kommt der Titel ins Regal, wird der Eintrag zum Merker am Item, mit dem alten Zeitpunkt.
        var fight = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Fight Club", Year: 1999)))[0];
        await using (var db = await host.ContextAsync())
        {
            db.ExternalIds.Add(new ExternalId { ItemId = fight.Id, Provider = "tmdb", Value = "550" });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Empty(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user)));
        await using (var db = await host.ContextAsync())
        {
            Assert.False(await db.WatchlistWishes.AnyAsync(Ct));
            var state = await db.UserItemStates.SingleAsync(s => s.UserId == user && s.ItemId == fight.Id, Ct);
            Assert.Equal(wish.AddedAt, state.WatchlistAddedAt);
        }
        marked = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?watchlist=true&sort=watchlistAddedAt&desc=true", userId: user));
        Assert.Equal([fight.Id, matrix.Id], marked.Items.Select(i => i.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_wish_becomes_an_item_mark_as_soon_as_the_title_is_matched(DatabaseKind kind)
    {
        const string FightClub = """{"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg"}""";
        var web = new FakeWeb().Json("/3/movie/550", FightClub).Json("/3/tv/550", """{"id": 550, "name": "Some Show", "first_air_date": "2001-01-01"}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var outsider = await BrowseSeed.UserAsync(host, hidden.Id);
        var wish = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "550" }, user));
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "550" }, outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", tmdbId = "550" }, user)).StatusCode);
        var fight = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Fight Club", Year: 1999)))[0];

        var marked = new TaskCompletionSource<IReadOnlyList<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>()
            .Subscribe<ItemStateChangedEvent>(e => { if (e.UserId == user) marked.TrySetResult(e.ItemIds); });
        var accepted = await host.ReadAsync<JobAccepted>(
            await host.SendAsync(HttpMethod.Post, $"/items/{fight.Id}/match", new { provider = "tmdb", value = "550" }), HttpStatusCode.Accepted);
        Assert.Equal([fight.Id], await marked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await host.WaitForJobAsync(accepted.JobId);

        // Ohne Lesen der Merkliste: der Merker steht am Item mit dem alten Zeitpunkt, die Startseite zeigt ihn.
        await using (var db = await host.ContextAsync())
        {
            var state = await db.UserItemStates.SingleAsync(s => s.UserId == user && s.ItemId == fight.Id, Ct);
            Assert.Equal(wish.AddedAt, state.WatchlistAddedAt);
            // Der Eintrag als Serie passt nicht zum Film, der des Users ohne Zugriff bleibt.
            var left = await db.WatchlistWishes.OrderBy(w => w.UserId == user).Select(w => new { w.UserId, w.Kind }).ToListAsync(Ct);
            Assert.Equal([(outsider, DiscoverKind.Movie), (user, DiscoverKind.Show)], left.Select(w => (w.UserId, w.Kind)));
        }
        var home = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home", userId: user));
        Assert.Equal([fight.Id], home.Hubs.Single(h => h.Key == WatchlistHub.Key).Items.Select(i => i.Id));
        Assert.Equal([DiscoverKind.Show],
            (await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user))).Select(w => w.Kind));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wishes_can_be_removed_and_bad_input_or_missing_tmdb_is_refused(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/tv/1399", """{"id": 1399, "name": "Game of Thrones", "first_air_date": "2011-04-17"}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var user = await host.AddUserAsync();

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", tmdbId = "1399" }, user)).StatusCode);
        Assert.Equal("discover.not_found", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", tmdbId = "1399" }, user)));
        Assert.Equal("discover.id_invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", tmdbId = "../1" }, user)));
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover?list=everything", userId: user)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/discover/watchlist/movie/1399", userId: user)).StatusCode);
        Assert.Single(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/discover/watchlist/show/1399", userId: user)).StatusCode);
        Assert.Empty(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user)));

        web.Down = true;
        Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover?category=anime", userId: user)));
    }
}
