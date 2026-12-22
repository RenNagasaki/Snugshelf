using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Sqlite.Search;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>CatalogueIds</c> (D166, work package criterion 3) on both providers: every TMDB id column becomes a catalogue
/// provider plus key, the TVDB id of a request the map <c>AlternateIds</c>, NFO sets keep a null provider, the added-at
/// sources <c>Arr</c>/<c>Nfo</c> become <c>Provider</c> with the addon id and a new <c>UpdatedAt</c>; <c>Down</c> restores the
/// old values exactly and refuses, before any change, rows of another catalogue provider or added-at provider. On SQLite
/// the full-text triggers of <c>Item</c> survive both directions.
/// </summary>
public sealed class CatalogueIdsMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_CatalogueIds";

    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> PreviousMigrationAsync(SnugshelfDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        Assert.EndsWith("_NeutralItemKinds", before, StringComparison.Ordinal);
        return before;
    }

    private static string LastMigrationOf(SnugshelfDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));

    private static Task<List<string>> TextAsync(SnugshelfDbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync(Ct);

    private static object Id(DatabaseKind kind, Guid id) => kind == DatabaseKind.Sqlite ? id.ToString().ToUpperInvariant() : id;

    private static object At(DatabaseKind kind, DateTimeOffset at) => kind == DatabaseKind.Sqlite ? at.UtcTicks : at;

    private static Item NewItem(Guid library, string title) => new()
    {
        LibraryId = library, Kind = VideoKinds.Movie, Title = title, SortTitle = title, SearchText = title.ToLowerInvariant(),
        AddedAt = T0, AddedAtSource = AddedAtSource.Scan, CreatedAt = T0, UpdatedAt = T0,
    };

    private static Task<List<Guid>> FoundAsync(SnugshelfDbContext db, string term) =>
        new SqliteSearchIndex().Match(db, term).Select(h => h.ItemId).ToListAsync(Ct);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_moves_every_tmdb_column_to_catalogue_ids_and_Down_restores_them_exactly(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back and seeds rows of the old schema.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        var friend = new User { Name = "Ben", NameKey = "BEN", CreatedAt = T0 };
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var (matrix, heat, dune) = (NewItem(library.Id, "Matrix"), NewItem(library.Id, "Heat"), NewItem(library.Id, "Dune"));
        var (keanu, nobody) = (new Person { Name = "Keanu", NameKey = "KEANU", SearchKey = "keanu" }, new Person { Name = "Nobody", NameKey = "NOBODY" });
        var (tmdbSet, nfoSet, manual) = (new Collection { Name = "Matrix Collection", NameKey = "MATRIX COLLECTION" },
            new Collection { Name = "Nfo Set", NameKey = "NFO SET" }, new Collection { Name = "Mine", NameKey = "MINE", Kind = CollectionKind.Manual });
        var (titled, plain) = (new UserNotification { UserId = user.Id, Kind = NotificationKinds.RequestAvailable, DedupeKey = "a", CreatedAt = T0, TargetKind = DiscoverKind.Movie },
            new UserNotification { UserId = user.Id, Kind = NotificationKinds.Recommendation, DedupeKey = "b", CreatedAt = T0 });
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.AddRange(user, friend, library);
            await db.SaveChangesAsync(Ct);
            await db.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(db), cancellationToken: Ct);

            await OldSchemaRows.InsertAsync(db, kind, [matrix, heat, dune], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Item" SET "AddedAtSource" = 'Arr' WHERE "Id" = {0}""", [Id(kind, matrix.Id)], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Item" SET "AddedAtSource" = 'Nfo' WHERE "Id" = {0}""", [Id(kind, heat.Id)], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Item" SET "MatchQuery" = 'dune|2021' WHERE "Id" = {0}""", [Id(kind, dune.Id)], Ct);
            await OldSchemaRows.InsertAsync(db, kind, "MediaRequest", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["UserId"] = user.Id, ["Kind"] = "Show", ["Status"] = "Pending", ["Title"] = "Thrones", ["TmdbId"] = "1399",
                ["TvdbId"] = "121361", ["Is4K"] = false, ["CreatedAt"] = T0, ["Version"] = 1L,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "MediaRequest", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["UserId"] = user.Id, ["Kind"] = "Movie", ["Status"] = "Pending", ["Title"] = "Matrix", ["TmdbId"] = "603",
                ["Is4K"] = true, ["CreatedAt"] = T0, ["Version"] = 1L,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "WatchlistWish", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["UserId"] = user.Id, ["Kind"] = "Movie", ["Title"] = "Matrix", ["TmdbId"] = "603", ["AddedAt"] = T0,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "Recommendation", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["FromUserId"] = user.Id, ["ToUserId"] = friend.Id, ["Kind"] = "Show", ["TmdbId"] = "1399", ["FromShelf"] = false,
                ["CreatedAt"] = T0,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, [titled, plain], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "UserNotification" SET "TargetTmdbId" = '603' WHERE "Id" = {0}""", [Id(kind, titled.Id)], Ct);
            await OldSchemaRows.InsertAsync(db, kind, [keanu, nobody], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Person" SET "TmdbId" = '6384', "DiscoverSeenAt" = {1} WHERE "Id" = {0}""", [Id(kind, keanu.Id), At(kind, T0)], Ct);
            await OldSchemaRows.InsertAsync(db, kind, [tmdbSet, nfoSet, manual], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Collection" SET "Kind" = 'Tmdb', "TmdbId" = '2344' WHERE "Id" = {0}""", [Id(kind, tmdbSet.Id)], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Collection" SET "Kind" = 'Tmdb' WHERE "Id" = {0}""", [Id(kind, nfoSet.Id)], Ct);
        }
        var start = DateTimeOffset.UtcNow;
        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var end = DateTimeOffset.UtcNow;

        var ronin = NewItem(library.Id, "Ronin");
        await using (var check = contexts.CreateDbContext())
        {
            var requests = await check.MediaRequests.AsNoTracking().OrderBy(r => r.Title).ToListAsync(Ct);
            Assert.Equal([("tmdb", "603", (string?)null), ("tmdb", "1399", "121361")],
                requests.Select(r => (r.CatalogueProvider, r.CatalogueKey, r.AlternateIds?.GetValueOrDefault("tvdb"))));
            Assert.Equal(["""{"tvdb":"121361"}"""], await TextAsync(check, """SELECT "AlternateIds" AS "Value" FROM "MediaRequest" WHERE "AlternateIds" IS NOT NULL"""));
            var wish = await check.WatchlistWishes.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(("tmdb", "603"), (wish.CatalogueProvider, wish.CatalogueKey));
            var recommendation = await check.Recommendations.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(("tmdb", "1399"), (recommendation.CatalogueProvider, recommendation.CatalogueKey));
            Assert.Equal([("b", null, null), ("a", "tmdb", "603")],
                (await check.UserNotifications.AsNoTracking().OrderByDescending(n => n.DedupeKey).ToListAsync(Ct))
                .Select(n => (n.DedupeKey, n.TargetCatalogueProvider, n.TargetCatalogueKey)));
            Assert.Equal([("Keanu", "tmdb", "6384", (DateTimeOffset?)T0), ("Nobody", null, null, null)],
                (await check.People.AsNoTracking().OrderBy(p => p.Name).ToListAsync(Ct)).Select(p => (p.Name, p.ProviderId, p.ProviderKey, p.CatalogueSeenAt)));
            Assert.Equal([("Matrix Collection", CollectionKind.Provider, "tmdb", "2344"), ("Mine", CollectionKind.Manual, null, null), ("Nfo Set", CollectionKind.Provider, null, null)],
                (await check.Collections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(Ct)).Select(c => (c.Name, c.Kind, c.ProviderId, c.ProviderKey)));
            var items = await check.Items.AsNoTracking().ToDictionaryAsync(i => i.Title, Ct);
            Assert.Equal((AddedAtSource.Provider, ArrAddon.AddonId), (items["Matrix"].AddedAtSource, items["Matrix"].AddedAtProvider));
            Assert.Equal((AddedAtSource.Provider, TransitionalAddedAtProviders.Nfo), (items["Heat"].AddedAtSource, items["Heat"].AddedAtProvider));
            Assert.Equal((AddedAtSource.Scan, (string?)null, "dune|2021", T0), (items["Dune"].AddedAtSource, items["Dune"].AddedAtProvider, items["Dune"].MatchKey, items["Dune"].UpdatedAt));
            // The migration time comes from the database clock, which may run a little apart from this machine's.
            foreach (var moved in new[] { items["Matrix"], items["Heat"] })
                Assert.InRange(moved.UpdatedAt, start - TimeSpan.FromMinutes(5), end + TimeSpan.FromMinutes(5));

            await OldSchemaRows.InsertAsync(check, kind, "Collection", new Dictionary<string, object> { ["Id"] = Guid.NewGuid(), ["Name"] = "Default", ["NameKey"] = "DEFAULT" }, Ct);
            Assert.Equal(["Provider"], await TextAsync(check, """SELECT "Kind" AS "Value" FROM "Collection" WHERE "Name" = 'Default'"""));
            await check.Database.ExecuteSqlRawAsync("""DELETE FROM "Collection" WHERE "Name" = 'Default'""", Ct);

            if (kind == DatabaseKind.Sqlite)
            {
                check.Items.Add(ronin);
                await check.SaveChangesAsync(Ct);
                Assert.Equal([matrix.Id], await FoundAsync(check, "matrix"));
                Assert.Equal([ronin.Id], await FoundAsync(check, "ronin"));
            }

            await check.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(check), cancellationToken: Ct);
        }

        await using var old = contexts.CreateDbContext();
        Assert.Equal(["Matrix|603|-", "Thrones|1399|121361"],
            await TextAsync(old, """SELECT "Title" || '|' || "TmdbId" || '|' || COALESCE("TvdbId", '-') AS "Value" FROM "MediaRequest" ORDER BY "Title" """));
        Assert.Equal(["603"], await TextAsync(old, """SELECT "TmdbId" AS "Value" FROM "WatchlistWish" """));
        Assert.Equal(["1399"], await TextAsync(old, """SELECT "TmdbId" AS "Value" FROM "Recommendation" """));
        Assert.Equal(["a|603", "b|-"], await TextAsync(old, """SELECT "DedupeKey" || '|' || COALESCE("TargetTmdbId", '-') AS "Value" FROM "UserNotification" ORDER BY "DedupeKey" """));
        Assert.Equal(["Keanu|6384|seen", "Nobody|-|-"], await TextAsync(old,
            """SELECT "Name" || '|' || COALESCE("TmdbId", '-') || '|' || CASE WHEN "DiscoverSeenAt" IS NULL THEN '-' ELSE 'seen' END AS "Value" FROM "Person" ORDER BY "Name" """));
        Assert.Equal(["Matrix Collection|Tmdb|2344", "Mine|Manual|-", "Nfo Set|Tmdb|-"],
            await TextAsync(old, """SELECT "Name" || '|' || "Kind" || '|' || COALESCE("TmdbId", '-') AS "Value" FROM "Collection" ORDER BY "Name" """));
        var titles = kind == DatabaseKind.Sqlite ? "Dune|Scan|dune|2021,Heat|Nfo|-,Matrix|Arr|-,Ronin|Scan|-" : "Dune|Scan|dune|2021,Heat|Nfo|-,Matrix|Arr|-";
        Assert.Equal(titles.Split(','),
            await TextAsync(old, """SELECT "Title" || '|' || "AddedAtSource" || '|' || COALESCE("MatchQuery", '-') AS "Value" FROM "Item" ORDER BY "Title" """));
        var columns = await OldSchemaRows.ColumnsAsync(old, kind, "Item", Ct);
        Assert.DoesNotContain("AddedAtProvider", columns);
        Assert.DoesNotContain("MatchKey", columns);
        Assert.Empty((await OldSchemaRows.ColumnsAsync(old, kind, "MediaRequest", Ct)).Intersect(["CatalogueProvider", "CatalogueKey", "AlternateIds"]));
        if (kind == DatabaseKind.Postgres)
        {
            // SQLite rebuilds Collection from the model before the migration, which declares no default.
            await OldSchemaRows.InsertAsync(old, kind, "Collection", new Dictionary<string, object> { ["Id"] = Guid.NewGuid(), ["Name"] = "Default", ["NameKey"] = "DEFAULT" }, Ct);
            Assert.Equal(["Tmdb"], await TextAsync(old, """SELECT "Kind" AS "Value" FROM "Collection" WHERE "Name" = 'Default'"""));
        }

        if (kind == DatabaseKind.Sqlite)
        {
            var sicario = NewItem(library.Id, "Sicario");
            await OldSchemaRows.InsertAsync(old, kind, [sicario], Ct);
            Assert.Equal([matrix.Id], await FoundAsync(old, "matrix"));
            Assert.Equal([sicario.Id], await FoundAsync(old, "sicario"));
        }
    }

    public static TheoryData<DatabaseKind, string> ForeignRows => new()
    {
        { DatabaseKind.Sqlite, "request" },
        { DatabaseKind.Sqlite, "item" },
        { DatabaseKind.Postgres, "request" },
        { DatabaseKind.Postgres, "item" },
    };

    [Theory]
    [MemberData(nameof(ForeignRows))]
    public async Task Down_refuses_another_provider_and_leaves_the_data_unchanged(DatabaseKind kind, string foreign)
    {
        // Empty: the test tries to roll the migration back.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var item = NewItem(library.Id, "Matrix");
        if (foreign == "item")
            (item.AddedAtSource, item.AddedAtProvider) = (AddedAtSource.Provider, "x.y");
        var request = new MediaRequest
        {
            UserId = user.Id, Kind = DiscoverKind.Movie, Title = "Matrix", CreatedAt = T0, CatalogueKey = "603",
            CatalogueProvider = foreign == "request" ? "other" : TransitionalCatalogue.TmdbProviderId,
        };
        DateTimeOffset stamped;
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.AddRange(user, library, item);
            await db.SaveChangesAsync(Ct);
            stamped = (await db.Items.AsNoTracking().SingleAsync(Ct)).UpdatedAt;
            await db.GetService<IMigrator>().MigrateAsync(LastMigrationOf(db), cancellationToken: Ct);
            // MediaRequest changed in a later migration: the row goes in with the column set of this one.
            await OldSchemaRows.InsertAsync(db, kind, [request], Ct);

            var refused = await Assert.ThrowsAnyAsync<DbException>(async () => await db.GetService<IMigrator>().MigrateAsync(await PreviousMigrationAsync(db), cancellationToken: Ct));
            Assert.Contains(kind == DatabaseKind.Sqlite ? "CHECK constraint failed: Foreign'" : "CatalogueIds cannot be reverted", refused.Message, StringComparison.Ordinal);
        }

        await using var check = contexts.CreateDbContext();
        Assert.EndsWith(Migration, (await check.Database.GetAppliedMigrationsAsync(Ct)).Last(), StringComparison.Ordinal);
        var stored = await TextAsync(check, """SELECT "CatalogueProvider" || ':' || "CatalogueKey" AS "Value" FROM "MediaRequest" """);
        Assert.Equal([request.CatalogueProvider + ":603"], stored);
        var kept = await check.Items.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((item.AddedAtSource, item.AddedAtProvider, stamped), (kept.AddedAtSource, kept.AddedAtProvider, kept.UpdatedAt));
    }
}
