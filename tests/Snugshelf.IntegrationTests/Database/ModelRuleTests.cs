using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>Modell-Regeln aus DATABASE.md auf beiden Providern: UTC auf Mikrosekunden, GUIDv7, Version als Concurrency Token.</summary>
public sealed class ModelRuleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(TestDatabase Db, SnugshelfDbContextFactory Contexts)> MigratedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        // Empty: the tests use DatabaseInfo as a scratch table and expect it without the meta row of a start.
        var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = db.CreateContexts();
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        return (db, contexts);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Times_come_back_in_utc_and_sort_by_instant(DatabaseKind kind)
    {
        var (db, contexts) = await MigratedAsync(kind, postgres);
        using var _ = db;
        var early = new DateTimeOffset(2026, 11, 18, 23, 30, 0, TimeSpan.FromHours(2)); // 21:30 UTC
        var late = new DateTimeOffset(2026, 11, 18, 22, 0, 0, TimeSpan.Zero);

        await using (var write = contexts.CreateDbContext())
        {
            write.DatabaseInfo.AddRange(
                new DatabaseInfo { Provider = "late", CreatedAt = late },
                new DatabaseInfo { Provider = "early", CreatedAt = early });
            await write.SaveChangesAsync(Ct);
        }

        await using var read = contexts.CreateDbContext();
        var rows = await read.DatabaseInfo.OrderBy(i => i.CreatedAt).ToListAsync(Ct);
        Assert.Equal(["early", "late"], rows.Select(r => r.Provider));
        Assert.All(rows, r => Assert.Equal(TimeSpan.Zero, r.CreatedAt.Offset));
        Assert.Equal(early, rows[0].CreatedAt);
        Assert.Single(await read.DatabaseInfo.Where(i => i.CreatedAt > early).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Times_are_cut_to_microseconds_in_memory_and_in_the_database(DatabaseKind kind)
    {
        var (db, contexts) = await MigratedAsync(kind, postgres);
        using var _ = db;
        var precise = new DateTimeOffset(2026, 11, 19, 7, 19, 11, TimeSpan.Zero).AddTicks(8_793_378);
        var row = new DatabaseInfo { Provider = "x", CreatedAt = precise };

        await using (var write = contexts.CreateDbContext())
        {
            write.DatabaseInfo.Add(row);
            await write.SaveChangesAsync(Ct);
        }
        Assert.Equal(precise.AddTicks(-8), row.CreatedAt);

        await using var read = contexts.CreateDbContext();
        var stored = await read.DatabaseInfo.SingleAsync(i => i.Id == row.Id, Ct);
        Assert.Equal(row.CreatedAt, stored.CreatedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Version_rises_on_save_and_stale_writes_fail(DatabaseKind kind)
    {
        var (db, contexts) = await MigratedAsync(kind, postgres);
        using var _ = db;
        var row = new DatabaseInfo { Provider = "x", CreatedAt = DateTimeOffset.UtcNow };
        await using (var create = contexts.CreateDbContext())
        {
            create.DatabaseInfo.Add(row);
            await create.SaveChangesAsync(Ct);
        }
        Assert.Equal(7, row.Id.Version);

        await using var a = contexts.CreateDbContext();
        await using var b = contexts.CreateDbContext();
        var fromA = await a.DatabaseInfo.SingleAsync(i => i.Id == row.Id, Ct);
        var fromB = await b.DatabaseInfo.SingleAsync(i => i.Id == row.Id, Ct);

        fromA.Provider = "a";
        await a.SaveChangesAsync(Ct);
        Assert.Equal(1, fromA.Version);

        fromB.Provider = "b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Guard_is_active_on_both_providers(DatabaseKind kind)
    {
        var (db, contexts) = await MigratedAsync(kind, postgres);
        using var _ = db;
        await using var context = contexts.CreateDbContext();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.DatabaseInfo.FromSqlRaw("SELECT * FROM \"DatabaseInfo\" WHERE \"Provider\" SIMILAR TO 'x'").ToListAsync(Ct));

        Assert.Contains("SIMILAR TO", error.Message, StringComparison.Ordinal);
    }
}
