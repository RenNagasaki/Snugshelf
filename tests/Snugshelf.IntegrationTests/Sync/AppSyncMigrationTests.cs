using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>
/// Migration <c>AddAppSyncTimestamps</c> (D157, work package criterion "Migration") on both providers: <c>UserItemState.UpdatedAt</c>
/// = the greatest of its four timestamps or the migration time, <c>User.AccessChangedAt</c> = the migration time, the seeded
/// system user its seed time; values read back through EF (SQLite stores UTC ticks).
/// </summary>
public sealed class AppSyncMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_AddAppSyncTimestamps";

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backfill_takes_the_newest_timestamp_or_the_migration_time(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back and applies it again on its own rows.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var items = Enumerable.Range(0, 4).Select(n => new Item
        {
            LibraryId = library.Id, Kind = VideoKinds.Movie, Title = $"M{n}", SortTitle = $"M{n}", AddedAt = T0, CreatedAt = T0,
        }).ToList();
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Users.Add(user);
            db.Libraries.Add(library);
            db.Items.AddRange(items);
            db.UserItemStates.AddRange(
                new UserItemState { UserId = user.Id, ItemId = items[0].Id, WatchedChangedAt = T0.AddHours(3) },
                new UserItemState { UserId = user.Id, ItemId = items[1].Id },
                new UserItemState
                {
                    UserId = user.Id, ItemId = items[2].Id, LastPlayedAt = T0.AddHours(1), WatchedChangedAt = T0.AddHours(2),
                    WatchlistAddedAt = T0.AddHours(5), LastResumedAt = T0.AddHours(4),
                },
                new UserItemState { UserId = user.Id, ItemId = items[3].Id, LastResumedAt = T0.AddHours(6), LastPlayedAt = T0.AddHours(2) });
            await db.SaveChangesAsync(Ct);

            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
            Assert.EndsWith("_AddFeedbackI", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        }
        var start = DateTimeOffset.UtcNow;
        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var end = DateTimeOffset.UtcNow;

        await using var check = contexts.CreateDbContext();
        var stamps = await check.UserItemStates.AsNoTracking().Where(s => s.UserId == user.Id).ToDictionaryAsync(s => s.ItemId, s => s.UpdatedAt, Ct);
        Assert.Equal(T0.AddHours(3), stamps[items[0].Id]);
        Assert.Equal(T0.AddHours(5), stamps[items[2].Id]);
        Assert.Equal(T0.AddHours(6), stamps[items[3].Id]);
        var migrated = stamps[items[1].Id];
        var accessChanged = (await check.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id, Ct)).AccessChangedAt;
        // The migration time comes from the database clock, which may run a little apart from this machine's.
        foreach (var value in new[] { migrated, accessChanged })
        {
            Assert.InRange(value, start - TimeSpan.FromMinutes(5), end + TimeSpan.FromMinutes(5));
            Assert.Equal(TimeSpan.Zero, value.Offset);
            Assert.Equal(0, value.Ticks % TimeSpan.TicksPerMicrosecond);
        }
        Assert.Equal(SystemUsers.SeededAt, (await check.Users.AsNoTracking().SingleAsync(u => u.Id == SystemUsers.DeletedId, Ct)).AccessChangedAt);
    }
}
