using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Cost of the TMDB provider path (plan <c>m8-tmdb-nfo-addons</c>): the catalogue ids of 500 movies through
/// <c>GET /admin/content</c> (three pages) and a library refresh of 200 movies (job start to end) against a TMDB that answers
/// at once. Median of 5 runs after 5 warm-ups. HTTP and stored data only, so it compares two builds. Run it with
/// <c>DOTNET_TieredCompilation=0</c>: otherwise the SQLite refresh varies by more than the 20 % the plan allows.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ProviderBenchmark(PostgresFixture postgres)
{
    private const int Listed = 500;
    private const int Refreshed = 200;
    private const int FirstRefreshedId = 10_001;
    private const int Year = 2000;
    private const int Runs = 5;
    private const int Warmups = 5;
    private const int PageSize = 200;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Catalogue_ids_of_500_items_and_a_refresh_of_200(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        var tmdb = new InstantMovies();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, tmdb));
        var listed = await SeedAsync(host, "Listed", 1, Listed);
        var refreshed = await SeedAsync(host, "Refreshed", FirstRefreshedId, Refreshed);

        var ids = new List<double>();
        for (var run = 0; run < Warmups + Runs; run++)
        {
            var watch = Stopwatch.StartNew();
            var keys = await CatalogueKeysAsync(host, listed);
            watch.Stop();
            Assert.Equal(Enumerable.Range(1, Listed), keys.Order());
            if (run >= Warmups)
                ids.Add(watch.Elapsed.TotalMilliseconds);
        }

        var refreshes = new List<double>();
        for (var run = 0; run < Warmups + Runs; run++)
        {
            var calls = tmdb.Calls;
            var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{refreshed}/refresh"), HttpStatusCode.Accepted);
            var job = await host.WaitForJobAsync(accepted.JobId);
            Assert.Equal(Refreshed, tmdb.Calls - calls);
            if (run >= Warmups)
                refreshes.Add((job.FinishedAt!.Value - job.StartedAt!.Value).TotalMilliseconds);
        }
        await using (var db = await host.ContextAsync())
        {
            var plots = await db.Items.Where(i => i.LibraryId == refreshed).Select(i => i.Summary).ToListAsync(Ct);
            Assert.Equal(Enumerable.Range(FirstRefreshedId, Refreshed).Select(n => $"Plot of {n}."), plots.Order(StringComparer.Ordinal));
        }

        await Bench.ReportAsync($"Provider {kind}: catalogue ids of {Listed} items median {Median(ids)}, refresh of {Refreshed} items median {Median(refreshes)} "
            + $"({Runs} runs; ids {All(ids)}; refresh {All(refreshes)})");
    }

    private static string Median(List<double> values) => Bench.Percentile(values, 50).ToString("F1", CultureInfo.InvariantCulture) + " ms";

    private static string All(List<double> values) => string.Join(" ", values.Select(v => v.ToString("F1", CultureInfo.InvariantCulture)));

    private static async Task<List<int>> CatalogueKeysAsync(ItemHost host, Guid library)
    {
        var keys = new List<int>();
        for (var page = 1; keys.Count < Listed; page++)
        {
            var content = await host.ReadAsync<AdminContentPage>(
                await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={library}&page={page}&pageSize={PageSize}"));
            Assert.Equal(Math.Min(PageSize, Listed - keys.Count), content.Items.Count);
            keys.AddRange(content.Items.Select(i => int.Parse(i.CatalogueId!.Value.Key, CultureInfo.InvariantCulture)));
        }
        return keys;
    }

    private static async Task<Guid> SeedAsync(ItemHost host, string name, int firstId, int count)
    {
        var library = await host.CreateLibraryAsync(name, ItemHost.Movies, host.Folder(name.ToLowerInvariant()));
        var now = DateTimeOffset.UtcNow;
        await using var db = await host.ContextAsync();
        foreach (var id in Enumerable.Range(firstId, count))
        {
            var title = $"Movie {id}";
            // Title, year and match key as after a match, otherwise every refresh searches first (D119).
            var movie = new Item
            {
                LibraryId = library.Id, Kind = VideoKinds.Movie, Title = title, SortTitle = title, Year = Year, MatchKey = $"{title}|{Year}",
                AddedAt = now, AddedAtSource = AddedAtSource.Scan, CreatedAt = now, UpdatedAt = now,
            };
            db.Items.Add(movie);
            db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = id.ToString(CultureInfo.InvariantCulture) });
        }
        await db.SaveChangesAsync(Ct);
        return library.Id;
    }

    /// <summary>TMDB details of any movie id without a delay: genres, a rating and five actors, no images.</summary>
    private sealed class InstantMovies : DelayedHandler
    {
        protected override TimeSpan DelayFor(HttpRequestMessage request) => TimeSpan.Zero;

        protected override HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var segments = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments is not ["3", "movie", var id])
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            var cast = string.Join(',', Enumerable.Range(1, 5).Select(n => $$"""{"id":{{id}}{{n}},"order":{{n}},"name":"Actor {{id}} {{n}}","character":"Role {{n}}"}"""));
            var body = $$$"""
                {"id":{{{id}}},"title":"Movie {{{id}}}","original_title":"Movie {{{id}}}","original_language":"en","release_date":"{{{Year}}}-01-01","runtime":100,
                 "overview":"Plot of {{{id}}}.","vote_average":7.5,"vote_count":100,"genres":[{"id":18,"name":"Drama"},{"id":28,"name":"Action"}],
                 "external_ids":{"imdb_id":"tt{{{id}}}"},"credits":{"cast":[{{{cast}}}],"crew":[]}}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
