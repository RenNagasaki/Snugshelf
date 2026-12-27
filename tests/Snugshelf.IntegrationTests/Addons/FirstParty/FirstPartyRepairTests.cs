using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Loading;
using static Snugshelf.IntegrationTests.Addons.FirstParty.FirstPartyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>
/// The "Repair and key change" criterion (work package scope items 6, 9 and 11): a key change, changed and deleted
/// folders, rows the bundle no longer ships or ships only as an invalid file, and a restore without first-party
/// folders. Both providers.
/// </summary>
public sealed class FirstPartyRepairTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string KindOf(SecurityAudit audit) => (string)JsonNode.Parse(audit.Detail)!["kind"]!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_files_re_signed_with_a_second_bundle_key_load_at_the_next_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var source = h.Source();
        var first = Server.Tests.Addons.Packages.TestPackages.Build(source, new() { SigningKey = BundleKey });
        var resigned = Server.Tests.Addons.Packages.TestPackages.Build(source, new() { SigningKey = SecondKey });
        await h.StartOnceAsync(h.Bundle(first));

        await using var host = await h.StartAsync(h.Bundle(SecondKey, (FileName, resigned)));

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
        var row = await h.StateAsync();
        Assert.Equal((SecondFingerprint, await DigestAsync(first)), (row.TrustedPublisherKey, row.ContentDigest));
        Assert.Equal(await DigestAsync(first), await DigestAsync(resigned));
        Assert.Equal(["new", "repair"], (await h.AuditsAsync()).Select(KindOf));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_changed_file_in_the_version_folder_is_repaired_at_the_next_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var bundle = h.Bundle(h.Package(marker: "shipped"));
        await h.StartOnceAsync(bundle);
        File.WriteAllText(Path.Combine(h.VersionFolder("1.0.0"), "marker.txt"), "changed");

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
        Assert.Equal("shipped", File.ReadAllText(Path.Combine(h.VersionFolder("1.0.0"), "marker.txt")));
        Assert.Equal(["new", "repair"], (await h.AuditsAsync()).Select(KindOf));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_version_folder_is_repaired_at_the_next_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var bundle = h.Bundle(h.Package());
        await h.StartOnceAsync(bundle);
        Directory.Delete(h.VersionFolder("1.0.0"), recursive: true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
        Assert.True(File.Exists(Path.Combine(h.VersionFolder("1.0.0"), "addon.json")));
        Assert.Equal(["new", "repair"], (await h.AuditsAsync()).Select(KindOf));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_pending_folder_is_repaired_at_the_next_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await h.ChangeStateAsync(r => r.Enabled = false);
        var bundle = h.Bundle(h.Package("1.1.0"));
        await h.StartOnceAsync(bundle);
        Directory.Delete(h.VersionFolder("1.1.0"), recursive: true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal(new Listed("1.0.0", "disabled", "1.1.0", false, null), await ListedAsync(host));
        Assert.True(File.Exists(Path.Combine(h.VersionFolder("1.1.0"), "addon.json")));
        Assert.Equal(["new", "pending", "pending"], (await h.AuditsAsync()).Select(KindOf));
        Assert.Empty(await h.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_without_a_bundled_package_is_missing_with_its_folder_and_data_kept(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package()));
        await AddonFixtures.WriteGlobalAsync(h.Db, Id, "kept", "\"data\"");

        await using var host = await h.StartAsync(h.Bundle(BundleKey));

        Assert.Equal((new Listed("1.0.0", "missing", null, false, AddonLoader.NotShippedReason), (string?)null),
            (await ListedAsync(host), await PingAsync(host)));
        Assert.True(Directory.Exists(h.VersionFolder("1.0.0")));
        await using var context = await host.ContextAsync();
        Assert.Equal("\"data\"", Assert.Single(context.AddonData.Where(d => d.AddonId == Id)).Value);
        Assert.Empty(await h.NoticesAsync(AddonErrors.LoadFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_row_without_a_bundled_package_is_missing_too(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package()));
        await h.ChangeStateAsync(r => r.Enabled = false);

        await using var host = await h.StartAsync(h.Bundle(BundleKey));

        Assert.Equal(new Listed("1.0.0", "missing", null, false, AddonLoader.NotShippedReason), await ListedAsync(host));
        Assert.False((await h.StateAsync()).Enabled);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_named_only_by_duplicate_bundled_files_fails_with_the_invalid_reason(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var package = h.Package();
        await h.StartOnceAsync(h.Bundle(package));

        await using var host = await h.StartAsync(h.Bundle(BundleKey, ("a.snugaddon", package), ("b.snugaddon", h.Package("1.1.0"))));

        Assert.Equal((new Listed("1.0.0", "failed", null, false, AddonLoader.InvalidBundledReason), (string?)null),
            (await ListedAsync(host), await PingAsync(host)));
        var notices = await h.NoticesAsync(AddonErrors.FirstPartyInvalid);
        Assert.Equal([("a.snugaddon", AdminNoticeSeverity.Error), ("b.snugaddon", AdminNoticeSeverity.Error)], notices.Select(n => (n.Scope, n.Severity)));
        Assert.All(notices, n => Assert.Contains($"The id '{Id}' appears in more than one bundled package (a.snugaddon, b.snugaddon).", n.Message, StringComparison.Ordinal));
        Assert.Single(await h.AuditsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_named_only_by_a_bundled_file_with_an_otherwise_invalid_manifest_fails_with_the_invalid_reason(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package()));
        var source = h.Source("1.1.0");
        var manifestPath = Path.Combine(source, "addon.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["names"] = new JsonObject { ["de"] = "Nur Deutsch" };
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var invalid = Server.Tests.Addons.Packages.TestPackages.Build(source, new() { SigningKey = BundleKey });

        await using var host = await h.StartAsync(h.Bundle(invalid));

        Assert.Equal((new Listed("1.0.0", "failed", null, false, AddonLoader.InvalidBundledReason), (string?)null),
            (await ListedAsync(host), await PingAsync(host)));
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.FirstPartyInvalid));
        Assert.Equal((FileName, AdminNoticeSeverity.Error, $"The bundled package {FileName} was skipped: Invalid manifest: names.en is missing."),
            (notice.Scope, notice.Severity, notice.Message));
        Assert.Single(await h.AuditsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invalid_bundled_file_notice_clears_at_the_first_start_where_the_file_is_fine(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var package = h.Package();
        await h.StartOnceAsync(h.Bundle(BundleKey, ("a.snugaddon", package), ("b.snugaddon", package)));
        var raised = (await h.NoticesAsync(AddonErrors.FirstPartyInvalid)).Select(n => n.Scope).ToList();

        await using var host = await h.StartAsync(h.Bundle(BundleKey, ("a.snugaddon", package)));

        Assert.Equal(["a.snugaddon", "b.snugaddon"], raised);
        Assert.Empty(await h.NoticesAsync(AddonErrors.FirstPartyInvalid));
        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_a_restore_without_first_party_folders_the_bundled_version_loads_with_its_data_and_runs_its_restore_steps(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var bundle = h.Bundle(h.Package());
        await h.StartOnceAsync(bundle);
        await AddonFixtures.WriteGlobalAsync(h.Db, Id, "kept", "\"data\"");
        // The state a restore of an archive without addons/snugshelf.*/ leaves: rows and data, no folder, restore pending.
        Directory.Delete(Path.Combine(h.AddonsRoot, Id), recursive: true);
        await h.ChangeStateAsync(r => r.RestorePending = true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
        Assert.False((await h.StateAsync()).RestorePending);
        await using var context = await host.ContextAsync();
        Assert.Equal("\"data\"", Assert.Single(context.AddonData.Where(d => d.AddonId == Id)).Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_bundled_version_installs_directly_when_the_installed_version_folder_is_absent(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await AddonFixtures.WriteGlobalAsync(h.Db, Id, "kept", "\"data\"");
        Directory.Delete(h.VersionFolder("1.0.0"), recursive: true);

        await using var host = await h.StartAsync(h.Bundle(h.Package("1.1.0")));

        Assert.Equal((new Listed("1.1.0", "loaded", null, false, null), "1.1.0"), (await ListedAsync(host), await PingAsync(host)));
        var row = await h.StateAsync();
        Assert.Equal(("1.1.0", (string?)null), (row.InstalledVersion, row.PendingVersion));
        Assert.Equal([(SecurityAuditKind.AddonInstalled, "new"), (SecurityAuditKind.AddonInstalled, "reinstall")],
            (await h.AuditsAsync()).Select(a => (a.Kind, KindOf(a))));
        await using var context = await host.ContextAsync();
        Assert.Equal("\"data\"", Assert.Single(context.AddonData.Where(d => d.AddonId == Id)).Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_stray_remove_pending_flag_on_a_first_party_row_is_cleared_without_removing_its_folder(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var bundle = h.Bundle(h.Package());
        await h.StartOnceAsync(bundle);
        var kept = Path.Combine(h.AddonsRoot, Id, "kept.txt");
        File.WriteAllText(kept, "kept");
        await h.ChangeStateAsync(r => r.RemovePending = true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), (await ListedAsync(host), await PingAsync(host)));
        Assert.False((await h.StateAsync()).RemovePending);
        Assert.True(File.Exists(kept));
        Assert.Equal([(SecurityAuditKind.AddonInstalled, "new"), (SecurityAuditKind.AddonInstalled, "repair")],
            (await h.AuditsAsync()).Select(a => (a.Kind, KindOf(a))));
    }
}
