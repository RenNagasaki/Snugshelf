using System.Diagnostics;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Browse;

/// <summary>
/// Messwert ohne Grenze (Plan <c>m2-browse</c>): <c>GET /items</c> mit Filter und Sortierung und <c>GET /items/facets</c>
/// über 50.000 Filme je Provider, als User mit Bibliothekszugriff. Ergebnis in <c>src/Snugshelf.Metadata/CLAUDE.md</c>.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class BrowseBenchmark(PostgresFixture postgres)
{
    private const int Movies = 50_000;

    private const int Shows = 1_000;

    private const int SeasonsPerShow = 2;

    private const int EpisodesPerSeason = 10;

    private const int Rounds = 50;

    private const int ColdRounds = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] GenreNames = ["Action", "Comedy", "Drama", "Horror", "Science Fiction"];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Grid_queries_over_50000_movies(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Movies, host.Folder("big"));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var seed = Stopwatch.StartNew();
        List<Guid> genreIds;
        await using (var db = await host.ContextAsync())
        {
            var genres = GenreNames.Select(n => new Genre { Name = n, NameKey = n.ToLowerInvariant() }).ToList();
            db.Genres.AddRange(genres);
            await db.SaveChangesAsync(Ct);
            genreIds = [.. genres.Select(g => g.Id)];
        }
        var random = new Random(42);
        for (var batch = 0; batch < Movies; batch += 5000)
        {
            await using var db = await host.ContextAsync();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var n = batch; n < batch + 5000; n++)
            {
                var added = BrowseSeed.Base.AddMinutes(random.Next(0, 500_000));
                var title = $"{(char)('A' + random.Next(26))}movie {n.ToString(CultureInfo.InvariantCulture)}";
                var item = new Item
                {
                    LibraryId = library.Id, Kind = VideoKinds.Movie, Title = title, SortTitle = title, Year = random.Next(10) == 0 ? null : 1950 + random.Next(75),
                    Rating = random.Next(4) == 0 ? null : random.Next(101), AddedAt = added, CreatedAt = added, UpdatedAt = added,
                };
                db.Items.Add(item);
                db.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = genreIds[n % genreIds.Count] });
                var uhd = n % 5 == 0;
                db.MediaVersions.Add(new MediaVersion { ItemId = item.Id, Width = uhd ? 3840 : 1920, Height = uhd ? 2160 : 1080 });
                if (n % 10 == 0)
                    db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = item.Id, Watched = n % 20 == 0, Rating = random.Next(101) });
            }
            await db.SaveChangesAsync(Ct);
        }
        seed.Stop();
        // Statistik wie im Betrieb (autovacuum, nächtlich db-maintenance): ohne sie schätzt Postgres die frische Tabelle auf eine Zeile.
        await host.Host.Services.GetRequiredService<IDatabaseProvider>().CreateMaintenance().RunAsync(Ct);

        var queries = new[]
        {
            $"libraryId={library.Id}&kind=movie",
            $"libraryId={library.Id}&kind=movie&startAt=M",
            $"libraryId={library.Id}&kind=movie&genre=drama&sort=year&desc=true&watched=false",
            $"libraryId={library.Id}&kind=movie&resolution=uhd&sort=addedAt&desc=true",
            $"libraryId={library.Id}&kind=movie&yearFrom=1990&yearTo=2000&sort=rating",
            $"libraryId={library.Id}&kind=movie&sort=userRating&desc=true",
        };
        var lines = new List<string>();
        foreach (var query in queries)
        {
            // Warm (Pläne, Verbindungen), dann erste und fünfte Seite zu 100 und die Facetten über dieselben Filter.
            await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{query}", userId: user));
            var first = Stopwatch.StartNew();
            var page = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{query}", userId: user));
            first.Stop();
            for (var n = 0; n < 3 && page.NextCursor is { } cursor; n++)
                page = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{query}&cursor={Uri.EscapeDataString(cursor)}", userId: user));
            var later = Stopwatch.StartNew();
            if (page.NextCursor is { } fifth)
                await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{query}&cursor={Uri.EscapeDataString(fifth)}", userId: user));
            later.Stop();
            var facetQuery = string.Join('&', query.Split('&').Where(p => !p.StartsWith("sort=", StringComparison.Ordinal) && !p.StartsWith("desc=", StringComparison.Ordinal) && !p.StartsWith("startAt=", StringComparison.Ordinal)));
            await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{facetQuery}", userId: user));
            var facets = Stopwatch.StartNew();
            var counts = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{facetQuery}", userId: user));
            facets.Stop();
            lines.Add($"{query.Replace($"libraryId={library.Id}&", "", StringComparison.Ordinal)}: page 1 {Bench.Ms(first.Elapsed.TotalMilliseconds)}, "
                + $"page 5 {Bench.Ms(later.Elapsed.TotalMilliseconds)}, facets {Bench.Ms(facets.Elapsed.TotalMilliseconds)} ({counts.Total} hits)");
        }
        await Bench.ReportAsync($"Browse {kind}: {Movies} movies seeded in {Bench.S(seed.Elapsed)}; " + string.Join("; ", lines));
        await RandomCarouselAsync(host, kind, library.Id, user);
    }

    /// <summary>
    /// Random home carousel (D152) over the 50,000 movies plus a series library (shows, seasons, episodes, the series
    /// EXISTS of the candidate query): the hub (warm candidate cache), the database parts the cache replaces, the whole
    /// <c>GET /home</c>, a new seed per round, and the cold hub after an invalidation. Target warm hub p95 &lt; 70 ms on both
    /// providers (D154).
    /// </summary>
    private static async Task RandomCarouselAsync(ItemHost host, DatabaseKind kind, Guid movies, Guid user)
    {
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var added = BrowseSeed.Base;
        for (var batch = 0; batch < Shows; batch += 500)
        {
            await using var db = await host.ContextAsync();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var n = batch; n < batch + 500; n++)
            {
                var title = $"Show {n.ToString(CultureInfo.InvariantCulture)}";
                var show = new Item { LibraryId = shows.Id, Kind = VideoKinds.Show, Title = title, SortTitle = title, AddedAt = added, CreatedAt = added, UpdatedAt = added };
                db.Items.Add(show);
                for (var s = 1; s <= SeasonsPerShow; s++)
                {
                    var season = new Item { LibraryId = shows.Id, Kind = VideoKinds.Season, ParentId = show.Id, IndexNumber = s, Title = $"S{s}", SortTitle = $"S{s}", AddedAt = added, CreatedAt = added, UpdatedAt = added };
                    db.Items.Add(season);
                    for (var e = 1; e <= EpisodesPerSeason; e++)
                        db.Items.Add(new Item { LibraryId = shows.Id, Kind = VideoKinds.Episode, ParentId = season.Id, IndexNumber = e, Title = $"E{e}", SortTitle = $"E{e}", AddedAt = added, CreatedAt = added, UpdatedAt = added });
                }
            }
            await db.SaveChangesAsync(Ct);
        }
        await host.Host.Services.GetRequiredService<IDatabaseProvider>().CreateMaintenance().RunAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { movies, shows.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/home-carousel", new { mode = "random", libraryIds = new[] { movies, shows.Id } }, user)).StatusCode);
        var viewer = (await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(user, Ct))!;
        var hub = host.Host.Services.GetServices<IHomeHub>().OfType<FeaturedHub>().Single();
        var cache = host.Host.Services.GetRequiredService<IFeaturedCandidateCache>();

        var hubTimes = new List<double>();
        var homeTimes = new List<double>();
        var libraryHomeTimes = new List<double>();
        var movieTimes = new List<double>();
        var showTimes = new List<double>();
        var pickTimes = new List<double>();
        for (var round = -3; round < Rounds; round++)
        {
            await using (var db = await host.ContextAsync())
            {
                var part = Stopwatch.StartNew();
                var movieIds = await FeaturedHub.MovieCandidatesAsync(db, host.Host.Services.GetRequiredService<IItemKinds>(), viewer, [movies, shows.Id], Ct);
                var movieMs = part.Elapsed.TotalMilliseconds;
                part.Restart();
                var showIds = await FeaturedHub.ShowCandidatesAsync(db, host.Host.Services.GetRequiredService<IItemKinds>(), viewer, [movies, shows.Id], Ct);
                var showMs = part.Elapsed.TotalMilliseconds;
                part.Restart();
                RandomPick.Take([.. movieIds, .. showIds], FeaturedHub.Limit, round);
                var pickMs = part.Elapsed.TotalMilliseconds;
                if (round >= 0)
                {
                    movieTimes.Add(movieMs);
                    showTimes.Add(showMs);
                    pickTimes.Add(pickMs);
                }
            }
            await using (var db = await host.ContextAsync())
            {
                var watch = Stopwatch.StartNew();
                var result = await hub.GetAsync(db, viewer, new HomeContext(DateTimeOffset.UtcNow, HomeEndpoints.HubLimit, round), Ct);
                watch.Stop();
                Assert.Equal(FeaturedHub.Limit, Assert.Single(result).ItemIds.Count);
                if (round >= 0)
                    hubTimes.Add(watch.Elapsed.TotalMilliseconds);
            }
            var home = Stopwatch.StartNew();
            await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, $"/home?seed={round}", userId: user));
            home.Stop();
            if (round >= 0)
                homeTimes.Add(home.Elapsed.TotalMilliseconds);
            // Library Start tab (D155): the same hubs limited to one library plus the hub unwatched.
            var libraryHome = Stopwatch.StartNew();
            var scoped = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, $"/home?seed={round}&libraryId={movies}", userId: user));
            libraryHome.Stop();
            Assert.Equal(HomeEndpoints.HubLimit, scoped.Hubs.Single(h => h.Key == UnwatchedHub.Key).Items.Count);
            if (round >= 0)
                libraryHomeTimes.Add(libraryHome.Elapsed.TotalMilliseconds);
        }
        // Cold: the first hub call after both libraries were invalidated, which loads the cache again.
        var coldTimes = new List<double>();
        for (var round = 0; round < ColdRounds; round++)
        {
            cache.Invalidate(movies);
            cache.Invalidate(shows.Id);
            await using var db = await host.ContextAsync();
            var watch = Stopwatch.StartNew();
            await hub.GetAsync(db, viewer, new HomeContext(DateTimeOffset.UtcNow, HomeEndpoints.HubLimit, round), Ct);
            coldTimes.Add(watch.Elapsed.TotalMilliseconds);
        }
        int candidates;
        await using (var db = await host.ContextAsync())
            candidates = (await FeaturedHub.CandidatesAsync(db, host.Host.Services.GetRequiredService<IItemKinds>(), viewer, [movies, shows.Id], Ct)).Count;
        Assert.Equal(Movies + Shows, candidates);
        await Bench.ReportAsync($"Random carousel {kind}: {candidates} candidates ({Movies} movies, {Shows} shows with {Shows * SeasonsPerShow * EpisodesPerSeason} episodes), "
            + $"{Rounds} seeds: hub p50 {Bench.Ms(Bench.Percentile(hubTimes, 50))}, p95 {Bench.Ms(Bench.Percentile(hubTimes, 95))}; "
            + $"GET /home p50 {Bench.Ms(Bench.Percentile(homeTimes, 50))}, p95 {Bench.Ms(Bench.Percentile(homeTimes, 95))}; "
            + $"GET /home?libraryId (movies) p50 {Bench.Ms(Bench.Percentile(libraryHomeTimes, 50))}, p95 {Bench.Ms(Bench.Percentile(libraryHomeTimes, 95))}; "
            + $"parts p95: movies {Bench.Ms(Bench.Percentile(movieTimes, 95))}, series {Bench.Ms(Bench.Percentile(showTimes, 95))}, "
            + $"pick {Bench.Ms(Bench.Percentile(pickTimes, 95))}; "
            + $"cold hub after an invalidation ({ColdRounds} times) p50 {Bench.Ms(Bench.Percentile(coldTimes, 50))}, max {Bench.Ms(coldTimes.Max())}");
    }
}
