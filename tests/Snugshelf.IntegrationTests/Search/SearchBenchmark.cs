using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Search;

namespace Snugshelf.IntegrationTests.Search;

/// <summary>
/// Messwert ohne Grenze (Plan <c>m2-search</c>): Suche über 50.000 Items je Provider, Treffer verknüpft mit
/// <c>VisibleItemsFor</c> wie im Endpunkt (<see cref="ItemSearch.FindAsync"/>). Nur mit <c>SNUGSHELF_BENCHMARK=1</c>
/// (<c>tools/bench.sh</c>), Werte in <c>src/Snugshelf.Server/Api/CLAUDE.md</c> › „Suche“.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class SearchBenchmark(PostgresFixture postgres)
{
    private const int Items = 50_000;

    private const int Rounds = 50;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Words =
        ["night", "day", "city", "river", "shadow", "garden", "storm", "winter", "summer", "secret", "empire", "ocean", "mirror", "dragon", "silent", "golden"];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Search_over_50000_items(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var random = new Random(42);
        var seed = Stopwatch.StartNew();
        for (var batch = 0; batch < Items / 5000; batch++)
        {
            await using var db = await host.ContextAsync();
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 5000; i++)
            {
                var title = $"{Words[random.Next(Words.Length)]} {Words[random.Next(Words.Length)]} {batch * 5000 + i}";
                db.Items.Add(new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = now, CreatedAt = now, UpdatedAt = now });
            }
            await db.SaveChangesAsync(Ct);
        }
        seed.Stop();

        var provider = host.Host.Services.GetRequiredService<IDatabaseProvider>();
        // Statistik wie im Betrieb (autovacuum, nächtlich db-maintenance): ohne sie schätzt Postgres die frische Tabelle auf eine Zeile.
        await provider.CreateMaintenance().RunAsync(Ct);
        var user = await host.AddUserAsync();
        await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } });
        var viewer = (await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(user, Ct))!;
        foreach (var (name, query) in new[] { ("prefix", "sha"), ("two words", "night gard"), ("rare", "12345"), ("typo", "shadw") })
        {
            var times = new List<double>();
            var hits = 0;
            for (var round = 0; round < Rounds; round++)
            {
                await using var db = await host.ContextAsync();
                var watch = Stopwatch.StartNew();
                hits = (await ItemSearch.FindAsync(db, provider.CreateSearchIndex(), host.Host.Services.GetRequiredService<IItemKinds>(), viewer, query, ItemSearch.DefaultLimit, episodes: false, Ct)).Count;
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            await Bench.ReportAsync($"search {kind} {Items} items, seed {Bench.S(seed.Elapsed)}, {name} '{query}': {hits} hits, " +
                $"p50 {Bench.Ms(Bench.Percentile(times, 50))}, p95 {Bench.Ms(Bench.Percentile(times, 95))}");
        }
    }
}
