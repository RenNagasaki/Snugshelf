using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// <see cref="ItemTheme"/> rows in the D53 lifecycle (D162) on both providers: a purge removes the rows of the purged
/// items and counts them, a merge drops the source's rows and keeps the target's.
/// </summary>
public sealed class ItemThemeParticipantTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ItemTheme Row(Guid itemId, string source, string? language, string path) =>
        new() { ItemId = itemId, Language = language, State = ThemeState.Local, SourceName = source, Path = path, Size = 1, UpdatedAt = T0 };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_removes_the_theme_rows_of_the_purged_item_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var removed = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Removed", removedAt: DateTimeOffset.UtcNow);
        var kept = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Kept");
        var actor = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.ItemThemes.AddRange(
                Row(removed.Id, ItemTheme.LocalSourceName, null, "/removed/theme.mp3"),
                Row(removed.Id, ItemTheme.LocalSourceName, "de", "/removed/theme.de.mp3"),
                Row(kept.Id, ItemTheme.LocalSourceName, null, "/kept/theme.mp3"));
            await db.SaveChangesAsync(Ct);
        }

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().PurgeItemAsync(removed.Id, actor, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Counters["metadata.themes"]);
        await using var check = await host.ContextAsync();
        Assert.Equal(["/kept/theme.mp3"], await check.ItemThemes.Select(t => t.Path).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_drops_the_source_rows_and_keeps_the_target_rows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var from = await host.AddItemAsync(library.Id, VideoKinds.Movie, "From");
        var into = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Into");
        await using (var db = await host.ContextAsync())
        {
            db.ItemThemes.AddRange(
                Row(from.Id, ItemTheme.LocalSourceName, null, "/from/theme.mp3"),
                Row(from.Id, ItemTheme.LocalSourceName, "de", "/from/theme.de.mp3"),
                Row(into.Id, ItemTheme.LocalSourceName, null, "/into/theme.mp3"),
                Row(into.Id, ItemTheme.TvThemesSourceName, null, "9.mp3"));
            await db.SaveChangesAsync(Ct);
        }

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(library.Id, [new ItemMergePair(from.Id, into.Id)], []);
        var counters = new PurgeCounters();
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                counters.Add(await participant.ApplyAsync(db, merge, Ct));
            }
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == from.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(2, counters["metadata.themesDropped"]);
        await using var check = await host.ContextAsync();
        Assert.Equal(
            [(into.Id, "/into/theme.mp3"), (into.Id, "9.mp3")],
            (await check.ItemThemes.OrderBy(t => t.SourceName).Select(t => new { t.ItemId, t.Path }).ToListAsync(Ct)).Select(t => (t.ItemId, t.Path)));
    }
}
