using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>AddPeopleThemeLanguages</c> (D162, work package criterion "Migration") on both providers: the D125 theme
/// columns become language-less <see cref="ItemTheme"/> rows with the item id as row id, every <c>User.Locale</c> becomes
/// unset, the filtered unique indexes refuse a second row per source and language, and Down restores the columns.
/// No dub schema (spike 2026-12-15): only <c>Item.OriginalLanguage</c> joins, <c>Credit</c> and <c>CreditKind</c> stay as before.
/// </summary>
public sealed class PeopleThemeLanguagesMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_AddPeopleThemeLanguages";

    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Item Movie(Guid libraryId, string title, int hour, ItemKind kind = ItemKind.Movie) => new()
    {
        LibraryId = libraryId, Kind = kind, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0.AddHours(hour),
    };

    private static readonly string[] DubColumns = ["DubFetchedAt", "Language", "OriginalLanguage", "WikidataId"];

    private static Task<List<string>> ColumnsAsync(SnugshelfDbContext db, DatabaseKind kind, string table) => (kind == DatabaseKind.Sqlite
            ? db.Database.SqlQueryRaw<string>("""SELECT "name" AS "Value" FROM pragma_table_info({0}) ORDER BY "name" """, table)
            : db.Database.SqlQueryRaw<string>(
                """SELECT column_name::text AS "Value" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0} ORDER BY column_name""", table))
        .ToListAsync(Ct);

    private static async Task<string> PreviousMigrationAsync(SnugshelfDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        Assert.EndsWith("_AddAddonLoaderColumns", before, StringComparison.Ordinal);
        return before;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_moves_each_theme_into_a_language_less_row_and_unsets_every_locale(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back and applies it again on its own rows.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var library = new Library { Name = "Mixed", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var local = Movie(library.Id, "Local", 1);
        var downloaded = Movie(library.Id, "Downloaded", 2, ItemKind.Show);
        var missing = Movie(library.Id, "Missing", 3, ItemKind.Show);
        var none = Movie(library.Id, "None", 4);
        var german = new User { Name = "Anna", NameKey = "ANNA", Locale = "de", CreatedAt = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Libraries.Add(library);
            db.Items.AddRange(local, downloaded, missing, none);
            db.Users.Add(german);
            await db.SaveChangesAsync(Ct);
            await db.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(db), cancellationToken: Ct);

            // The old columns are not in the model; the time comes from CreatedAt so both providers store it their way.
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Item" SET "ThemeSource" = 'Local', "ThemePath" = {0}, "ThemeSize" = 10, "ThemeUpdatedAt" = "CreatedAt" WHERE "Title" = 'Local'""",
                ["/media/movies/Local/theme.mp3"], Ct);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Item" SET "ThemeSource" = 'Downloaded', "ThemePath" = '121.mp3', "ThemeSize" = 20, "ThemeUpdatedAt" = "CreatedAt" WHERE "Title" = 'Downloaded'""", Ct);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Item" SET "ThemeSource" = 'Missing', "ThemePath" = '122.mp3', "ThemeSize" = NULL, "ThemeUpdatedAt" = "CreatedAt" WHERE "Title" = 'Missing'""", Ct);
            Assert.Equal(["de", "en"], await db.Database.SqlQueryRaw<string>("""SELECT "Locale" AS "Value" FROM "User" ORDER BY "Locale" """).ToListAsync(Ct));

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        var rows = (await check.ItemThemes.AsNoTracking().ToListAsync(Ct)).OrderBy(t => t.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                (local.Id, local.Id, (string?)null, ThemeState.Local, ItemTheme.LocalSourceName, "/media/movies/Local/theme.mp3", (long?)10, local.CreatedAt),
                (downloaded.Id, downloaded.Id, null, ThemeState.Downloaded, ItemTheme.TvThemesSourceName, "121.mp3", 20, downloaded.CreatedAt),
                (missing.Id, missing.Id, null, ThemeState.Missing, ItemTheme.TvThemesSourceName, "122.mp3", null, missing.CreatedAt),
            ],
            rows.Select(t => (t.Id, t.ItemId, t.Language, t.State, t.SourceName, t.Path, t.Size, t.UpdatedAt)));
        Assert.Equal([(string?)null, null], await check.Users.AsNoTracking().OrderBy(u => u.Name).Select(u => u.Locale).ToListAsync(Ct));
        Assert.Null((await check.Users.AsNoTracking().SingleAsync(u => u.Id == SystemUsers.DeletedId, Ct)).Locale);
        Assert.False(await check.Users.AsNoTracking().AnyAsync(u => u.ThemeOwnLanguage, Ct));
        Assert.Equal(["OriginalLanguage"], (await ColumnsAsync(check, kind, "Item")).Intersect(DubColumns));
        Assert.Equal(["Id", "ItemId", "Kind", "Order", "PersonId", "Role"], await ColumnsAsync(check, kind, "Credit"));
        Assert.Equal(["Actor", "Director", "Writer", "Producer"], Enum.GetNames<CreditKind>());
        if (kind == DatabaseKind.Sqlite)
        {
            // A table rebuild of Item would silently drop the triggers that feed the SQLite search index.
            Assert.Equal(["Item_Search_Delete", "Item_Search_Insert", "Item_Search_Update"], await check.Database.SqlQueryRaw<string>(
                """SELECT "name" AS "Value" FROM sqlite_master WHERE "type" = 'trigger' AND "tbl_name" = 'Item' ORDER BY "name" """).ToListAsync(Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_restores_the_local_row_before_the_tvthemes_row_and_drops_what_the_old_schema_cannot_hold(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var library = new Library { Name = "Shows", Type = LibraryTypeNames.Shows, CreatedAt = T0 };
        var both = Movie(library.Id, "Both", 1, ItemKind.Show);
        var tvthemes = Movie(library.Id, "TvThemes", 2, ItemKind.Show);
        var languageOnly = Movie(library.Id, "LanguageOnly", 3, ItemKind.Show);
        var user = new User { Name = "Ben", NameKey = "BEN", CreatedAt = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Libraries.Add(library);
            db.Items.AddRange(both, tvthemes, languageOnly);
            db.Users.Add(user);
            db.ItemThemes.AddRange(
                new ItemTheme { ItemId = both.Id, State = ThemeState.Downloaded, SourceName = ItemTheme.TvThemesSourceName, Path = "1.mp3", Size = 1, UpdatedAt = T0 },
                new ItemTheme { ItemId = both.Id, State = ThemeState.Local, SourceName = ItemTheme.LocalSourceName, Path = "/shows/Both/theme.mp3", Size = 2, UpdatedAt = T0.AddHours(1) },
                new ItemTheme { ItemId = both.Id, Language = "de", State = ThemeState.Local, SourceName = ItemTheme.LocalSourceName, Path = "/shows/Both/theme.de.mp3", Size = 3, UpdatedAt = T0 },
                new ItemTheme { ItemId = tvthemes.Id, State = ThemeState.Missing, SourceName = ItemTheme.TvThemesSourceName, Path = "2.mp3", UpdatedAt = T0.AddHours(2) },
                new ItemTheme { ItemId = tvthemes.Id, State = ThemeState.Downloaded, SourceName = "addon.x:main", Path = "abc.mp3", Size = 4, UpdatedAt = T0 },
                new ItemTheme { ItemId = languageOnly.Id, Language = "ja", State = ThemeState.Downloaded, SourceName = ItemTheme.TvThemesSourceName, Path = "3.mp3", Size = 5, UpdatedAt = T0 });
            both.OriginalLanguage = "ja";
            await db.SaveChangesAsync(Ct);

            await db.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(db), cancellationToken: Ct);

            var themes = await db.Database.SqlQueryRaw<string>(
                """SELECT "Title" || '|' || COALESCE("ThemeSource", '-') || '|' || COALESCE("ThemePath", '-') || '|' || COALESCE(CAST("ThemeSize" AS VARCHAR(20)), '-') AS "Value" FROM "Item" ORDER BY "Title" """)
                .ToListAsync(Ct);
            Assert.Equal(["Both|Local|/shows/Both/theme.mp3|2", "LanguageOnly|-|-|-", "TvThemes|Missing|2.mp3|-"], themes);
            Assert.Empty((await ColumnsAsync(db, kind, "Item")).Intersect(DubColumns));
            Assert.Equal(["en", "en"], await db.Database.SqlQueryRaw<string>("""SELECT "Locale" AS "Value" FROM "User" """).ToListAsync(Ct));

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        // Up again: the restored columns carry the time of the row they came from; the original language is refetched by a refresh.
        await using var check = contexts.CreateDbContext();
        var rows = (await check.ItemThemes.AsNoTracking().ToListAsync(Ct)).OrderBy(t => t.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                (both.Id, (string?)null, ThemeState.Local, ItemTheme.LocalSourceName, "/shows/Both/theme.mp3", (long?)2, T0.AddHours(1)),
                (tvthemes.Id, null, ThemeState.Missing, ItemTheme.TvThemesSourceName, "2.mp3", null, T0.AddHours(2)),
            ],
            rows.Select(t => (t.ItemId, t.Language, t.State, t.SourceName, t.Path, t.Size, t.UpdatedAt)));
        Assert.Null((await check.Items.AsNoTracking().SingleAsync(i => i.Id == both.Id, Ct)).OriginalLanguage);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_row_of_the_same_source_and_language_is_refused(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var movie = Movie(library.Id, "Movie", 1);
        ItemTheme Row(string source, string? language) =>
            new() { ItemId = movie.Id, Language = language, State = ThemeState.Local, SourceName = source, Path = $"/{source}/{language}", UpdatedAt = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            db.Libraries.Add(library);
            db.Items.Add(movie);
            db.ItemThemes.AddRange(
                Row(ItemTheme.LocalSourceName, null), Row(ItemTheme.TvThemesSourceName, null),
                Row(ItemTheme.LocalSourceName, "de"), Row(ItemTheme.LocalSourceName, "en"), Row(ItemTheme.TvThemesSourceName, "de"));
            await db.SaveChangesAsync(Ct);
        }

        foreach (var (source, language) in new[] { (ItemTheme.LocalSourceName, (string?)null), (ItemTheme.LocalSourceName, "de") })
        {
            await using var db = contexts.CreateDbContext();
            db.ItemThemes.Add(Row(source, language));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal(5, await check.ItemThemes.CountAsync(Ct));
    }
}
