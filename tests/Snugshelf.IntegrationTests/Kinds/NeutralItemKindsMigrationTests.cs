using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Migration <c>NeutralItemKinds</c> (D165, work package criterion "Migration") on both providers: the PascalCase values
/// of the old enum become the lowercase registered names, <c>Down</c> restores exactly the PascalCase values, and a value
/// outside the five is left as it is both ways.
/// </summary>
public sealed class NeutralItemKindsMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_NeutralItemKinds";

    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] Titles = ["A Movie", "B Show", "C Season", "D Episode", "E Clip", "F Other"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<List<string>> StoredAsync(SnugshelfDbContext db) =>
        db.Database.SqlQueryRaw<string>("""SELECT "Kind" AS "Value" FROM "Item" ORDER BY "Title" """).ToListAsync(Ct);

    private static async Task<string> PreviousMigrationAsync(SnugshelfDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        Assert.EndsWith("_ReplaceYouTubeFollowsWithAccountLinks", before, StringComparison.Ordinal);
        return before;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_lowercases_the_old_values_and_Down_restores_them_exactly(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back and seeds rows of the old schema.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var library = new Library { Name = "Mixed", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        string[] old = ["Movie", "Show", "Season", "Episode", "Clip", "Other"];
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            var before = await PreviousMigrationAsync(db);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            await OldSchemaRows.InsertAsync(db, kind, [library], Ct);
            await OldSchemaRows.InsertAsync(db, kind, Titles.Select((title, i) => new Item
            {
                LibraryId = library.Id, Kind = ItemKind.FromStored(old[i]), Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
            }), Ct);
            Assert.Equal(old, await StoredAsync(db));

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);

            Assert.Equal(["movie", "show", "season", "episode", "clip", "Other"], await StoredAsync(db));
        }

        await using (var check = contexts.CreateDbContext())
        {
            var kinds = await check.Items.AsNoTracking().OrderBy(i => i.Title).Select(i => i.Kind).ToListAsync(Ct);
            Assert.Equal(
                [VideoKinds.Movie, VideoKinds.Show, VideoKinds.Season, VideoKinds.Episode, VideoKinds.Clip, ItemKind.FromStored("Other")],
                kinds);

            await check.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(check), cancellationToken: Ct);

            Assert.Equal(old, await StoredAsync(check));
        }
    }
}
