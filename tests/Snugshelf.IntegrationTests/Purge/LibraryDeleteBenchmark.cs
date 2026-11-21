using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// A-1 (ROADMAP M1): <c>library-delete</c> einer Bibliothek mit gut 50.000 Items samt Versionen, Dateien, Spuren und
/// externen IDs. Läuft nur mit <c>SNUGSHELF_BENCHMARK=1</c> (Minuten statt Sekunden, Start über <c>tools/bench.sh</c>), Ergebnis in DATA_MODEL
/// „Harte Löschung“. <c>PlayEvent</c> gibt es erst mit M2, die Messung mit 1 Mio. Events folgt dann.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class LibraryDeleteBenchmark(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_with_50000_items(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Shows, host.Folder("big"));
        var folderId = library.Folders[0].Id;
        var setup = Stopwatch.StartNew();
        var count = await BenchItems.SeedShowsAsync(host.ContextAsync, library.Id, folderId, 500, ageRating: null, Ct);
        var now = DateTimeOffset.UtcNow;
        await using (var context = await host.ContextAsync())
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, now), Ct);
        setup.Stop();

        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        var batches = new List<TimeSpan>();
        var last = Stopwatch.StartNew();
        var total = Stopwatch.StartNew();
        var result = await purger.DeleteLibraryAsync(library.Id, _ =>
        {
            batches.Add(last.Elapsed);
            last.Restart();
        }, Ct);
        total.Stop();

        Assert.True(result.Succeeded);
        await using (var check = await host.ContextAsync())
            Assert.False(await check.Items.AnyAsync(Ct));
        var line = $"A-1 {kind}: {count} items (setup {setup.Elapsed.TotalSeconds:F1} s), library-delete {total.Elapsed.TotalSeconds:F1} s, "
            + $"{batches.Count} batches of {ItemPurger.LibraryBatchSize}, longest {batches.Max().TotalMilliseconds:F0} ms, "
            + $"median {batches.Order().ElementAt(batches.Count / 2).TotalMilliseconds:F0} ms";
        await Bench.ReportAsync(line);
    }
}
