using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// A-1 (ROADMAP M1): <c>library-delete</c> einer Bibliothek mit gut 50.000 Items samt Versionen, Dateien, Spuren und
/// externen IDs. Läuft nur mit <c>SNUGSHELF_BENCHMARK=1</c> (Minuten statt Sekunden, Start über <c>tools/bench.sh</c>), Ergebnis in DATA_MODEL
/// „Harte Löschung“. Der zweite Fall (M2 Nachzug) legt dazu 1 Mio. <c>PlayEvent</c>s von 50 Usern auf die Episoden und
/// 100.000 <c>UserItemState</c>s, die der Teilnehmer <c>history</c> je Batch mitlöscht.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class LibraryDeleteBenchmark(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int PlayEvents = 1_000_000;
    private const int Users = 50;
    private const int StatesEvery = 10;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task Library_delete_with_50000_items(DatabaseKind kind) => RunAsync(kind, withHistory: false);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task Library_delete_with_50000_items_and_1m_play_events(DatabaseKind kind) => RunAsync(kind, withHistory: true);

    private async Task RunAsync(DatabaseKind kind, bool withHistory)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Shows, host.Folder("big"));
        var folderId = library.Folders[0].Id;
        var setup = Stopwatch.StartNew();
        var count = await BenchItems.SeedShowsAsync(host.ContextAsync, library.Id, folderId, 500, ageRating: null, Ct);
        var history = withHistory ? await SeedHistoryAsync(host, library.Id) : (Events: 0, States: 0);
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
        {
            Assert.False(await check.Items.AnyAsync(Ct));
            Assert.False(await check.PlayEvents.AnyAsync(Ct));
            Assert.False(await check.UserItemStates.AnyAsync(Ct));
        }
        var line = $"A-1 {kind}: {count} items, {history.Events} play events, {history.States} states (setup {setup.Elapsed.TotalSeconds:F1} s), "
            + $"library-delete {total.Elapsed.TotalSeconds:F1} s, {batches.Count} batches of {ItemPurger.LibraryBatchSize}, "
            + $"longest {batches.Max().TotalMilliseconds:F0} ms, median {batches.Order().ElementAt(batches.Count / 2).TotalMilliseconds:F0} ms";
        await Bench.ReportAsync(line);
    }

    /// <summary>
    /// 1 Mio. Events gleichmäßig über die Episoden (Event <c>e</c>: User <c>e % 50</c>, Episode <c>(e / 50) % n</c>), jede
    /// zehnte Paarung bekommt eine <c>UserItemState</c>-Zeile. Eingefügt in Blöcken zu 20.000 je Kontext.
    /// </summary>
    private static async Task<(int Events, int States)> SeedHistoryAsync(ItemHost host, Guid libraryId)
    {
        var users = new Guid[Users];
        for (var u = 0; u < Users; u++)
            users[u] = await host.AddUserAsync();
        Guid[] episodes;
        await using (var context = await host.ContextAsync())
            episodes = await context.Items.Where(i => i.LibraryId == libraryId && i.Kind == VideoKinds.Episode).OrderBy(i => i.Id).Select(i => i.Id).ToArrayAsync(Ct);
        var start = DateTimeOffset.UtcNow.AddYears(-2);
        var states = 0;
        const int block = 20_000;
        for (var offset = 0; offset < PlayEvents; offset += block)
        {
            await using var context = await host.ContextAsync();
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var e = offset; e < Math.Min(offset + block, PlayEvents); e++)
            {
                var user = users[e % Users];
                var item = episodes[e / Users % episodes.Length];
                var playedAt = start.AddMinutes(e);
                context.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = item, PlayedAt = playedAt, Origin = PlayOrigin.Manual });
                // Nur die erste Runde über die Episoden, sonst entstünde dieselbe Paarung (Schlüssel) zweimal.
                if (e / Users < episodes.Length && e % StatesEvery == 0)
                {
                    context.UserItemStates.Add(new UserItemState { UserId = user, ItemId = item, PlayCount = 1, LastPlayedAt = playedAt, Watched = true, WatchedChangedAt = playedAt });
                    states++;
                }
            }
            await context.SaveChangesAsync(Ct);
        }
        return (PlayEvents, states);
    }
}
