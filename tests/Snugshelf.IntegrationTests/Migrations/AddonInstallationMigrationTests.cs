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
/// Migration <c>AddonInstallation</c> (plan <c>m8-addon-install</c>, WP 4) on both providers: an existing row counts as
/// a confirmed unsigned install while a new row keeps <c>false</c> (no model default, EF bool sentinel), the new statuses
/// fit the widened column, the repository URL and the key fingerprint are unique, and deleting a repository nulls
/// <c>UpdateRepositoryId</c>.
/// </summary>
public sealed class AddonInstallationMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_AddonInstallation";

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AddonState State(string addonId, AddonStatus status = AddonStatus.Loaded) => new()
    {
        AddonId = addonId,
        InstalledVersion = "1.0.0",
        Enabled = true,
        Status = status,
        CreatedAt = T0,
        UpdatedAt = T0,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_confirms_existing_rows_and_new_rows_keep_their_values(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var existing = State("org.example.old");
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            var before = NeutralCoreTablesHarness.MigrationBefore(db, Migration);
            Assert.EndsWith("_FeedFollowSourceNoAction", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            await OldSchemaRows.InsertAsync(db, kind, [existing], Ct);
        }

        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonStates.AddRange(
                State("org.example.unsigned", AddonStatus.AwaitingConfirmation),
                State("org.example.fresh", AddonStatus.Installed));
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var rows = await check.AddonStates.AsNoTracking().OrderBy(a => a.AddonId)
            .Select(a => new { a.AddonId, a.Status, a.UnsignedConfirmed, a.PendingUnsignedConfirmed, a.PendingAttempts, a.RemovePending, a.ContentDigest, a.Contributes })
            .ToListAsync(Ct);
        Assert.Equal(
        [
            ("org.example.fresh", AddonStatus.Installed, false),
            ("org.example.old", AddonStatus.Loaded, true),
            ("org.example.unsigned", AddonStatus.AwaitingConfirmation, false),
        ], rows.Select(r => (r.AddonId, r.Status, r.UnsignedConfirmed)));
        Assert.All(rows, r => Assert.Equal((false, 0, false, (string?)null, (string?)null), (r.PendingUnsignedConfirmed, r.PendingAttempts, r.RemovePending, r.ContentDigest, r.Contributes)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Status_names_round_trip_and_the_new_values_are_stored_as_spec_text(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonStates.AddRange(State("org.example.a", AddonStatus.Installed), State("org.example.b", AddonStatus.AwaitingConfirmation));
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var stored = await check.Database.SqlQueryRaw<string>("""SELECT "Status" AS "Value" FROM "AddonState" ORDER BY "AddonId" """).ToListAsync(Ct);
        Assert.Equal(["installed", "awaiting-confirmation"], stored);
        Assert.Equal([AddonStatus.Installed, AddonStatus.AwaitingConfirmation],
            await check.AddonStates.AsNoTracking().OrderBy(a => a.AddonId).Select(a => a.Status).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Repository_url_and_key_fingerprint_are_unique(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var fingerprint = new string('a', 64);
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonRepositories.AddRange(
                new AddonRepository { Url = "https://example.org/index.json", Name = "Example", CreatedAt = T0 },
                new AddonRepository { Url = "https://example.org/other.json", Name = "Example", CreatedAt = T0 });
            db.AddonPublisherKeys.AddRange(
                new AddonPublisherKey { Fingerprint = fingerprint, PublicKey = "MCowBQYDK2VwAyEAa", TrustedAt = T0 },
                new AddonPublisherKey { Fingerprint = new string('b', 64), PublicKey = "MCowBQYDK2VwAyEAa", TrustedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            db.AddonRepositories.Add(new AddonRepository { Url = "https://example.org/index.json", Name = "Again", CreatedAt = T0 });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonPublisherKeys.Add(new AddonPublisherKey { Fingerprint = fingerprint, PublicKey = "MCowBQYDK2VwAyEAb", TrustedAt = T0 });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal(["Example", "Example"], await check.AddonRepositories.Select(r => r.Name).ToListAsync(Ct));
        Assert.Equal([fingerprint, new string('b', 64)], await check.AddonPublisherKeys.OrderBy(k => k.Fingerprint).Select(k => k.Fingerprint).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_repository_clears_the_update_columns_pointing_to_it(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var repository = new AddonRepository { Url = "https://example.org/index.json", Name = "Example", CreatedAt = T0 };
        var other = new AddonRepository { Url = "https://example.org/other.json", Name = "Other", CreatedAt = T0 };
        var pointing = State("org.example.a");
        pointing.UpdateRepositoryId = repository.Id;
        pointing.UpdateVersion = "1.1.0";
        var elsewhere = State("org.example.b");
        elsewhere.UpdateRepositoryId = other.Id;
        await using (var db = contexts.CreateDbContext())
        {
            db.AddRange(repository, other, pointing, elsewhere);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
            Assert.Equal(1, await db.AddonRepositories.Where(r => r.Id == repository.Id).ExecuteDeleteAsync(Ct));

        await using var check = contexts.CreateDbContext();
        var rows = await check.AddonStates.AsNoTracking().OrderBy(a => a.AddonId).Select(a => new { a.AddonId, a.UpdateRepositoryId }).ToListAsync(Ct);
        Assert.Equal([("org.example.a", (Guid?)null), ("org.example.b", (Guid?)other.Id)], rows.Select(r => (r.AddonId, r.UpdateRepositoryId)));
    }
}
