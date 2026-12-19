using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Restore follow-up steps of an addon (criterion "Registries", ADDONS.md 6.2): a processed restore marker runs the
/// step of a loaded addon in start step 9 exactly once; a disabled addon gets <c>RestorePending</c> and its step runs at
/// the first start after it is enabled again, once, and clears the flag. Both providers.
/// </summary>
public sealed class RegistryRestoreTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_processed_restore_marker_runs_the_step_of_a_loaded_addon_once_in_step_9(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await (await AddonFixtures.StartAsync(db)).StopAsync();
        await RestoreOkAsync(db, await BackupAsync(db));

        var first = await RestoreRunsAsync(db);
        var second = await RestoreRunsAsync(db);

        await using var check = db.CreateContexts().CreateDbContext();
        var audit = await check.SecurityAudits.AsNoTracking().SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct);
        Assert.Equal((1, 1), (first, second));
        Assert.Equal(1, (int)JsonNode.Parse(audit.Detail)!["steps"]![Full + ":after-restore"]!);
        Assert.False((await AddonFixtures.StateAsync(db, Full)).RestorePending);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_addon_runs_its_pending_step_at_the_first_start_after_it_is_enabled(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, enabled: false);
        await (await AddonFixtures.StartAsync(db)).StopAsync();
        await RestoreOkAsync(db, await BackupAsync(db));
        await (await AddonFixtures.StartAsync(db)).StopAsync();
        var whileDisabled = await AddonFixtures.StateAsync(db, Full);
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var state = await context.AddonStates.SingleAsync(a => a.AddonId == Full, Ct);
            state.Enabled = true;
            await context.SaveChangesAsync(Ct);
        }

        var first = await RestoreRunsAsync(db);
        var afterLoad = await AddonFixtures.StateAsync(db, Full);
        var second = await RestoreRunsAsync(db);

        Assert.True(whileDisabled.RestorePending);
        Assert.False(afterLoad.RestorePending);
        Assert.Equal((1, 1), (first, second));
    }

    /// <summary>Starts a host on <paramref name="db"/>, reads the restore step's run counter and stops it again.</summary>
    private static async Task<int> RestoreRunsAsync(TestDatabase db)
    {
        var host = await AddonFixtures.StartAsync(db);
        try
        {
            return (await host.CountersAsync()).GetValueOrDefault("restore");
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
