using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Search;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Search;

/// <summary>
/// Suchindex der Welle 0a (Review Restplan M-3, Review <c>2026-11-21-m2-plans</c> B-5, H-5): gepflegt nur in der DB, folgt
/// Titeländerungen und Löschungen, faltet Akzente, deutet keine Syntax, übersteht Backup/Restore und <c>VACUUM</c>.
/// </summary>
public sealed class SearchIndexTests(PostgresFixture postgres)
{
    private static async Task<List<string>> SearchAsync(ItemHost host, string query)
    {
        await using var db = await host.ContextAsync();
        var index = host.Host.Services.GetRequiredService<IDatabaseProvider>().CreateSearchIndex();
        var hits = index.Match(db, query);
        return await db.Items.Join(hits, i => i.Id, h => h.ItemId, (i, h) => new { i.Title, h.Rank })
            .OrderByDescending(x => x.Rank).Select(x => x.Title).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Index_follows_inserts_title_changes_and_deletes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var amelie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Die fabelhafte Welt der Amélie", file: Path.Combine(folder, "a.mkv"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(folder, "m.mkv"));
        var gone = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Straßenfeger", file: Path.Combine(folder, "s.mkv"));

        Assert.Equal(["Die fabelhafte Welt der Amélie"], await SearchAsync(host, "amelie"));
        Assert.Equal(["Die fabelhafte Welt der Amélie"], await SearchAsync(host, "AMÉL fabel"));
        Assert.Equal(["The Matrix"], await SearchAsync(host, "matr"));
        Assert.Equal(["Straßenfeger"], await SearchAsync(host, "strasse"));
        Assert.Empty(await SearchAsync(host, "amelie matrix"));

        // Titeländerung wie beim Refresh: über den Kontext gespeichert, der Index zieht ohne Aufruf nach.
        await using (var db = await host.ContextAsync())
        {
            var item = await db.Items.SingleAsync(i => i.Id == amelie.Id, Ct);
            item.Title = "Amélie";
            item.OriginalTitle = "Le Fabuleux Destin d'Amélie Poulain";
            item.SortTitle = "Amelie";
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(["Amélie"], await SearchAsync(host, "poulain"));
        Assert.Empty(await SearchAsync(host, "fabelhafte"));

        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == gone.Id).ExecuteDeleteAsync(Ct);
        Assert.Empty(await SearchAsync(host, "strasse"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Migrator_backfills_keys_of_items_from_before_the_migration(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "Ärger im Paradies", file: Path.Combine(folder, "a.mkv"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, " ", file: Path.Combine(folder, "b.mkv"));
        // Stand vor AddPlayHistory: Schlüssel leer, Index ohne Text.
        await using (var db = await host.ContextAsync())
            await db.Items.ExecuteUpdateAsync(u => u.SetProperty(i => i.SortKey, "").SetProperty(i => i.SearchText, ""), Ct);
        Assert.Empty(await SearchAsync(host, "arger"));

        var updated = await host.Host.Services.GetRequiredService<DatabaseMigrator>().BackfillTextKeysAsync(Ct);

        Assert.Equal(1, updated);
        await using var check = await host.ContextAsync();
        Assert.Equal("ARGER IM PARADIES", (await check.Items.SingleAsync(i => i.Title != " ", Ct)).SortKey);
        Assert.Equal(["Ärger im Paradies"], await SearchAsync(host, "arger"));
        Assert.Equal(0, await host.Host.Services.GetRequiredService<DatabaseMigrator>().BackfillTextKeysAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Query_syntax_is_never_interpreted(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "Matrix", file: Path.Combine(folder, "m.mkv"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "Alien", file: Path.Combine(folder, "a.mkv"));

        foreach (var query in new[] { "\"", "*", "matrix OR alien", "NEAR(matrix alien)", "SearchText:matrix", "^matrix", "'; DROP TABLE \"Item\"; --", "& | ! :* ( )", "" })
        {
            var hits = await SearchAsync(host, query);
            Assert.DoesNotContain("Alien", hits);
        }
        Assert.Equal(["Matrix"], await SearchAsync(host, "\"matrix\""));
        Assert.Equal(["Matrix"], await SearchAsync(host, "matrix*"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Index_survives_backup_restore_and_vacuum(DatabaseKind kind)
    {
        var source = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var target = await TestDatabase.CreateAsync(kind, postgres, Ct);
        try
        {
            await using (var host = await StartOkAsync(source, AdminSetup))
            {
                await using var db = source.CreateContexts().CreateDbContext();
                var library = new Library { Name = "Movies", Type = ItemHost.Movies, CreatedAt = DateTimeOffset.UtcNow };
                db.Libraries.Add(library);
                for (var i = 0; i < 50; i++)
                {
                    var now = DateTimeOffset.UtcNow;
                    db.Items.Add(new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = $"Film {i:00} Überschrift", SortTitle = $"Film {i:00}", AddedAt = now, CreatedAt = now, UpdatedAt = now });
                }
                await db.SaveChangesAsync(Ct);
                // Lücken in den rowids, damit VACUUM sie neu vergeben könnte.
                await db.Items.Where(i => i.Title.StartsWith("Film 0")).ExecuteDeleteAsync(Ct);
            }
            var archive = await BackupAsync(source);
            await RestoreOkAsync(target, archive, "--keep-logins");

            await using var restored = await StartOkAsync(target);
            await using var check = target.CreateContexts().CreateDbContext();
            if (kind == DatabaseKind.Sqlite)
                await check.Database.ExecuteSqlRawAsync("VACUUM", Ct);
            var index = target.CreateProvider().CreateSearchIndex();
            var titles = await check.Items.Join(index.Match(check, "uberschrift film"), i => i.Id, h => h.ItemId, (i, _) => i.Title)
                .ToListAsync(Ct);
            Assert.Equal(40, titles.Count);
            Assert.All(titles, t => Assert.DoesNotContain("Film 0", t, StringComparison.Ordinal));
            var one = await check.Items.Join(index.Match(check, "film 42"), i => i.Id, h => h.ItemId, (i, _) => i.Title).ToListAsync(Ct);
            Assert.Contains("Film 42 Überschrift", one);
        }
        finally
        {
            source.Dispose();
            target.Dispose();
        }
    }
}
