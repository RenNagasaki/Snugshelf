using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Browse;

/// <summary>
/// Messwert ohne Grenze (Plan <c>m2-browse</c>): <c>GET /items</c> mit Filter und Sortierung und <c>GET /items/facets</c>
/// über 50.000 Filme je Provider, als User mit Bibliothekszugriff. Ergebnis in <c>src/Snugshelf.Metadata/CLAUDE.md</c>.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class BrowseBenchmark(PostgresFixture postgres)
{
    private const int Movies = 50_000;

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
                    LibraryId = library.Id, Kind = ItemKind.Movie, Title = title, SortTitle = title, Year = random.Next(10) == 0 ? null : 1950 + random.Next(75),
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
    }
}
