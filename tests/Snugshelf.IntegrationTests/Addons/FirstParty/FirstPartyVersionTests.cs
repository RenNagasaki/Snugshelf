using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using static Snugshelf.IntegrationTests.Addons.FirstParty.FirstPartyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>
/// The first-party bundle at the start (work package scope items 5 and 6): the "Install" and "Versions" criteria with
/// the FirstParty fixture packed per start and loaded through the start step and the loader. Versions are asserted
/// through <c>GET /addons</c> and the fixture's <c>GET ping</c>. Both providers.
/// </summary>
public sealed class FirstPartyVersionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Listed Listed, string? Ping)> ReadAsync(Metadata.ItemHost host) => (await ListedAsync(host), await PingAsync(host));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundled_addon_installs_enabled_and_loads_in_the_same_start_with_a_first_party_audit(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var package = h.Package();

        await using var host = await h.StartAsync(h.Bundle(package));

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), await ReadAsync(host));
        var row = await h.StateAsync();
        Assert.Equal((true, BundleFingerprint, await DigestAsync(package), (Guid?)null), (row.Enabled, row.TrustedPublisherKey, row.ContentDigest, row.InstalledByUserId));
        var audit = Assert.Single(await h.AuditsAsync());
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((SecurityAuditKind.AddonInstalled, (Guid?)null, "firstParty", FileName, "new"),
            (audit.Kind, audit.ActorId, (string?)detail["source"], (string?)detail["sourceLabel"], (string?)detail["kind"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_start_with_the_same_bundle_writes_no_audit_row_and_keeps_the_row_time(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var bundle = h.Bundle(h.Package());
        await h.StartOnceAsync(bundle);
        var before = await h.StateAsync();

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), await ReadAsync(host));
        Assert.Equal(before.UpdatedAt, (await h.StateAsync()).UpdatedAt);
        Assert.Single(await h.AuditsAsync());
        Assert.Empty(await h.NoticesAsync(AddonErrors.FirstPartyInvalid));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_operator_package_limit_of_one_MiB_does_not_refuse_a_larger_bundled_package(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var source = h.Source();
        var noise = new byte[1024 * 1024 + 4096];
        new Random(11).NextBytes(noise);
        File.WriteAllBytes(Path.Combine(source, "noise.bin"), noise);
        var package = Server.Tests.Addons.Packages.TestPackages.Build(source, new Server.Tests.Addons.Packages.TestPackageOptions { SigningKey = BundleKey });
        Assert.True(package.Length > 1024 * 1024);

        await using var host = await h.StartAsync(h.Bundle(package), settings: ("Addons:MaxPackageMiB", "1"));

        Assert.Equal((new Listed("1.0.0", "loaded", null, false, null), "1.0.0"), await ReadAsync(host));
        Assert.True(File.Exists(Path.Combine(h.VersionFolder("1.0.0"), "noise.bin")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_higher_bundled_version_becomes_pending_and_loads_in_the_same_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));

        await using var host = await h.StartAsync(h.Bundle(h.Package("1.1.0")));

        Assert.Equal((new Listed("1.1.0", "loaded", null, false, null), "1.1.0"), await ReadAsync(host));
        var audit = (await h.AuditsAsync())[^1];
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((SecurityAuditKind.AddonUpdated, "1.1.0", "1.0.0", "firstParty"),
            (audit.Kind, (string?)detail["version"], (string?)detail["previousVersion"], (string?)detail["source"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_lower_bundled_version_becomes_pending_and_loads_in_the_same_start(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));

        await using var host = await h.StartAsync(h.Bundle(h.Package("0.9.0")));

        Assert.Equal((new Listed("0.9.0", "loaded", null, false, null), "0.9.0"), await ReadAsync(host));
        Assert.Equal(SecurityAuditKind.AddonUpdated, (await h.AuditsAsync())[^1].Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundle_equal_to_the_pending_version_with_another_digest_replaces_it(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await h.ChangeStateAsync(r => r.Enabled = false);
        await h.StartOnceAsync(h.Bundle(h.Package("1.1.0", marker: "first")));
        var second = h.Package("1.1.0", marker: "second");

        await using var host = await h.StartAsync(h.Bundle(second));

        Assert.Equal(new Listed("1.0.0", "disabled", "1.1.0", false, null), await ListedAsync(host));
        var row = await h.StateAsync();
        Assert.Equal(("1.1.0", await DigestAsync(second)), (row.PendingVersion, row.PendingContentDigest));
        Assert.Equal("second", File.ReadAllText(Path.Combine(h.VersionFolder("1.1.0"), "marker.txt")));
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated, SecurityAuditKind.AddonUpdated], (await h.AuditsAsync()).Select(a => a.Kind));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_pending_version_never_awaits_a_confirmation_in_the_list_the_loader_or_the_start_step(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await h.ChangeStateAsync(r => r.Enabled = false);
        var bundle = h.Bundle(h.Package("1.1.0"));
        var listedDisabled = await h.StartOnceAsync(bundle, ListedAsync);
        await h.ChangeStateAsync(r => r.Enabled = true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal(new Listed("1.0.0", "disabled", "1.1.0", false, null), listedDisabled);
        Assert.Equal((new Listed("1.1.0", "loaded", null, false, null), "1.1.0"), await ReadAsync(host));
        Assert.Empty(await h.NoticesAsync(AddonErrors.AwaitingConfirmation));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundle_back_at_the_installed_version_drops_the_pending_one(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var installed = h.Package("1.0.0");
        await h.StartOnceAsync(h.Bundle(installed));
        await h.ChangeStateAsync(r => r.Enabled = false);
        await h.StartOnceAsync(h.Bundle(h.Package("1.1.0")));

        await using var host = await h.StartAsync(h.Bundle(installed));

        Assert.Equal(new Listed("1.0.0", "disabled", null, false, null), await ListedAsync(host));
        var row = await h.StateAsync();
        Assert.Equal(((string?)null, (string?)null), (row.PendingVersion, row.PendingContentDigest));
        var audit = (await h.AuditsAsync())[^1];
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((SecurityAuditKind.AddonUpdated, "1.0.0", "1.1.0"), (audit.Kind, (string?)detail["version"], (string?)detail["previousVersion"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_first_party_addon_keeps_its_pending_version_until_it_is_enabled(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await h.ChangeStateAsync(r => r.Enabled = false);
        var bundle = h.Bundle(h.Package("1.1.0"));
        await h.StartOnceAsync(bundle);
        var whileDisabled = await h.StartOnceAsync(bundle, ReadAsync);
        await h.ChangeStateAsync(r => r.Enabled = true);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal((new Listed("1.0.0", "disabled", "1.1.0", false, null), (string?)null), whileDisabled);
        Assert.Equal((new Listed("1.1.0", "loaded", null, false, null), "1.1.0"), await ReadAsync(host));
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated], (await h.AuditsAsync()).Select(a => a.Kind));
    }
}
