using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>Migration <c>AddMediaRequests</c> (D146): existing non-guest accounts get <c>CanRequest</c>, guests and system users do not.</summary>
public sealed class MediaRequestMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_AddMediaRequests";

    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Existing_users_may_request_and_guests_may_not(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var (user, guest, system) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
            Assert.EndsWith("_ArrRequestTargets", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);

            // The User table of the old schema lacks the new columns, so the rows go in as SQL.
            foreach (var (id, name, isGuest, isSystem) in new[] { (user, "Anna", false, false), (guest, "Gast", true, false), (system, "sys", false, true) })
            {
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "User" ("Id", "Name", "NameKey", "PasswordHash", "Role", "Locale", "IsGuest", "UnratedPolicy",
                        "ThemeMusicMuted", "CanCreateChannels", "IsSystem", "Disabled", "TokenGeneration", "CreatedAt", "Version")
                    VALUES ({0}, {1}, {2}, '', 'User', 'en', {3}, 'Hide', {4}, {4}, {5}, {4}, 0, {6}, 0)
                    """,
                    [id, name, name.ToUpperInvariant(), isGuest, false, isSystem, T0], Ct);
            }

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        var rights = await check.Users.AsNoTracking().Where(u => u.Id == user || u.Id == guest || u.Id == system)
            .ToDictionaryAsync(u => u.Id, u => (u.CanRequest, u.CanRequest4K, u.CanRequestAdvanced, u.AutoApprove, u.AutoApprove4K), Ct);
        Assert.Equal((true, false, false, false, false), rights[user]);
        Assert.Equal((false, false, false, false, false), rights[guest]);
        Assert.Equal((false, false, false, false, false), rights[system]);
        Assert.False((await check.Users.AsNoTracking().SingleAsync(u => u.Id == SystemUsers.DeletedId, Ct)).CanRequest);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_user_keeps_false_rights_on_insert(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var guest = new User { Name = "Gast", NameKey = "GAST", Role = UserRole.User, IsGuest = true, CreatedAt = T0 };
        var member = new User { Name = "Ben", NameKey = "BEN", Role = UserRole.User, CanRequest = true, CreatedAt = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.AddRange(guest, member);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.False((await check.Users.AsNoTracking().SingleAsync(u => u.Id == guest.Id, Ct)).CanRequest);
        Assert.True((await check.Users.AsNoTracking().SingleAsync(u => u.Id == member.Id, Ct)).CanRequest);
    }
}
