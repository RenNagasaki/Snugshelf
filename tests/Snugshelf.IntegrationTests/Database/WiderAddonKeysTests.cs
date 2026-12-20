using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Migration <c>WiderAddonKeys</c> (D168 (10)) on both providers: a notification kind <c>&lt;addonId&gt;:&lt;name&gt;</c> with a
/// 100-character addon id and a 64-character name, a sidebar key of 172 characters and prefs with twenty such kinds are
/// stored and read back; <c>Down</c> refuses before any change while a value exceeds the old limits.
/// </summary>
public sealed class WiderAddonKeysTests(PostgresFixture postgres)
{
    private const string Migration = "_WiderAddonKeys";

    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string AddonId(int number) => "org.example." + number.ToString("D2", null) + new string('a', 100 - "org.example.".Length - 2);

    private static string Kind(int number) => AddonId(number) + ":" + new string('n', 64);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Long_addon_keys_are_stored_and_read_back(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var kinds = Enumerable.Range(0, 20).Select(Kind).ToList();
        var sidebarKey = "addon:" + AddonId(0) + ":" + new string('k', 65);
        Assert.Equal((165, 172), (kinds[0].Length, sidebarKey.Length));

        await using (var db = await host.ContextAsync())
        {
            db.UserNotifications.Add(new UserNotification { UserId = user, Kind = kinds[0], DedupeKey = "long", CreatedAt = T0 });
            var row = await db.Users.SingleAsync(u => u.Id == user, Ct);
            row.NotificationPrefs = NotificationPrefsJson.Serialize(kinds);
            await db.SaveChangesAsync(Ct);
        }
        var order = await host.ReadAsync<SidebarOrderView>(
            await host.SendAsync(HttpMethod.Put, "/users/me/sidebar-order", new { order = new[] { "home", sidebarKey } }, user));

        await using var check = await host.ContextAsync();
        Assert.Equal(kinds[0], (await check.UserNotifications.AsNoTracking().SingleAsync(n => n.UserId == user, Ct)).Kind);
        var stored = await check.Users.AsNoTracking().Where(u => u.Id == user).Select(u => new { u.NotificationPrefs, u.SidebarOrder }).SingleAsync(Ct);
        Assert.Equal(kinds, NotificationPrefsJson.Stored(stored.NotificationPrefs));
        Assert.Equal(NotificationPrefsJson.Serialize(kinds), stored.NotificationPrefs);
        Assert.InRange(stored.NotificationPrefs!.Length, 2001, int.MaxValue);
        Assert.Equal(["home", sidebarKey], order.Order);
        Assert.Equal(["home", sidebarKey], (await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user))).SidebarOrder);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_refuses_a_long_kind_or_long_prefs_and_runs_once_they_fit(DatabaseKind kind)
    {
        // Empty: the test migrates down across WiderAddonKeys.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Users.Add(user);
            db.UserNotifications.Add(new UserNotification { UserId = user.Id, Kind = Kind(1), DedupeKey = "long", CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
            await RefusedAsync(kind, db);
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Equal(LastMigrationOf(db), (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
            Assert.Equal(Kind(1), (await db.UserNotifications.AsNoTracking().SingleAsync(Ct)).Kind);
            await db.UserNotifications.ExecuteDeleteAsync(Ct);
            await db.Users.Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.NotificationPrefs, NotificationPrefsJson.Serialize(Enumerable.Range(0, 20).Select(Kind))), Ct);
        }

        await using (var db = contexts.CreateDbContext())
            await RefusedAsync(kind, db);
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Equal(LastMigrationOf(db), (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
            await db.Users.Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.NotificationPrefs, NotificationPrefsJson.Serialize([NotificationKinds.EpisodeAired])), Ct);
            db.UserNotifications.Add(new UserNotification { UserId = user.Id, Kind = NotificationKinds.RequestAvailable, DedupeKey = "short", CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            var previous = PreviousMigration(db);
            await db.GetService<IMigrator>().MigrateAsync(previous, cancellationToken: Ct);
            Assert.Equal(previous, (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
        }
        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        await using var check = contexts.CreateDbContext();
        Assert.Equal(NotificationKinds.RequestAvailable, (await check.UserNotifications.AsNoTracking().SingleAsync(Ct)).Kind);
        Assert.Equal([NotificationKinds.EpisodeAired],
            NotificationPrefsJson.Stored(await check.Users.AsNoTracking().Where(u => u.Id == user.Id).Select(u => u.NotificationPrefs).SingleAsync(Ct)));
    }

    private static string PreviousMigration(SnugshelfDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        Assert.EndsWith("_NeutralCoreTables", before, StringComparison.Ordinal);
        return before;
    }

    private static async Task RefusedAsync(DatabaseKind kind, SnugshelfDbContext db)
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => db.GetService<IMigrator>().MigrateAsync(PreviousMigration(db), cancellationToken: Ct));
        Assert.Contains(kind == DatabaseKind.Sqlite ? "CHECK constraint failed" : "WiderAddonKeys cannot be reverted", refused.ToString(), StringComparison.Ordinal);
    }

    private static string LastMigrationOf(SnugshelfDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));
}
