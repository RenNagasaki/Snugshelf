using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// <c>Item.Kind</c> as the value type (D165, spike of 2026-12-17) on both providers: stored as the lowercase name, and
/// equality, <c>Contains</c> over a kind list, ordering and grouping translate to SQL without client evaluation. A stored
/// value no handler registers still loads.
/// </summary>
public sealed class KindPersistenceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seeded(SnugshelfDbContextFactory Contexts, Dictionary<string, Guid> Ids);

    private static Item NewItem(Guid libraryId, ItemKind kind, string title) => new()
    {
        LibraryId = libraryId, Kind = kind, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
    };

    private static async Task<Seeded> SeedAsync(TestDatabase database)
    {
        var contexts = database.CreateContexts();
        var library = new Library { Name = "Mixed", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        Item[] items =
        [
            NewItem(library.Id, VideoKinds.Movie, "Alpha"),
            NewItem(library.Id, VideoKinds.Movie, "Beta"),
            NewItem(library.Id, VideoKinds.Show, "Gamma"),
            NewItem(library.Id, VideoKinds.Season, "Delta"),
            NewItem(library.Id, VideoKinds.Episode, "Epsilon"),
            NewItem(library.Id, VideoKinds.Clip, "Zeta"),
        ];
        await using var db = contexts.CreateDbContext();
        db.Libraries.Add(library);
        db.Items.AddRange(items);
        await db.SaveChangesAsync(Ct);
        return new Seeded(contexts, items.ToDictionary(i => i.Title, i => i.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_column_holds_the_lowercase_name(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seeded = await SeedAsync(database);
        await using var db = seeded.Contexts.CreateDbContext();

        var stored = await db.Database.SqlQueryRaw<string>("""SELECT "Kind" AS "Value" FROM "Item" ORDER BY "Title" """).ToListAsync(Ct);

        Assert.Equal(["movie", "movie", "season", "episode", "show", "clip"], stored);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Equality_translates_to_a_column_comparison(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seeded = await SeedAsync(database);
        await using var db = seeded.Contexts.CreateDbContext();
        var show = VideoKinds.Show;
        var query = db.Items.Where(i => i.Kind == show || i.Kind == VideoKinds.Movie).OrderBy(i => i.Title).Select(i => i.Id);

        var sql = query.ToQueryString();
        var ids = await query.ToListAsync(Ct);

        Assert.Contains("\"Kind\" = ", sql, StringComparison.Ordinal);
        Assert.Equal([seeded.Ids["Alpha"], seeded.Ids["Beta"], seeded.Ids["Gamma"]], ids);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Contains_over_a_kind_list_translates_on_both_providers(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seeded = await SeedAsync(database);
        await using var db = seeded.Contexts.CreateDbContext();
        IReadOnlyList<ItemKind> playable = [VideoKinds.Episode, VideoKinds.Clip];
        IReadOnlyList<ItemKind> none = [];
        var query = db.Items.Where(i => playable.Contains(i.Kind)).OrderBy(i => i.Title).Select(i => i.Id);

        var sql = query.ToQueryString();
        var ids = await query.ToListAsync(Ct);
        var empty = await db.Items.Where(i => none.Contains(i.Kind)).CountAsync(Ct);

        Assert.Contains(kind == DatabaseKind.Postgres ? "\"Kind\" = ANY (" : "\"Kind\" IN (", sql, StringComparison.Ordinal);
        Assert.Equal([seeded.Ids["Epsilon"], seeded.Ids["Zeta"]], ids);
        Assert.Equal(0, empty);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ordering_and_grouping_run_in_the_database_by_the_stored_name(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seeded = await SeedAsync(database);
        await using var db = seeded.Contexts.CreateDbContext();
        var ordered = db.Items.OrderBy(i => i.Kind).ThenBy(i => i.Title).Select(i => i.Title);
        var grouped = db.Items.GroupBy(i => i.Kind).Select(g => new { Kind = g.Key, Count = g.Count() });

        var orderSql = ordered.ToQueryString();
        var groupSql = grouped.ToQueryString();
        var titles = await ordered.ToListAsync(Ct);
        var counts = (await grouped.ToListAsync(Ct)).ToDictionary(g => g.Kind, g => g.Count);

        Assert.Contains("\"Kind\"", orderSql[orderSql.IndexOf("ORDER BY", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("\"Kind\"", groupSql[groupSql.IndexOf("GROUP BY", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal(["Zeta", "Epsilon", "Alpha", "Beta", "Delta", "Gamma"], titles);
        Assert.Equal(
            new Dictionary<ItemKind, int> { [VideoKinds.Clip] = 1, [VideoKinds.Episode] = 1, [VideoKinds.Movie] = 2, [VideoKinds.Season] = 1, [VideoKinds.Show] = 1 },
            counts);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_stored_value_no_handler_registers_loads_unchecked(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seeded = await SeedAsync(database);
        await using var db = seeded.Contexts.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Item" SET "Kind" = 'Legacy_Kind' WHERE "Title" = 'Zeta'""", Ct);

        var item = await db.Items.AsNoTracking().SingleAsync(i => i.Id == seeded.Ids["Zeta"], Ct);

        Assert.Equal(ItemKind.FromStored("Legacy_Kind"), item.Kind);
        Assert.False(ItemKind.TryParse(item.Kind.Value, out _));
    }
}
