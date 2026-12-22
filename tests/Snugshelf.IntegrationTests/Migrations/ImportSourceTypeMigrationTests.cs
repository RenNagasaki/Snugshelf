using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>WidenImportSourceType</c> (decision 4 of contract 1.6.0) on both providers: <c>Up</c> keeps every row and a
/// type of 200 characters stores; <c>Down</c> refuses, before any change, a type longer than 32 characters and succeeds
/// without one.
/// </summary>
public sealed class ImportSourceTypeMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_WidenImportSourceType";

    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ThisMigration(SnugshelfDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));

    private static ImportSource NewSource(string type, string instance) => new()
    {
        Type = type, Name = $"Source {instance}", SourceInstanceKey = instance, CreatedAt = T0,
    };

    private static async Task<List<(Guid Id, string Type)>> TypesAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var rows = await db.ImportSources.AsNoTracking().OrderBy(s => s.SourceInstanceKey).Select(s => new { s.Id, s.Type }).ToListAsync(Ct);
        return rows.Select(r => (r.Id, r.Type)).ToList();
    }

    private static async Task<string> LastAppliedAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        return (await db.Database.GetAppliedMigrationsAsync(Ct)).Last();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_keeps_the_rows_and_a_type_of_200_characters_stores(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var plex = NewSource("plex", "a");
        var test = NewSource("test", "b");
        var wide = NewSource("org.example." + new string('x', ImportSource.MaxTypeLength - 12), "c");

        await using (var db = contexts.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, Migration), cancellationToken: Ct);
            db.ImportSources.AddRange(plex, test);
            await db.SaveChangesAsync(Ct);
            await db.GetService<IMigrator>().MigrateAsync(ThisMigration(db), cancellationToken: Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            db.ImportSources.Add(wide);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(200, wide.Type.Length);
        Assert.Equal([(plex.Id, "plex"), (test.Id, "test"), (wide.Id, wide.Type)], await TypesAsync(contexts));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_refuses_a_type_longer_than_32_characters_and_changes_nothing(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var plex = NewSource("plex", "a");
        var longer = NewSource(new string('t', 33), "b");
        await using (var db = contexts.CreateDbContext())
        {
            db.ImportSources.AddRange(plex, longer);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            var error = await Assert.ThrowsAnyAsync<DbException>(async () =>
                await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, Migration), cancellationToken: Ct));
            Assert.Contains(kind == DatabaseKind.Sqlite ? "WidenImportSourceTypeDownGuard" : "WidenImportSourceType cannot be reverted", error.Message,
                StringComparison.Ordinal);
        }

        Assert.EndsWith(Migration, await LastAppliedAsync(contexts), StringComparison.Ordinal);
        Assert.Equal([(plex.Id, "plex"), (longer.Id, longer.Type)], await TypesAsync(contexts));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_succeeds_with_types_of_at_most_32_characters(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var plex = NewSource("plex", "a");
        var limit = NewSource(new string('t', 32), "b");
        await using (var db = contexts.CreateDbContext())
        {
            db.ImportSources.AddRange(plex, limit);
            await db.SaveChangesAsync(Ct);
        }

        string before;
        await using (var db = contexts.CreateDbContext())
        {
            before = NeutralCoreTablesHarness.MigrationBefore(db, Migration);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        }

        Assert.Equal(before, await LastAppliedAsync(contexts));
        Assert.Equal([(plex.Id, "plex"), (limit.Id, limit.Type)], await TypesAsync(contexts));
    }
}
