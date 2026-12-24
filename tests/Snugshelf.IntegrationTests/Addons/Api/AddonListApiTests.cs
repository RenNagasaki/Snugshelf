using System.Net;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.Api.AddonApiHost;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// <c>GET /addons</c> with the fields of work package scope item 15 and <c>restartPending</c> after an install, an
/// update and a removal, against the Full fixture loaded at the start, and the combined volume test of the work package
/// (pre-load and loader together). Both providers.
/// </summary>
public sealed class AddonListApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Full = AddonFixture.Full.Id;

    private static (string? Status, bool RestartPending, string? PendingVersion, string? PendingTrust, bool RemovePending) Summary(JsonElement addon) =>
        (addon.GetProperty("status").GetString(), addon.GetProperty("restartPending").GetBoolean(), addon.GetProperty("pendingVersion").GetString(),
            addon.GetProperty("pendingTrust").GetString(), addon.GetProperty("removePending").GetBoolean());

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restart_pending_follows_an_update_a_removal_and_its_undo_of_a_loaded_addon(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await AddonFixtures.InstallAsync(h.Db, AddonFixture.Full);
        await h.Host.RestartAsync(Ct);

        var (loaded, pendingAtStart) = await h.ListedAsync(Full);
        Assert.Equal(("loaded", false, (string?)null, (string?)null, false), Summary(loaded));
        Assert.Equal(("unsigned", JsonValueKind.Null, JsonValueKind.Null, false),
            (loaded.GetProperty("trust").GetString(), loaded.GetProperty("keyFingerprint").ValueKind, loaded.GetProperty("update").ValueKind, pendingAtStart));

        var committed = await h.InstallAsync(Package(h.FullSource("1.3.0")));
        Assert.Equal("pending", committed.GetProperty("kind").GetString());
        var (updated, pendingAfterUpdate) = await h.ListedAsync(Full);
        Assert.Equal(("loaded", true, "1.3.0", "unsigned", false), Summary(updated));
        Assert.Equal("1.2.0", updated.GetProperty("version").GetString());
        Assert.True(pendingAfterUpdate);

        Assert.Equal(HttpStatusCode.OK, (await h.DeleteAsync($"/{Full}")).StatusCode);
        var (removed, pendingAfterRemoval) = await h.ListedAsync(Full);
        Assert.Equal(("loaded", true, (string?)null, (string?)null, true), Summary(removed));
        Assert.True(pendingAfterRemoval);

        Assert.Equal(HttpStatusCode.OK, (await h.DeleteAsync($"/{Full}/removal")).StatusCode);
        var (undone, pendingAfterUndo) = await h.ListedAsync(Full);
        Assert.Equal(("loaded", false, (string?)null, (string?)null, false), Summary(undone));
        Assert.False(pendingAfterUndo);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_confirmed_pending_version_of_a_disabled_addon_does_not_count_and_a_new_install_does(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await AddonFixtures.InstallAsync(h.Db, AddonFixture.Full, enabled: false);
        await h.Host.RestartAsync(Ct);

        await h.InstallAsync(Package(h.FullSource("1.3.0")));

        var (disabled, pending) = await h.ListedAsync(Full);
        Assert.Equal(("disabled", false, "1.3.0", "unsigned", false), Summary(disabled));
        Assert.False(pending);

        await h.InstallAsync(Package(h.Source()), "https://dl.example.org/new.snugaddon");

        var (installed, pendingAfterInstall) = await h.ListedAsync();
        Assert.Equal(("installed", true, (string?)null, (string?)null, false), Summary(installed));
        Assert.True(pendingAfterInstall);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_volume_package_waits_loads_after_confirm_and_restart_and_its_file_is_gone_then(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var packages = Path.Combine(h.AddonsRoot, "packages");
        Directory.CreateDirectory(packages);
        var file = Path.Combine(packages, "full.snugaddon");
        await File.WriteAllBytesAsync(file, Package(h.FullSource(AddonFixture.Full.Version)), Ct);

        await h.Host.RestartAsync(Ct);

        Assert.Null(h.LoadedVersion(Full));
        Assert.True(File.Exists(file));
        var (waiting, _) = await h.ListedAsync(Full);
        Assert.Equal(("awaitingConfirmation", false, (string?)null, (string?)null, false), Summary(waiting));

        using var confirmed = await h.PostAsync($"/{Full}/confirm", new { password = Password });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var (installed, _) = await h.ListedAsync(Full);
        Assert.Equal(("installed", true, (string?)null, (string?)null, false), Summary(installed));

        await h.Host.RestartAsync(Ct);

        Assert.Equal(AddonFixture.Full.Version, h.LoadedVersion(Full));
        Assert.False(File.Exists(file));
        var row = await h.StateAsync(Full);
        Assert.Equal((AddonStatus.Loaded, true, (Guid?)null), (row!.Status, row.UnsignedConfirmed, row.InstalledByUserId));
        var (loaded, restartPending) = await h.ListedAsync(Full);
        Assert.Equal(("loaded", false, (string?)null, (string?)null, false), Summary(loaded));
        Assert.False(restartPending);
    }

    private static bool AwaitingPending(JsonElement addon) => addon.GetProperty("pendingAwaitingConfirmation").GetBoolean();

    private static (string? Version, string? Trust, bool Awaiting) Pending(JsonElement addon) =>
        (addon.GetProperty("pendingVersion").GetString(), addon.GetProperty("pendingTrust").GetString(), AwaitingPending(addon));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_url_installed_unsigned_pending_version_does_not_wait_for_a_confirmation(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.InstallAsync(Package(h.Source("1.0.0")));
        Assert.False(AwaitingPending((await h.ListedAsync()).Addon));

        await h.InstallAsync(Package(h.Source("1.1.0")), "https://dl.example.org/next.snugaddon");

        Assert.Equal(("1.1.0", "unsigned", false), Pending((await h.ListedAsync()).Addon));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_pending_version_from_the_packages_folder_waits_for_a_confirmation(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.InstallAsync(Package(h.Source("1.0.0")));
        var packages = Path.Combine(h.AddonsRoot, "packages");
        Directory.CreateDirectory(packages);
        await File.WriteAllBytesAsync(Path.Combine(packages, "next.snugaddon"), Package(h.Source("1.1.0")), Ct);

        await h.Host.Service<IAddonPreLoad>().RunAsync(Ct);

        Assert.Equal(("1.1.0", "unsigned", true), Pending((await h.ListedAsync()).Addon));
        using var confirmed = await h.PostAsync($"/{AddonId}/confirm", new { password = Password });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal(("1.1.0", "unsigned", false), Pending((await h.ListedAsync()).Addon));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_signed_pending_version_waits_for_a_confirmation_once_its_key_is_no_longer_trusted(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var signer = TestPackages.Key(91);
        await h.TrustAsync(signer);
        await h.InstallAsync(Package(h.Source("1.0.0")));
        await h.InstallAsync(Package(h.Source("1.1.0"), new TestPackageOptions { SigningKey = signer }), "https://dl.example.org/signed.snugaddon");
        Assert.Equal(("1.1.0", "signed", false), Pending((await h.ListedAsync()).Addon));

        using var untrusted = await h.DeleteAsync($"/keys/{TestPackages.TrustedKey(signer).Fingerprint}");
        Assert.Equal(HttpStatusCode.NoContent, untrusted.StatusCode);

        Assert.Equal(("1.1.0", "signed", true), Pending((await h.ListedAsync()).Addon));
    }
}
