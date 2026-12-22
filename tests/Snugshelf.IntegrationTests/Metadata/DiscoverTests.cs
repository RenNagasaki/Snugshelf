using Snugshelf.Core.Catalogue;
using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;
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
        var reeves = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "6384" };
        var local = new Person { Name = "Local Actor", NameKey = "local actor" };
        var gone = new Person { Name = "Gone", NameKey = "gone", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "999" };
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
        var atItem = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:603" }, user));
        Assert.Equal(matrix.Id, atItem.ItemId);
        var wish = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:550" }, user));
        Assert.Equal(("Fight Club", 1999, (Guid?)null), (wish.Title, wish.Year, wish.ItemId));
        var again = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:550" }, user));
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
        var wish = await host.ReadAsync<DiscoverEntry>(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:550" }, user));
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:550" }, outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "tmdb:550" }, user)).StatusCode);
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

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "tmdb:1399" }, user)).StatusCode);
        Assert.Equal("discover.not_found", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:1399" }, user)));
        Assert.Equal("discover.id_invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "tmdb:../1" }, user)));
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover?list=everything", userId: user)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/discover/watchlist/movie/tmdb:1399", userId: user)).StatusCode);
        Assert.Single(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/discover/watchlist/show/tmdb:1399", userId: user)).StatusCode);
        Assert.Empty(await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user)));

        web.Down = true;
        Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover?category=anime", userId: user)));
    }

    private static readonly (int? W, int? H) Uhd = (3840, 1600);
    private static readonly (int? W, int? H) Hd = (1920, 1080);
    private static readonly (int? W, int? H) NoSize = (null, null);

    private static Item NewItem(Guid libraryId, ItemKind kind, string title, Guid? parentId = null, int? index = null, int? parentIndex = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new Item
        {
            LibraryId = libraryId, ParentId = parentId, Kind = kind, Title = title, SortTitle = title, IndexNumber = index, ParentIndexNumber = parentIndex,
            AddedAt = now, AddedAtSource = AddedAtSource.Scan, CreatedAt = now, UpdatedAt = now,
        };
    }

    private static MediaVersion Version(Guid itemId, (int? W, int? H) size) => new() { ItemId = itemId, Width = size.W, Height = size.H };

    /// <summary>A movie with its versions and a TMDB id.</summary>
    private static async Task<Guid> MovieAsync(ItemHost host, Guid libraryId, string tmdbId, params (int? W, int? H)[] versions)
    {
        await using var db = await host.ContextAsync();
        var movie = NewItem(libraryId, VideoKinds.Movie, "Movie " + tmdbId);
        db.Items.Add(movie);
        db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = tmdbId });
        db.MediaVersions.AddRange(versions.Select(v => Version(movie.Id, v)));
        await db.SaveChangesAsync(Ct);
        return movie.Id;
    }

    /// <summary>A show with seasons and episodes, each episode with its versions.</summary>
    private static async Task<Guid> ShowAsync(ItemHost host, Guid libraryId, string tmdbId, params (int Season, int Episode, (int? W, int? H)[] Versions)[] episodes)
    {
        await using var db = await host.ContextAsync();
        var show = NewItem(libraryId, VideoKinds.Show, "Show " + tmdbId);
        db.Items.Add(show);
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = tmdbId });
        foreach (var group in episodes.GroupBy(e => e.Season))
        {
            var season = NewItem(libraryId, VideoKinds.Season, $"Season {group.Key}", show.Id, group.Key);
            db.Items.Add(season);
            foreach (var (number, episode, versions) in group)
            {
                var item = NewItem(libraryId, VideoKinds.Episode, $"Episode {number}x{episode}", season.Id, episode, number);
                db.Items.Add(item);
                db.MediaVersions.AddRange(versions.Select(v => Version(item.Id, v)));
            }
        }
        await db.SaveChangesAsync(Ct);
        return show.Id;
    }

    private static async Task<Guid> InstanceAsync(ItemHost host, ArrKind kind)
    {
        await using var db = await host.ContextAsync();
        var instance = ArrRows.Service(kind, kind.ToString(), "http://arr.example.org", DateTimeOffset.UtcNow);
        db.ExternalServices.Add(instance);
        await db.SaveChangesAsync(Ct);
        return instance.Id;
    }

    /// <summary>Hosts with request targets keep the library sync frozen, so seeded held rows stay as they are (D148).</summary>
    private static void FreezeLibrarySync(IServiceCollection services) =>
        services.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));

    private static async Task TargetAsync(ItemHost host, Guid instance, ArrKind kind, bool is4K = false, int profile = 1)
    {
        await using var db = await host.ContextAsync();
        db.ExternalServiceTargets.Add(ArrRows.Target(instance, kind, is4K ? "UHD" : "HD", profile, "/media", DateTimeOffset.UtcNow, is4K));
        await db.SaveChangesAsync(Ct);
    }

    private static ArrHoldingSeed Held(Guid instance, int entryId, DiscoverKind kind, string? tmdbId, string? tvdbId = null, List<int>? seasons = null, int profile = 1) =>
        ArrRows.Holding(instance, entryId, kind, tmdbId, tvdbId, profile, kind == DiscoverKind.Show ? seasons ?? [1] : null, DateTimeOffset.UtcNow);

    private static async Task HoldAsync(ItemHost host, params ArrHoldingSeed[] rows)
    {
        await using var db = await host.ContextAsync();
        foreach (var row in rows)
            row.AddTo(db);
        await db.SaveChangesAsync(Ct);
    }

    private static MediaRequest RequestRow(Guid userId, DiscoverKind kind, string tmdbId, bool is4K, MediaRequestStatus status, DateTimeOffset createdAt,
        Guid? instance = null, int? entry = null, List<int>? seasons = null) =>
        new()
        {
            UserId = userId, Kind = kind, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = tmdbId, Title = "T" + tmdbId, Is4K = is4K, Status = status, CreatedAt = createdAt,
            ServiceId = instance, ExternalEntryKey = ArrRows.EntryKey(entry), Seasons = seasons,
        };

    private sealed class FixedDownloads(Func<IReadOnlyCollection<RequestDownload>> current) : IRequestDownloads
    {
        public IReadOnlyCollection<RequestDownload> Current => current();
    }

    private static (QualityState, QualityState) States(Availability? availability) =>
        (availability!.Standard.State, availability.Uhd.State);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_cards_report_the_state_per_quality_with_requests_and_downloads(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/popular", """
            {"page": 1, "total_pages": 1, "results": [
              {"id": 11, "title": "Both"}, {"id": 12, "title": "Shared"}, {"id": 13, "title": "Pending"}, {"id": 14, "title": "Hidden"}, {"id": 15, "title": "Nothing"}]}
            """).Json("/3/tv/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 21, "name": "Half 4K"}]}""");
        var instance = Guid.Empty;
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            s.AddSingleton<IRequestDownloads>(new FixedDownloads(() => [new RequestDownload(instance, "7", 0.42, null)]));
        });
        instance = await InstanceAsync(host, ArrKind.Radarr);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        await MovieAsync(host, movies.Id, "11", Hd, Uhd);
        await MovieAsync(host, movies.Id, "12", Hd);
        await MovieAsync(host, hidden.Id, "14", Uhd, NoSize);
        await ShowAsync(host, shows.Id, "21", (1, 1, [Hd, Uhd]), (1, 2, [NoSize]));
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        var other = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            var t0 = DateTimeOffset.UtcNow.AddHours(-2);
            db.MediaRequests.AddRange(
                RequestRow(other, DiscoverKind.Movie, "12", false, MediaRequestStatus.Sent, t0, instance, 7),
                RequestRow(other, DiscoverKind.Movie, "12", true, MediaRequestStatus.Sent, t0.AddHours(1), instance, 7),
                RequestRow(other, DiscoverKind.Movie, "13", true, MediaRequestStatus.Pending, t0),
                RequestRow(other, DiscoverKind.Movie, "15", false, MediaRequestStatus.Declined, t0),
                RequestRow(other, DiscoverKind.Show, "11", true, MediaRequestStatus.Pending, t0, seasons: [1]));
            await db.SaveChangesAsync(Ct);
        }

        var page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=popular", userId: user));

        Assert.Equal(
            [
                (QualityState.Available, QualityState.Available),
                (QualityState.Available, QualityState.Downloading),
                (QualityState.None, QualityState.Requested),
                (QualityState.None, QualityState.None),
                (QualityState.None, QualityState.None),
            ],
            page.Items.Select(i => States(i.Availability)));
        Assert.Equal(0.42, page.Items[1].Availability!.Uhd.Progress);
        Assert.Null(page.Items[1].Availability!.Standard.Progress);

        var showPage = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=shows&list=popular", userId: user));
        Assert.Equal((QualityState.Available, QualityState.Partial), States(showPage.Items.Single().Availability));

        // The admin sees the hidden library: 4K and the version without dimensions as standard.
        var adminPage = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=popular"));
        Assert.Equal((QualityState.Available, QualityState.Available), States(adminPage.Items[3].Availability));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_an_instance_holds_are_requested_on_cards_and_downloading_with_their_queue_record(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/popular", """
            {"page": 1, "total_pages": 1, "results": [
              {"id": 31, "title": "Held"}, {"id": 32, "title": "Queued"}, {"id": 33, "title": "Local"}, {"id": 34, "title": "Elsewhere"}, {"id": 35, "title": "Free"}]}
            """).Json("/3/movie/31", """{"id": 31, "title": "Held", "release_date": "2001-01-01", "original_language": "en", "genres": []}""");
        var radarr = Guid.Empty;
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            FreezeLibrarySync(s);
            s.AddSingleton<IRequestDownloads>(new FixedDownloads(() => [new RequestDownload(radarr, "302", 0.42, null), new RequestDownload(radarr, "999", 0.9, null)]));
        });
        radarr = await InstanceAsync(host, ArrKind.Radarr);
        await TargetAsync(host, radarr, ArrKind.Radarr);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        await MovieAsync(host, movies.Id, "33", Hd);
        await MovieAsync(host, hidden.Id, "34", Hd);
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        await HoldAsync(host,
            Held(radarr, 301, DiscoverKind.Movie, "31"), Held(radarr, 302, DiscoverKind.Movie, "32"), Held(radarr, 303, DiscoverKind.Movie, "33"),
            Held(radarr, 304, DiscoverKind.Movie, "34"), Held(radarr, 305, DiscoverKind.Show, "35"));

        var page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=popular", userId: user));

        Assert.Equal(
            [
                (QualityState.Requested, QualityState.None),
                (QualityState.Downloading, QualityState.None),
                (QualityState.Available, QualityState.None),
                (QualityState.Requested, QualityState.None),
                (QualityState.None, QualityState.None),
            ],
            page.Items.Select(i => States(i.Availability)));
        Assert.Equal(0.42, page.Items[1].Availability!.Standard.Progress);
        Assert.Null(page.Items[1].Availability!.Uhd.Progress);
        var detail = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:31", userId: user));
        Assert.Equal((QualityState.Requested, QualityState.None), States(detail.Availability));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_holding_on_the_profile_of_a_sent_4K_request_counts_as_4K_and_as_standard_without_it(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/tv/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 1399, "name": "Game of Thrones"}]}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            FreezeLibrarySync(s);
        });
        var sonarr = await InstanceAsync(host, ArrKind.Sonarr);
        await TargetAsync(host, sonarr, ArrKind.Sonarr, profile: 4);
        await TargetAsync(host, sonarr, ArrKind.Sonarr, is4K: true, profile: 7);
        await HoldAsync(host, Held(sonarr, 41, DiscoverKind.Show, "1399", tvdbId: "121361", profile: 9));
        var other = await host.AddUserAsync();
        MediaRequest request;
        await using (var db = await host.ContextAsync())
        {
            request = RequestRow(other, DiscoverKind.Show, "1400", true, MediaRequestStatus.Sent, DateTimeOffset.UtcNow, sonarr, 77, [1]);
            request.TargetSettings = """{"qualityProfileId":9}""";
            db.MediaRequests.Add(request);
            await db.SaveChangesAsync(Ct);
        }

        var sent = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=shows&list=popular"));
        Assert.Equal((QualityState.None, QualityState.Requested), States(sent.Items.Single().Availability));

        await using (var db = await host.ContextAsync())
            await db.MediaRequests.Where(r => r.Id == request.Id).ExecuteDeleteAsync(Ct);
        var without = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=shows&list=popular"));
        Assert.Equal((QualityState.Requested, QualityState.None), States(without.Items.Single().Availability));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_detail_finds_a_held_show_by_tvdb_id_and_marks_only_its_held_seasons(DatabaseKind kind)
    {
        var web = ShowWeb().Json("/3/tv/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 1399, "name": "Game of Thrones"}]}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            FreezeLibrarySync(s);
        });
        var sonarr = await InstanceAsync(host, ArrKind.Sonarr);
        await TargetAsync(host, sonarr, ArrKind.Sonarr, is4K: true, profile: 8);
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        await ShowAsync(host, shows.Id, "1399", (1, 1, [Uhd]), (1, 2, [Uhd]), (2, 1, [Hd]));
        var user = await BrowseSeed.UserAsync(host, shows.Id);
        await HoldAsync(host, Held(sonarr, 41, DiscoverKind.Show, null, tvdbId: "121361", seasons: [1, 2], profile: 8));

        var view = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/show/tmdb:1399", userId: user));

        // Season 1 is present in 4K, so held changes only season 2 in 4K; season 3 is not held.
        Assert.Equal(
            [
                (0, QualityState.None, QualityState.None),
                (1, QualityState.None, QualityState.Available),
                (2, QualityState.Available, QualityState.Requested),
                (3, QualityState.None, QualityState.None),
            ],
            view.Seasons.Select(s => (s.Number, s.Standard, s.Uhd)));
        Assert.Equal((QualityState.Partial, QualityState.Requested), States(view.Availability));
        // Cards match by TMDB id only.
        var card = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=shows&list=popular", userId: user));
        Assert.Equal((QualityState.Partial, QualityState.Partial), States(card.Items.Single().Availability));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bookdb_title_held_by_an_addon_backend_service_is_requested_in_the_quality_the_backend_reads(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            FakeProviders.Use(s, new FakeWeb(), withTmdb: false);
            FreezeLibrarySync(s);
        });
        Guid shop;
        await using (var context = await host.ContextAsync())
        {
            var service = new ExternalService
            {
                AddonId = AddonFixture.Full.Id, Kind = "bookshop", Name = "Shop", BaseUrl = "http://shop.example.org", SecretEncrypted = "",
                Points = "request-backend", CreatedAt = DateTimeOffset.UtcNow,
            };
            context.ExternalServices.Add(service);
            context.ExternalServiceTargets.Add(new ExternalServiceTarget
            {
                ServiceId = service.Id, ContentKind = "series", Name = "Main", Quality = "standard", IsDefault = true, Settings = """{"shelf":"main"}""",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            var holding = new ExternalHolding
            {
                ServiceId = service.Id, ExternalEntryKey = "b-7", ContentKind = "series", QualityKey = "uhd", HeldSeasons = [1, 2], SyncedAt = DateTimeOffset.UtcNow,
            };
            context.ExternalHoldings.Add(holding);
            context.ExternalHoldingCatalogueIds.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = "bookdb", Key = "long-road" });
            await context.SaveChangesAsync(Ct);
            shop = service.Id;
        }

        var held = await host.Host.Services.GetRequiredService<IHeldTitles>().HeldForTitleAsync(DiscoverKind.Show, CatalogueId.FromStored("bookdb", "long-road"), null, Ct);
        Assert.Equal((true, shop, "b-7", "1,2"), (Assert.Single(held).Is4K, held[0].ServiceId, held[0].EntryKey, string.Join(',', held[0].Seasons!)));

        var view = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road"));
        Assert.Equal((QualityState.None, QualityState.Requested), States(view.Availability));
        var page = await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb&list=new-books"));
        Assert.Equal(
            [("long-road", QualityState.None, QualityState.Requested), ("harbour", QualityState.None, QualityState.None)],
            page.Items.Select(i => (i.CatalogueId.Key, i.Availability!.Standard.State, i.Availability.Uhd.State)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_watchlist_of_1200_wishes_answers_with_the_state_of_each(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, new FakeWeb());
            FreezeLibrarySync(s);
        });
        var radarr = await InstanceAsync(host, ArrKind.Radarr);
        await TargetAsync(host, radarr, ArrKind.Radarr);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var ids = Enumerable.Range(1, 1200).Select(i => (100000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        await using (var db = await host.ContextAsync())
        {
            db.WatchlistWishes.AddRange(ids.Select((id, i) => new WatchlistWish { UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = id, Title = "T" + id, AddedAt = start.AddSeconds(i) }));
            db.MediaRequests.Add(RequestRow(user, DiscoverKind.Movie, ids[0], true, MediaRequestStatus.Pending, start));
            await db.SaveChangesAsync(Ct);
        }
        await HoldAsync(host, [.. ids.Where((_, i) => i % 2 == 1).Select((id, i) => Held(radarr, i + 1, DiscoverKind.Movie, id))]);

        var wishes = await host.ReadAsync<List<DiscoverEntry>>(await host.SendAsync(HttpMethod.Get, "/discover/watchlist", userId: user));

        Assert.Equal(1200, wishes.Count);
        var states = wishes.ToDictionary(w => w.CatalogueId.Key, w => States(w.Availability));
        Assert.Equal((QualityState.None, QualityState.Requested), states[ids[0]]);
        Assert.Equal((QualityState.Requested, QualityState.None), states[ids[1]]);
        Assert.Equal((QualityState.None, QualityState.None), states[ids[1198]]);
        Assert.Equal((QualityState.Requested, QualityState.None), states[ids[1199]]);
        Assert.Equal(600, states.Values.Count(s => s == (QualityState.Requested, QualityState.None)));
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        private static readonly AsyncLocal<bool> Active = new();
        private int _count;

        public async Task<int> CountAsync(Func<Task> action)
        {
            Interlocked.Exchange(ref _count, 0);
            Active.Value = true;
            try
            {
                await action();
            }
            finally
            {
                Active.Value = false;
            }
            return Volatile.Read(ref _count);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active.Value)
                Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            if (Active.Value)
                Interlocked.Increment(ref _count);
            return result;
        }
    }

    private static string Results(string idField, IEnumerable<int> ids) =>
        "{\"page\": 1, \"total_pages\": 1, \"results\": [" + string.Join(", ", ids.Select(id => $"{{\"id\": {id}, \"{idField}\": \"T{id}\"}}")) + "]}";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_discover_page_of_30_titles_runs_as_many_queries_as_a_page_of_3(DatabaseKind kind)
    {
        var small = Enumerable.Range(100, 3).ToList();
        var large = Enumerable.Range(200, 30).ToList();
        var web = new FakeWeb()
            .Json("/3/movie/popular", Results("title", small)).Json("/3/movie/top_rated", Results("title", large))
            .Json("/3/tv/popular", Results("name", small)).Json("/3/tv/top_rated", Results("name", large));
        var counter = new QueryCounter();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            FreezeLibrarySync(s);
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), counter)));
        });
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        var heldOnly = new HashSet<int> { 102, 220, 221, 222, 223, 224, 225, 226, 227, 228, 229 };
        foreach (var id in small.Concat(large).Where(id => !heldOnly.Contains(id)))
        {
            await MovieAsync(host, movies.Id, id.ToString(System.Globalization.CultureInfo.InvariantCulture), Hd, Uhd);
            await ShowAsync(host, shows.Id, id.ToString(System.Globalization.CultureInfo.InvariantCulture), (1, 1, [Hd]), (1, 2, [Uhd]), (2, 1, [Hd]));
        }
        var radarr = await InstanceAsync(host, ArrKind.Radarr);
        var sonarr = await InstanceAsync(host, ArrKind.Sonarr);
        await TargetAsync(host, radarr, ArrKind.Radarr);
        await TargetAsync(host, sonarr, ArrKind.Sonarr);
        await HoldAsync(host, [.. heldOnly.SelectMany(id => new[]
        {
            Held(radarr, id, DiscoverKind.Movie, id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Held(sonarr, id, DiscoverKind.Show, id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        })]);
        await using (var db = await host.ContextAsync())
        {
            db.MediaRequests.AddRange(small.Concat(large).Select(id => RequestRow(user, DiscoverKind.Movie, id.ToString(System.Globalization.CultureInfo.InvariantCulture), true, MediaRequestStatus.Pending, DateTimeOffset.UtcNow)));
            await db.SaveChangesAsync(Ct);
        }
        bool IsHeld(DiscoverEntry entry) => heldOnly.Contains(int.Parse(entry.CatalogueId.Key, System.Globalization.CultureInfo.InvariantCulture));
        var discover = host.Host.Services.GetRequiredService<DiscoverService>();
        var viewer = (await host.Host.Services.GetRequiredService<ItemService>().ViewerAsync(user, false, Ct))!;

        foreach (var (category, list) in new[] { (DiscoverCategory.Movies, DiscoverList.Popular), (DiscoverCategory.Movies, DiscoverList.TopRated), (DiscoverCategory.Shows, DiscoverList.Popular), (DiscoverCategory.Shows, DiscoverList.TopRated) })
            Assert.Equal(200, (await discover.ListAsync(viewer, category, list, DiscoverKind.Show, 1, Ct)).Status);

        DiscoverView? view = null;
        var smallMovies = await counter.CountAsync(async () => view = (await discover.ListAsync(viewer, DiscoverCategory.Movies, DiscoverList.Popular, DiscoverKind.Show, 1, Ct)).Value);
        var largeMovies = await counter.CountAsync(async () => view = (await discover.ListAsync(viewer, DiscoverCategory.Movies, DiscoverList.TopRated, DiscoverKind.Show, 1, Ct)).Value);
        Assert.Equal(30, view!.Items.Count);
        Assert.Equal(10, view.Items.Count(IsHeld));
        Assert.All(view.Items, i => Assert.Equal(
            IsHeld(i) ? (QualityState.Requested, QualityState.Requested) : (QualityState.Available, QualityState.Available), States(i.Availability)));
        var smallShows = await counter.CountAsync(async () => view = (await discover.ListAsync(viewer, DiscoverCategory.Shows, DiscoverList.Popular, DiscoverKind.Show, 1, Ct)).Value);
        var largeShows = await counter.CountAsync(async () => view = (await discover.ListAsync(viewer, DiscoverCategory.Shows, DiscoverList.TopRated, DiscoverKind.Show, 1, Ct)).Value);
        Assert.Equal(30, view!.Items.Count);
        Assert.All(view.Items, i => Assert.Equal(
            IsHeld(i) ? (QualityState.Requested, QualityState.None) : (QualityState.Partial, QualityState.Partial), States(i.Availability)));

        Assert.True(smallMovies > 0);
        Assert.Equal(smallMovies, largeMovies);
        Assert.Equal(smallShows, largeShows);
    }

    private const string ShowDetailJson = """
        {"id": 1399, "name": "Game of Thrones", "first_air_date": "2011-04-17", "overview": "Winter.", "poster_path": "/got.jpg",
         "original_language": "en", "genres": [{"id": 18}], "external_ids": {"tvdb_id": 121361},
         "seasons": [
           {"season_number": 0, "name": "Specials", "episode_count": 1, "air_date": "2010-12-05"},
           {"season_number": 1, "name": "Season 1", "episode_count": 2, "air_date": "2011-04-17"},
           {"season_number": 2, "name": "Season 2", "episode_count": 2, "air_date": "2012-04-01"},
           {"season_number": 3, "name": "Season 3", "episode_count": 10, "air_date": "2099-01-01"}]}
        """;

    private static FakeWeb ShowWeb() => new FakeWeb().Json("/3/tv/1399", ShowDetailJson)
        .Json("/3/tv/1399/season/0", """{"episodes": [{"episode_number": 1, "air_date": "2010-12-05"}]}""")
        .Json("/3/tv/1399/season/1", """{"episodes": [{"episode_number": 1, "air_date": "2011-04-17"}, {"episode_number": 2, "air_date": "2011-04-24"}]}""")
        .Json("/3/tv/1399/season/2", """{"episodes": [{"episode_number": 1, "air_date": "2012-04-01"}, {"episode_number": 2, "air_date": "2099-04-08"}]}""")
        .Json("/3/movie/603", """{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "original_language": "en", "genres": [{"id": 28}]}""");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_detail_lists_seasons_with_their_state_per_quality_and_the_viewers_rights(DatabaseKind kind)
    {
        var web = ShowWeb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            FreezeLibrarySync(s);
        });
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var showId = await ShowAsync(host, shows.Id, "1399", (1, 1, [Hd, Uhd]), (1, 2, [Hd]), (2, 1, [NoSize]), (3, 1, [Hd]));
        var user = await BrowseSeed.UserAsync(host, shows.Id);
        var other = await host.AddUserAsync();
        var sonarr = await InstanceAsync(host, ArrKind.Sonarr);
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == user, Ct);
            (row.CanRequest, row.CanRequest4K, row.AutoApprove, row.ShowQuotaLimit, row.ShowQuotaDays) = (true, true, true, 5, 7);
            db.ExternalServiceTargets.Add(ArrRows.Target(sonarr, ArrKind.Sonarr, "Shows", 1, "/tv", DateTimeOffset.UtcNow, isDefault: true));
            var now = DateTimeOffset.UtcNow;
            db.MediaRequests.AddRange(
                RequestRow(user, DiscoverKind.Show, "77", false, MediaRequestStatus.Sent, now.AddDays(-1), seasons: [1, 2]),
                RequestRow(user, DiscoverKind.Show, "78", false, MediaRequestStatus.Declined, now.AddDays(-1), seasons: [1, 2, 3]),
                RequestRow(user, DiscoverKind.Show, "79", false, MediaRequestStatus.Available, now.AddDays(-8), seasons: [1]),
                RequestRow(other, DiscoverKind.Show, "1399", true, MediaRequestStatus.Pending, now, seasons: [2]));
            await db.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/show/tmdb:1399", userId: user));

        Assert.Equal(("Game of Thrones", 2011, "Winter.", showId, false), (view.Title, view.Year, view.Overview, view.ItemId, view.Watchlist));
        Assert.StartsWith("api/v1/images/tmdb/got.jpg?st=", view.PosterUrl, StringComparison.Ordinal);
        // 2x02 has not aired: season 2 counts only 2x01; season 3 has no aired episode and is never present.
        Assert.Equal(
            [
                (0, QualityState.None, QualityState.None),
                (1, QualityState.Available, QualityState.Partial),
                (2, QualityState.Available, QualityState.Requested),
                (3, QualityState.None, QualityState.None),
            ],
            view.Seasons.Select(s => (s.Number, s.Standard, s.Uhd)));
        Assert.Equal(("Season 3", 10, new DateOnly(2099, 1, 1)), (view.Seasons[3].Name, view.Seasons[3].EpisodeCount, view.Seasons[3].AirDate));
        Assert.Equal((QualityState.Available, QualityState.Requested), States(view.Availability));
        Assert.Equal(new RequestRightsView(true, true, false, true, false, null, 3, true, false), view.Rights);

        // An admin has every right and no quota; an unknown id is 404, a bad one 400, TMDB down 503.
        var admin = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/show/tmdb:1399"));
        Assert.Equal(new RequestRightsView(true, true, true, true, true, null, null, true, false), admin.Rights);
        Assert.Equal("discover.not_found", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover/show/tmdb:42", userId: user)));
        Assert.Equal("discover.id_invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover/episode/1399", userId: user)));
        Assert.Equal("discover.id_invalid", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover/show/tmdb:0", userId: user)));
        web.Down = true;
        Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:603", userId: user)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_movie_detail_has_no_seasons_and_a_guest_no_rights(DatabaseKind kind)
    {
        var web = ShowWeb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await MovieAsync(host, movies.Id, "603", Uhd);
        var guest = await BrowseSeed.UserAsync(host, movies.Id);
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == guest, Ct);
            (row.IsGuest, row.CanRequest, row.MovieQuotaLimit, row.MovieQuotaDays) = (true, true, 2, 30);
            await db.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:603", userId: guest));

        Assert.Equal(("The Matrix", 1999), (view.Title, view.Year));
        Assert.Empty(view.Seasons);
        Assert.Equal((QualityState.None, QualityState.Available), States(view.Availability));
        Assert.Equal(new RequestRightsView(false, false, false, false, false, 2, null, false, false), view.Rights);
        // The second call comes from memory.
        var calls = web.Calls;
        await host.ReadAsync<DiscoverTitleView>(await host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:603", userId: guest));
        Assert.Equal(calls, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_system_view_finds_titles_in_libraries_the_requester_cannot_see(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb()));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Shows, host.Folder("hidden"));
        var visibleShow = await ShowAsync(host, shows.Id, "1399", (1, 1, [Hd]), (1, 2, [Hd]));
        await ShowAsync(host, hidden.Id, "1399", (1, 1, [Uhd]), (1, 2, [Uhd]), (2, 1, [Uhd]));
        await MovieAsync(host, hidden.Id, "603", Hd);
        var user = await BrowseSeed.UserAsync(host, shows.Id);
        var check = host.Host.Services.GetRequiredService<IRequestAvailabilityCheck>();
        var viewer = await host.Host.Services.GetRequiredService<ItemService>().ViewerAsync(user, false, Ct);
        var aired = new Dictionary<int, IReadOnlyCollection<int>> { [1] = [1, 2], [2] = [1, 2] };

        var mine = await check.PresenceAsync(viewer, DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), true, aired, Ct);
        var system = await check.PresenceAsync(null, DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), true, aired, Ct);
        var systemStandard = await check.PresenceAsync(null, DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), false, aired, Ct);
        var card = await check.PresenceAsync(viewer, DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), false, null, Ct);

        Assert.Equal((LocalPresence.None, visibleShow), (mine.Title, mine.ItemId!.Value));
        Assert.Equal((LocalPresence.Partial, LocalPresence.Full, LocalPresence.Partial), (system.Title, system.Seasons[1], system.Seasons[2]));
        Assert.Equal((LocalPresence.Partial, LocalPresence.Full, LocalPresence.None), (systemStandard.Title, systemStandard.Seasons[1], systemStandard.Seasons[2]));
        Assert.Equal((LocalPresence.Full, LocalPresence.Full), (card.Title, card.Seasons[1]));
        Assert.Equal(LocalPresence.None, (await check.PresenceAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), false, null, Ct)).Title);
        Assert.Equal(LocalPresence.Full, (await check.PresenceAsync(null, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), false, null, Ct)).Title);
        Assert.Equal(LocalPresence.None, (await check.PresenceAsync(null, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), true, null, Ct)).Title);
        Assert.Equal(TitlePresence.None.Title, (await check.PresenceAsync(null, DiscoverKind.Show, TransitionalCatalogue.Tmdb("603"), false, null, Ct)).Title);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_watchlist_marks_a_visible_item_or_stores_a_wish_and_keeps_existing_entries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb()));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var matrix = await MovieAsync(host, movies.Id, "603", Hd);
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var writer = host.Host.Services.GetRequiredService<IWatchlistWriter>();
        var viewer = (await host.Host.Services.GetRequiredService<ItemService>().ViewerAsync(user, false, Ct))!;
        var wishTitle = new DiscoverTitle(DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), "Game of Thrones", 2011, null, "/got.jpg", new Dictionary<string, string> { ["tvdb"] = "121361" }, false, []);

        await writer.AddAsync(viewer, wishTitle, Ct);
        await writer.AddAsync(viewer, new DiscoverTitle(DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), "The Matrix", 1999, null, null, null, false, []), Ct);
        DateTimeOffset wishedAt, markedAt;
        await using (var db = await host.ContextAsync())
        {
            var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((user, DiscoverKind.Show, "1399", "Game of Thrones", (int?)2011, "/got.jpg"), (wish.UserId, wish.Kind, wish.CatalogueKey, wish.Title, wish.Year, wish.PosterPath));
            wishedAt = wish.AddedAt;
            markedAt = (await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user && s.ItemId == matrix, Ct)).WatchlistAddedAt!.Value;
        }

        await writer.AddAsync(viewer, wishTitle with { Title = "Renamed" }, Ct);
        await writer.AddAsync(viewer, new DiscoverTitle(DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), "The Matrix", 1999, null, null, null, false, []), Ct);
        await using (var db = await host.ContextAsync())
        {
            var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(("Game of Thrones", wishedAt), (wish.Title, wish.AddedAt));
            Assert.Equal(markedAt, (await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user && s.ItemId == matrix, Ct)).WatchlistAddedAt);
        }
    }
}
