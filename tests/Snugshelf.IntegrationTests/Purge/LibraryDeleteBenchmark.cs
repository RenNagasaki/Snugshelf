using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// A-1 (ROADMAP M1): <c>library-delete</c> einer Bibliothek mit gut 50.000 Items samt Versionen, Dateien, Spuren und
/// externen IDs. Läuft nur mit <c>SNUGSHELF_BENCHMARK=1</c> (Minuten statt Sekunden), Ergebnis in DATA_MODEL
/// „Harte Löschung“. <c>PlayEvent</c> gibt es erst mit M2, die Messung mit 1 Mio. Events folgt dann.
/// </summary>
public sealed class LibraryDeleteBenchmark(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_with_50000_items(DatabaseKind kind)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK") == "1", "Benchmark, only with SNUGSHELF_BENCHMARK=1.");
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Shows, host.Folder("big"));
        var folderId = library.Folders[0].Id;
        var setup = Stopwatch.StartNew();
        var count = 0;
        var now = DateTimeOffset.UtcNow;
        for (var s = 0; s < 500; s++)
        {
            await using var context = await host.ContextAsync();
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            var show = new Item { LibraryId = library.Id, Kind = ItemKind.Show, Title = $"Show {s}", SortTitle = $"show {s}", AddedAt = now, UpdatedAt = now };
            context.Items.Add(show);
            context.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = s.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            count++;
            for (var n = 1; n <= 10; n++)
            {
                var season = new Item { LibraryId = library.Id, ParentId = show.Id, Kind = ItemKind.Season, IndexNumber = n, Title = $"Season {n}", SortTitle = $"season {n}", AddedAt = now, UpdatedAt = now };
                context.Items.Add(season);
                count++;
                for (var e = 1; e <= 9; e++)
                {
                    var episode = new Item { LibraryId = library.Id, ParentId = season.Id, Kind = ItemKind.Episode, IndexNumber = e, Title = $"E{e}", SortTitle = $"e{e}", AddedAt = now, UpdatedAt = now };
                    var version = new MediaVersion { ItemId = episode.Id };
                    var file = new MediaFile { MediaVersionId = version.Id, LibraryFolderId = folderId, Path = $"/big/{s}/{n}/{e}.mkv", MTime = now, Size = 1 };
                    context.AddRange(episode, version, file, new MediaStream { MediaFileId = file.Id, Type = MediaStreamType.Video });
                    context.ExternalIds.Add(new ExternalId { ItemId = episode.Id, Provider = "tmdb", Value = $"{s}-{n}-{e}" });
                    count++;
                }
            }
            await context.SaveChangesAsync(Ct);
        }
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
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK_OUT") is { Length: > 0 } output)
            await File.AppendAllTextAsync(output, line + Environment.NewLine, Ct);
    }
}
