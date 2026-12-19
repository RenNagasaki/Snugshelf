using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Sqlite;
using Snugshelf.Data.Users;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// Löschtabelle (ARCHITECTURE §7, D37): Jede Tabelle mit Bezug auf einen User braucht einen
/// <see cref="IUserDeletionStep"/>, damit spätere Tabellen nicht durchrutschen. Bezug heißt: ein FK auf <c>User</c>,
/// ein FK auf eine solche Tabelle (z. B. <c>RefreshToken</c> über <c>Device</c>) oder eine User-ID ohne FK
/// (<c>UserId</c>, <c>ActorId</c>, <c>…By</c>, z. B. <c>AdminNotice.AcknowledgedBy</c>).
/// </summary>
public sealed class UserDeletionTableTests
{
    private static IModel Model()
    {
        var contexts = new SnugshelfDbContextFactory(new SqliteProvider(Path.Combine(Path.GetTempPath(), "snugshelf-model.db")));
        using var db = contexts.CreateDbContext();
        return db.Model;
    }

    /// <summary>Die Schritte, wie der Host sie registriert.</summary>
    private static IReadOnlyList<IUserDeletionStep> Steps()
    {
        using var services = new ServiceCollection().AddSnugshelfAuth().BuildServiceProvider();
        return [.. services.GetServices<IUserDeletionStep>()];
    }

    internal static IReadOnlySet<string> UserTables(IModel model)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var principals = new HashSet<IEntityType> { model.FindEntityType(typeof(User))! };
        bool added;
        do
        {
            added = false;
            foreach (var entity in model.GetEntityTypes().Where(e => e.ClrType != typeof(User)))
            {
                if (!principals.Contains(entity) && entity.GetForeignKeys().Any(fk => principals.Contains(fk.PrincipalEntityType)))
                {
                    principals.Add(entity);
                    tables.Add(entity.GetTableName()!);
                    added = true;
                }
            }
        }
        while (added);

        foreach (var entity in model.GetEntityTypes().Where(e => e.ClrType != typeof(User)))
        {
            if (entity.GetProperties().Any(p => (p.ClrType == typeof(Guid) || p.ClrType == typeof(Guid?))
                && (p.Name is "UserId" or "ActorId" || p.Name.EndsWith("By", StringComparison.Ordinal))))
                tables.Add(entity.GetTableName()!);
        }
        return tables;
    }

    [Fact]
    public void Every_user_table_has_a_deletion_rule()
    {
        var model = Model();
        var covered = Steps().SelectMany(s => s.Tables).ToHashSet(StringComparer.Ordinal);

        var missing = UserTables(model).Where(t => !covered.Contains(t)).Order(StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, "Tables without a deletion rule (ARCHITECTURE §7): " + string.Join(", ", missing));
    }

    [Fact]
    public void Deletion_rules_name_only_existing_tables()
    {
        var tables = Model().GetEntityTypes().Select(e => e.GetTableName()).ToHashSet(StringComparer.Ordinal);

        var stale = Steps().SelectMany(s => s.Tables).Where(t => !tables.Contains(t)).ToList();

        Assert.Empty(stale);
    }

    [Fact]
    public void Detection_finds_foreign_keys_chains_and_ids_without_foreign_key()
    {
        var tables = UserTables(Model());

        Assert.Contains("Device", tables);
        Assert.Contains("RefreshToken", tables);
        Assert.Contains("AdminNotice", tables);
        Assert.Contains("SecurityAudit", tables);
        Assert.DoesNotContain("User", tables);
        Assert.DoesNotContain("DatabaseInfo", tables);
    }

    [Fact]
    public void Api_keys_go_with_the_devices_and_device_codes_lose_their_approver()
    {
        var steps = Steps();

        var keys = Assert.Single(steps, s => s.Tables.Contains("ApiKey"));
        var codes = Assert.Single(steps, s => s.Tables.Contains("DeviceCode"));

        Assert.Equal(["ApiKey", "Device", "RefreshToken"], keys.Tables);
        Assert.Equal((20, 40), (keys.Order, codes.Order));
        Assert.Contains("ApiKey", UserTables(Model()));
        Assert.Contains("DeviceCode", UserTables(Model()));
    }
}
