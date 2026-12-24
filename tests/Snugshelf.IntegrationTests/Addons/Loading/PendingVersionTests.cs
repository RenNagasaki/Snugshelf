using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Loading;
using static Snugshelf.IntegrationTests.Addons.Loading.LoadingHost;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>
/// Pending versions and the rollback (work package scope item 10, ADDONS.md 7.3 (5)): Full 1.2.0 is installed, 1.3.0
/// pending. The early-ending start is simulated by the loader seam answering that the host never started. Both providers.
/// </summary>
public sealed class PendingVersionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Action<JsonObject> NewStoreSchema = m => m["storeSchemaVersion"] = 2;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_that_completes_the_start_is_promoted(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var digest = await InstallWithPendingAsync(db);

        var first = await StartAsync(db);
        var firstVersion = LoadedVersion(first);
        var promoted = await AddonFixtures.StateAsync(db, Id);
        await first.StopAsync();
        await using var host = await StartAsync(db);

        Assert.Equal((Pending, Pending), (firstVersion, LoadedVersion(host)));
        Assert.Equal((Pending, (string?)null, 0, digest, true, AddonStatus.Loaded),
            (promoted.InstalledVersion, promoted.PendingVersion, promoted.PendingAttempts, promoted.ContentDigest, promoted.UnsignedConfirmed, promoted.Status));
        Assert.Empty(await host.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_failing_its_load_check_rolls_back_in_the_same_start(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db, m => m["contract"] = ">=2.0 <3");

        var first = await StartAsync(db);
        var state = await AddonFixtures.StateAsync(db, Id);
        var notice = Assert.Single(await first.NoticesAsync(AddonErrors.UpdateFailed));
        var firstVersion = LoadedVersion(first);
        await first.StopAsync();
        await using var second = await StartAsync(db);

        Assert.Equal(Installed, firstVersion);
        Assert.Equal((Installed, (string?)null, 0, AddonStatus.Loaded), (state.InstalledVersion, state.PendingVersion, state.PendingAttempts, state.Status));
        Assert.Equal(Id, notice.Scope);
        Assert.Contains("The addon needs contract >=2.0 <3", notice.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(VersionFolder(db, Pending)));
        Assert.Empty(await second.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_start_ending_before_the_host_started_rolls_back_at_the_next_start(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db);

        var first = await StartAsync(db, new TestLoaderSeam { Started = false });
        var firstVersion = LoadedVersion(first);
        var afterFirst = await AddonFixtures.StateAsync(db, Id);
        await first.StopAsync();
        await using var host = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((Pending, Installed), (firstVersion, LoadedVersion(host)));
        Assert.Equal((Installed, Pending, 1), (afterFirst.InstalledVersion, afterFirst.PendingVersion, afterFirst.PendingAttempts));
        Assert.Equal((Installed, (string?)null, 0, AddonStatus.Loaded), (state.InstalledVersion, state.PendingVersion, state.PendingAttempts, state.Status));
        Assert.Contains(AddonLoader.DidNotCompleteStart, Assert.Single(await host.NoticesAsync(AddonErrors.UpdateFailed)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_whose_store_upgrade_committed_is_promoted_at_the_next_start(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db, NewStoreSchema);

        var first = await StartAsync(db, new TestLoaderSeam { Started = false });
        var afterFirst = await AddonFixtures.StateAsync(db, Id);
        await first.StopAsync();
        await using var host = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((Installed, 1, 2), (afterFirst.InstalledVersion, afterFirst.PendingAttempts, afterFirst.StoreSchemaVersion));
        Assert.Equal(Pending, LoadedVersion(host));
        Assert.Equal((Pending, (string?)null, 0, AddonStatus.Loaded), (state.InstalledVersion, state.PendingVersion, state.PendingAttempts, state.Status));
        Assert.Empty(await host.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_without_store_change_ending_two_starts_is_not_loaded_a_second_time(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db);

        var first = await StartAsync(db, new TestLoaderSeam { Started = false });
        var firstVersion = LoadedVersion(first);
        await first.StopAsync();
        var second = await StartAsync(db, new TestLoaderSeam { Started = false });
        var secondVersion = LoadedVersion(second);
        await second.StopAsync();
        await using var third = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((Pending, Installed, Installed), (firstVersion, secondVersion, LoadedVersion(third)));
        Assert.Equal((Installed, (string?)null, 0), (state.InstalledVersion, state.PendingVersion, state.PendingAttempts));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unconfirmed_pending_version_is_skipped_and_its_notice_names_it(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db, confirmed: false);

        await using var host = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal(Installed, LoadedVersion(host));
        Assert.Equal((Installed, Pending, 0), (state.InstalledVersion, state.PendingVersion, state.PendingAttempts));
        Assert.Contains(Pending, Assert.Single(await host.NoticesAsync(AddonErrors.AwaitingConfirmation)).Message, StringComparison.Ordinal);
        Assert.True(Directory.Exists(VersionFolder(db, Pending)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_of_a_disabled_addon_stays_pending(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db, enabled: false);

        await using var host = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Null(LoadedVersion(host));
        Assert.Equal((AddonStatus.Disabled, Installed, Pending, 0), (state.Status, state.InstalledVersion, state.PendingVersion, state.PendingAttempts));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_without_its_folder_is_discarded(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallWithPendingAsync(db, copyPending: false);

        await using var host = await StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal(Installed, LoadedVersion(host));
        Assert.Equal((Installed, (string?)null, (string?)null, AddonStatus.Loaded), (state.InstalledVersion, state.PendingVersion, state.PendingContentDigest, state.Status));
        Assert.Contains($"The folder of the new version {Pending} is missing.", Assert.Single(await host.NoticesAsync(AddonErrors.UpdateFailed)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failure_after_the_store_upgrade_keeps_the_new_version_installed_as_failed(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var digest = await InstallWithPendingAsync(db, NewStoreSchema);

        await using var host = await StartAsync(db, new TestLoaderSeam { FailAfterUpgrade = Id });

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Null(LoadedVersion(host));
        Assert.Equal((AddonStatus.Failed, Pending, (string?)null, 0, 2, digest),
            (state.Status, state.InstalledVersion, state.PendingVersion, state.PendingAttempts, state.StoreSchemaVersion, state.ContentDigest));
        Assert.Contains(TestLoaderSeam.FailureMessage, state.Reason, StringComparison.Ordinal);
        Assert.Equal(Id, Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Scope);
        Assert.Empty(await host.NoticesAsync(AddonErrors.UpdateFailed));
    }
}
