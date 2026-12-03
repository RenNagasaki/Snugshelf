using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>
/// Schema of <c>ApiKey</c> and <c>DeviceCode</c> (D138, migration <c>AddApiKeysAndDeviceCodes</c>): FK behaviors, unique
/// indexes, the version column, the platform fix for existing devices and the way back. Both providers.
/// </summary>
public sealed class DeviceSchemaTests(PostgresFixture postgres)
{
    private const string Migration = "_AddApiKeysAndDeviceCodes";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(TestDatabase Db, SnugshelfDbContextFactory Contexts)> MigratedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        return (db, db.CreateContexts());
    }

    private static User NewUser(string name) => new() { Name = name, NameKey = name.ToUpperInvariant(), CreatedAt = T0 };

    private static Device NewDevice(Guid userId, string platform = "android-tv") =>
        new() { UserId = userId, Name = "TV", Platform = platform, CreatedAt = T0, LastSeenAt = T0 };

    private static ApiKey NewKey(Guid userId, Guid deviceId, string hash) =>
        new() { UserId = userId, DeviceId = deviceId, Name = "IPTV", Hash = hash, CreatedAt = T0 };

    private static DeviceCode NewCode(string deviceCodeHash, Guid? approvedBy = null, Guid? deviceId = null) => new()
    {
        DeviceCodeHash = deviceCodeHash,
        UserCodeHash = new string('u', 64),
        DeviceName = "Living room",
        Platform = "android-tv",
        RequestIp = "198.51.100.7",
        RequestPartition = "198.51.100.7",
        CreatedAt = T0,
        ExpiresAt = T0.AddMinutes(10),
        ApprovedBy = approvedBy,
        DeviceId = deviceId,
    };

    private static string Hash(char c) => new(c, 64);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_device_or_a_user_deletes_its_keys(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var anna = NewUser("anna");
        var bert = NewUser("bert");
        var annaDevice = NewDevice(anna.Id, "api-key");
        var bertDevice = NewDevice(bert.Id, "api-key");
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.AddRange(anna, bert);
            db.Devices.AddRange(annaDevice, bertDevice);
            db.ApiKeys.AddRange(NewKey(anna.Id, annaDevice.Id, Hash('a')), NewKey(bert.Id, bertDevice.Id, Hash('b')));
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            await db.Devices.Where(d => d.Id == annaDevice.Id).ExecuteDeleteAsync(Ct);
            await db.Users.Where(u => u.Id == bert.Id).ExecuteDeleteAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.ApiKeys.CountAsync(Ct));
        Assert.Equal(0, await check.Devices.CountAsync(d => d.Id == bertDevice.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_the_device_or_the_approver_keeps_the_device_code_with_null_references(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var approver = NewUser("anna");
        var device = NewDevice(approver.Id);
        var code = NewCode(Hash('c'), approver.Id, device.Id);
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.Add(approver);
            db.Devices.Add(device);
            db.DeviceCodes.Add(code);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
            await db.Devices.Where(d => d.Id == device.Id).ExecuteDeleteAsync(Ct);
        await using (var db = contexts.CreateDbContext())
        {
            var stored = await db.DeviceCodes.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((approver.Id, (Guid?)null), (stored.ApprovedBy, stored.DeviceId));
            await db.Users.Where(u => u.Id == approver.Id).ExecuteDeleteAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var after = await check.DeviceCodes.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((code.Id, (Guid?)null, (Guid?)null), (after.Id, after.ApprovedBy, after.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Key_hash_key_device_and_device_code_hash_are_unique(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var anna = NewUser("anna");
        var first = NewDevice(anna.Id, "api-key");
        var second = NewDevice(anna.Id, "api-key");
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.Add(anna);
            db.Devices.AddRange(first, second);
            db.ApiKeys.Add(NewKey(anna.Id, first.Id, Hash('a')));
            db.DeviceCodes.Add(NewCode(Hash('c')));
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            db.ApiKeys.Add(NewKey(anna.Id, second.Id, Hash('a')));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = contexts.CreateDbContext())
        {
            db.ApiKeys.Add(NewKey(anna.Id, first.Id, Hash('b')));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = contexts.CreateDbContext())
        {
            db.DeviceCodes.Add(NewCode(Hash('c')));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = contexts.CreateDbContext())
        {
            // The user code hash is unique only among open codes, so the index allows duplicates.
            var duplicate = NewCode(Hash('d'));
            db.DeviceCodes.Add(duplicate);
            db.ApiKeys.Add(NewKey(anna.Id, second.Id, Hash('b')));
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal(2, await check.ApiKeys.CountAsync(Ct));
        Assert.Equal(2, await check.DeviceCodes.CountAsync(c => c.UserCodeHash == Hash('u'), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Device_code_version_rises_on_save(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var code = NewCode(Hash('c'));
        await using (var db = contexts.CreateDbContext())
        {
            db.DeviceCodes.Add(code);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            var stored = await db.DeviceCodes.SingleAsync(Ct);
            stored.LastPolledAt = T0.AddSeconds(5);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var after = await check.DeviceCodes.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((1L, (DateTimeOffset?)T0.AddSeconds(5)), (after.Version, after.LastPolledAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_device_with_platform_api_key_from_before_the_migration_reads_unknown(DatabaseKind kind)
    {
        // Empty: migrates to the migration before AddApiKeysAndDeviceCodes first.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var faked = NewDevice(SystemUsers.DeletedId, "api-key");
        var other = NewDevice(SystemUsers.DeletedId, "ios");
        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            db.Devices.AddRange(faked, other);
            await db.SaveChangesAsync(Ct);

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal("unknown", (await check.Devices.AsNoTracking().SingleAsync(d => d.Id == faked.Id, Ct)).Platform);
        Assert.Equal("ios", (await check.Devices.AsNoTracking().SingleAsync(d => d.Id == other.Id, Ct)).Platform);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_returns_to_the_previous_migration_and_up_again(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        await using var db = contexts.CreateDbContext();
        var migrations = db.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal));
        var before = migrations[index - 1];
        db.DeviceCodes.Add(NewCode(Hash('c')));
        await db.SaveChangesAsync(Ct);

        await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        var down = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var up = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        Assert.Equal(before, down[^1]);
        Assert.Equal(migrations[^1], up[^1]);
        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.DeviceCodes.CountAsync(Ct));
    }
}
