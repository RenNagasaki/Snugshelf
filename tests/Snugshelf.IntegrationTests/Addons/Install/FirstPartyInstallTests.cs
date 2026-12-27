using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Install;

/// <summary>
/// The installer's first-party path (work package scope items 4 to 6): every branch of the first-party version rule,
/// the trust split between the bundle key and <c>AddonPublisherKeys</c>, and <c>snugshelf.*</c> refused from the volume,
/// a URL and a repository even when signed by the bundle key (both providers). The host's bundle is replaced by one
/// that only carries the test bundle key; no addon is loaded.
/// </summary>
public sealed class FirstPartyInstallTests(PostgresFixture postgres)
{
    private const string Id = "snugshelf.fixture";
    private const string FileName = "fixture.snugaddon";

    private static readonly Ed25519PrivateKeyParameters BundleKey = TestPackages.Key(51);
    private static readonly string BundleFingerprint = TestPackages.TrustedKey(BundleKey).Fingerprint;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<InstallHost> StartAsync(DatabaseKind kind, params (string Key, string? Value)[] settings) =>
        InstallHost.StartAsync(kind, postgres,
            s => s.Replace(ServiceDescriptor.Singleton<IFirstPartyBundle>(new KeyOnlyBundle(TestPackages.TrustedKey(BundleKey)))), settings);

    private static byte[] Bundled(InstallHost host, string version = "1.0.0", string marker = "", Ed25519PrivateKeyParameters? key = null)
    {
        var source = host.Source(version, addonId: Id);
        if (marker.Length > 0)
            File.WriteAllText(Path.Combine(source, "lib", "marker.txt"), marker);
        return InstallHost.Package(source, new TestPackageOptions { SigningKey = key ?? BundleKey });
    }

    private static Task<AddonOutcome<AddonInspection>> InspectFirstPartyAsync(InstallHost host, byte[] package) =>
        host.Installer.InspectAsync(new MemoryStream(package), new AddonInspectRequest(null, AddonPackageSource.Volume, FileName) { IsFirstParty = true }, Ct);

    /// <summary>Inspects and commits a bundled package with user null, as the start step does; expects both to succeed.</summary>
    private static async Task<AddonCommitted> CommitFirstPartyAsync(InstallHost host, byte[] package)
    {
        var inspection = await InspectFirstPartyAsync(host, package);
        Assert.True(inspection.Problem is null, inspection.Problem?.Code + ": " + inspection.Problem?.Message);
        var committed = await host.Installer.CommitAsync(inspection.Value!.Token, confirmUnsigned: false, userId: null, Ct);
        Assert.True(committed.Problem is null, committed.Problem?.Code + ": " + committed.Problem?.Message);
        return committed.Value!;
    }

    private static async Task AssertUpToDateAsync(InstallHost host, byte[] package)
    {
        var outcome = await InspectFirstPartyAsync(host, package);
        Assert.Equal((409, AddonInstallErrors.VersionNotNewer), (outcome.Problem?.Status, outcome.Problem?.Code));
        Assert.Empty(host.Staged());
    }

    private static string MarkerIn(string folder) => File.ReadAllText(Path.Combine(folder, "lib", "marker.txt"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_bundled_addon_installs_enabled_with_an_audit_of_source_first_party_and_no_user(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);

        var inspection = (await InspectFirstPartyAsync(host, package)).Value!;
        var committed = await host.Installer.CommitAsync(inspection.Token, confirmUnsigned: false, userId: null, Ct);

        Assert.Equal((AddonInstallKind.New, AddonTrust.Signed, BundleFingerprint, (string?)null), (inspection.Kind, inspection.Trust, inspection.KeyFingerprint, inspection.KeyName));
        Assert.Equal(new AddonCommitted(Id, "1.0.0", AddonInstallKind.New, AddonTrust.Signed, BundleFingerprint, false), committed.Value);
        var row = await host.StateAsync(Id);
        Assert.Equal((AddonStatus.Installed, true, "1.0.0", BundleFingerprint, inspection.ContentDigest, false, (Guid?)null),
            (row.Status, row.Enabled, row.InstalledVersion, row.TrustedPublisherKey, row.ContentDigest, row.UnsignedConfirmed, row.InstalledByUserId));
        var audit = Assert.Single(await host.AuditsAsync());
        Assert.Equal((SecurityAuditKind.AddonInstalled, (Guid?)null), (audit.Kind, audit.ActorId));
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((Id, "1.0.0", "firstParty", FileName, "signed", BundleFingerprint, "new"),
            ((string?)detail["addonId"], (string?)detail["version"], (string?)detail["source"], (string?)detail["sourceLabel"], (string?)detail["trust"],
                (string?)detail["fingerprint"], (string?)detail["kind"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_bundle_again_is_up_to_date_and_writes_nothing(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);
        await CommitFirstPartyAsync(host, package);
        var before = await host.StateAsync(Id);
        host.Clock.Advance(TimeSpan.FromMinutes(5));

        await AssertUpToDateAsync(host, package);

        Assert.Equal(before.UpdatedAt, (await host.StateAsync(Id)).UpdatedAt);
        Assert.Single(await host.AuditsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundled_package_above_the_operator_package_limit_still_installs(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, ("Addons:MaxPackageMiB", "1"));
        var source = host.Source(addonId: Id);
        var noise = new byte[1024 * 1024 + 4096];
        new Random(7).NextBytes(noise);
        File.WriteAllBytes(Path.Combine(source, "lib", "noise.bin"), noise);
        var package = InstallHost.Package(source, new TestPackageOptions { SigningKey = BundleKey });
        Assert.True(package.Length > 1024 * 1024);

        var committed = await CommitFirstPartyAsync(host, package);

        Assert.Equal((Id, "1.0.0", AddonInstallKind.New), (committed.AddonId, committed.Version, committed.Kind));
        Assert.True(File.Exists(Path.Combine(host.VersionFolder("1.0.0", Id), "lib", "noise.bin")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_higher_and_a_lower_bundled_version_each_become_the_pending_version(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));

        var higher = await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));
        var afterHigher = await host.StateAsync(Id);
        var lower = await CommitFirstPartyAsync(host, Bundled(host, "0.9.0"));
        var afterLower = await host.StateAsync(Id);

        Assert.Equal((AddonInstallKind.Pending, AddonInstallKind.Pending), (higher.Kind, lower.Kind));
        Assert.Equal(("1.0.0", "1.1.0", BundleFingerprint), (afterHigher.InstalledVersion, afterHigher.PendingVersion, afterHigher.PendingPublisherKey));
        Assert.Equal(("1.0.0", "0.9.0", BundleFingerprint), (afterLower.InstalledVersion, afterLower.PendingVersion, afterLower.PendingPublisherKey));
        Assert.True(Directory.Exists(host.VersionFolder("0.9.0", Id)));
        var updates = (await host.AuditsAsync()).Where(a => a.Kind == SecurityAuditKind.AddonUpdated).Select(a => JsonNode.Parse(a.Detail)!).ToList();
        Assert.Equal([("1.1.0", "1.0.0", "pending"), ("0.9.0", "1.0.0", "pending")],
            updates.Select(d => ((string?)d["version"], (string?)d["previousVersion"], (string?)d["kind"])));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundle_equal_to_the_pending_version_with_another_digest_replaces_it(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        var first = (await InspectFirstPartyAsync(host, Bundled(host, "1.1.0", "first"))).Value!;
        await host.Installer.CommitAsync(first.Token, false, null, Ct);

        var second = await InspectFirstPartyAsync(host, Bundled(host, "1.1.0", "second"));
        await host.Installer.CommitAsync(second.Value!.Token, false, null, Ct);

        Assert.Equal(AddonInstallKind.Pending, second.Value.Kind);
        var row = await host.StateAsync(Id);
        Assert.Equal(("1.1.0", second.Value.ContentDigest), (row.PendingVersion, row.PendingContentDigest));
        Assert.NotEqual(first.ContentDigest, second.Value.ContentDigest);
        Assert.Equal("second", MarkerIn(host.VersionFolder("1.1.0", Id)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_stored_with_another_fingerprint_is_replaced_by_the_same_bundle(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        var pending = Bundled(host, "1.1.0");
        await CommitFirstPartyAsync(host, pending);
        await host.ChangeStateAsync(r => r.PendingPublisherKey = new string('a', 64), Id);

        var replaced = await CommitFirstPartyAsync(host, pending);

        Assert.Equal(AddonInstallKind.Pending, replaced.Kind);
        Assert.Equal(BundleFingerprint, (await host.StateAsync(Id)).PendingPublisherKey);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_pending_bundle_with_its_folder_intact_is_up_to_date(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        var pending = Bundled(host, "1.1.0");
        await CommitFirstPartyAsync(host, pending);

        await AssertUpToDateAsync(host, pending);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_absent_or_changed_pending_folder_is_replaced(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        var pending = Bundled(host, "1.1.0", "pending");
        await CommitFirstPartyAsync(host, pending);
        var pendingFolder = host.VersionFolder("1.1.0", Id);

        Directory.Delete(pendingFolder, recursive: true);
        var afterDelete = await CommitFirstPartyAsync(host, pending);
        Assert.Equal("pending", MarkerIn(pendingFolder));

        File.WriteAllText(Path.Combine(pendingFolder, "lib", "marker.txt"), "tampered");
        var afterChange = await CommitFirstPartyAsync(host, pending);

        Assert.Equal((AddonInstallKind.Pending, AddonInstallKind.Pending), (afterDelete.Kind, afterChange.Kind));
        Assert.Equal("pending", MarkerIn(pendingFolder));
        Assert.Equal("1.1.0", (await host.StateAsync(Id)).PendingVersion);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bundle_back_at_the_installed_version_drops_the_pending_version(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var installed = Bundled(host, "1.0.0", "installed");
        await CommitFirstPartyAsync(host, installed);
        var digest = (await host.StateAsync(Id)).ContentDigest;
        await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));

        var dropped = await CommitFirstPartyAsync(host, installed);

        Assert.Equal((Id, "1.0.0", AddonInstallKind.Pending), (dropped.AddonId, dropped.Version, dropped.Kind));
        var row = await host.StateAsync(Id);
        Assert.Equal(("1.0.0", digest, (string?)null, (string?)null, (string?)null),
            (row.InstalledVersion, row.ContentDigest, row.PendingVersion, row.PendingContentDigest, row.PendingPublisherKey));
        Assert.Equal("installed", MarkerIn(host.VersionFolder("1.0.0", Id)));
        Assert.True(Directory.Exists(host.VersionFolder("1.1.0", Id)));
        Assert.Empty(host.Staged());
        var detail = JsonNode.Parse((await host.AuditsAsync()).Last(a => a.Kind == SecurityAuditKind.AddonUpdated).Detail)!;
        Assert.Equal(("1.0.0", "1.1.0", "firstParty"), ((string?)detail["version"], (string?)detail["previousVersion"], (string?)detail["source"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_installed_version_with_another_digest_is_repaired_in_place(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0", "old build"));
        await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));

        var inspection = (await InspectFirstPartyAsync(host, Bundled(host, "1.0.0", "new build"))).Value!;
        var repaired = await host.Installer.CommitAsync(inspection.Token, false, null, Ct);

        Assert.Equal(AddonInstallKind.Repair, repaired.Value!.Kind);
        var row = await host.StateAsync(Id);
        Assert.Equal(("1.0.0", inspection.ContentDigest, (string?)null), (row.InstalledVersion, row.ContentDigest, row.PendingVersion));
        Assert.Equal("new build", MarkerIn(host.VersionFolder("1.0.0", Id)));
        var detail = JsonNode.Parse((await host.AuditsAsync()).Last().Detail)!;
        Assert.Equal(("repair", "firstParty"), ((string?)detail["kind"], (string?)detail["source"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_installed_version_stored_with_another_fingerprint_is_repaired(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);
        await CommitFirstPartyAsync(host, package);
        await host.ChangeStateAsync(r => r.TrustedPublisherKey = new string('b', 64), Id);

        var repaired = await CommitFirstPartyAsync(host, package);

        Assert.Equal(AddonInstallKind.Repair, repaired.Kind);
        Assert.Equal(BundleFingerprint, (await host.StateAsync(Id)).TrustedPublisherKey);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_absent_or_changed_installed_folder_is_repaired(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host, "1.0.0", "original");
        await CommitFirstPartyAsync(host, package);
        var folder = host.VersionFolder("1.0.0", Id);

        Directory.Delete(folder, recursive: true);
        var afterDelete = await CommitFirstPartyAsync(host, package);
        Assert.Equal("original", MarkerIn(folder));

        File.WriteAllText(Path.Combine(folder, "lib", "extra.txt"), "added later");
        var afterChange = await CommitFirstPartyAsync(host, package);

        Assert.Equal((AddonInstallKind.Repair, AddonInstallKind.Repair), (afterDelete.Kind, afterChange.Kind));
        Assert.False(File.Exists(Path.Combine(folder, "lib", "extra.txt")));
        await AssertUpToDateAsync(host, package);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_row_is_reinstalled_with_the_bundled_version(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        await host.ChangeStateAsync(r =>
        {
            r.Status = AddonStatus.Missing;
            r.Reason = "The image no longer ships this addon.";
        }, Id);

        var reinstalled = await CommitFirstPartyAsync(host, Bundled(host, "1.2.0"));

        Assert.Equal(AddonInstallKind.Reinstall, reinstalled.Kind);
        var row = await host.StateAsync(Id);
        Assert.Equal((AddonStatus.Installed, "1.2.0", (string?)null, (string?)null), (row.Status, row.InstalledVersion, row.Reason, row.PendingVersion));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_row_is_not_reinstalled_unless_its_files_differ(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);
        await CommitFirstPartyAsync(host, package);
        await host.ChangeStateAsync(r =>
        {
            r.Status = AddonStatus.Failed;
            r.Reason = "Configure threw.";
        }, Id);

        await AssertUpToDateAsync(host, package);
        Assert.Equal(AddonStatus.Failed, (await host.StateAsync(Id)).Status);

        File.WriteAllText(Path.Combine(host.VersionFolder("1.0.0", Id), "lib", "data.txt"), "changed");
        var repaired = await CommitFirstPartyAsync(host, package);

        Assert.Equal(AddonInstallKind.Repair, repaired.Kind);
        Assert.Equal((AddonStatus.Installed, (string?)null), ((await host.StateAsync(Id)).Status, (await host.StateAsync(Id)).Reason));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_remove_pending_first_party_row_is_cleared_and_takes_the_bundle(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);
        await CommitFirstPartyAsync(host, package);
        await host.ChangeStateAsync(r => r.RemovePending = true, Id);

        var cleared = await CommitFirstPartyAsync(host, package);
        Assert.Equal((AddonInstallKind.Repair, false), (cleared.Kind, (await host.StateAsync(Id)).RemovePending));

        await host.ChangeStateAsync(r => r.RemovePending = true, Id);
        var pending = await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));
        var row = await host.StateAsync(Id);
        Assert.Equal((AddonInstallKind.Pending, false, "1.1.0"), (pending.Kind, row.RemovePending, row.PendingVersion));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_first_party_addon_still_gets_its_pending_version(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        await host.ChangeStateAsync(r => r.Enabled = false, Id);

        var pending = await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));

        var row = await host.StateAsync(Id);
        Assert.Equal((AddonInstallKind.Pending, false, "1.0.0", "1.1.0"), (pending.Kind, row.Enabled, row.InstalledVersion, row.PendingVersion));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_pending_version_signed_by_the_bundle_key_never_waits_for_a_confirmation(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await CommitFirstPartyAsync(host, Bundled(host, "1.0.0"));
        await CommitFirstPartyAsync(host, Bundled(host, "1.1.0"));
        var trust = await host.Host.Host.Services.GetRequiredService<IAddonTrust>().ReadAsync(Ct);

        Assert.False(AddonPendingConfirmation.Waits(await host.StateAsync(Id), trust));
        var confirm = await host.Installer.ConfirmAsync(Id, host.Host.AdminId, Ct);
        Assert.Equal((409, AddonInstallErrors.NotAwaitingConfirmation), (confirm.Problem?.Status, confirm.Problem?.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_package_needs_the_bundle_key_and_a_trusted_publisher_key_does_not_count(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var publisher = TestPackages.Key(52);
        await host.TrustAsync(publisher, "Publisher");

        var byPublisher = await InspectFirstPartyAsync(host, Bundled(host, key: publisher));
        var unsigned = await InspectFirstPartyAsync(host, InstallHost.Package(host.Source(addonId: Id)));
        var thirdParty = await InspectFirstPartyAsync(host, InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = BundleKey }));

        Assert.Equal((400, AddonInstallErrors.IdReserved), (byPublisher.Problem?.Status, byPublisher.Problem?.Code));
        Assert.Equal((400, AddonInstallErrors.IdReserved), (unsigned.Problem?.Status, unsigned.Problem?.Code));
        Assert.Equal((400, AddonInstallErrors.PackageInvalid), (thirdParty.Problem?.Status, thirdParty.Problem?.Code));
        Assert.Null(await host.FindStateAsync(Id));
        Assert.Empty(host.Staged());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_bundle_key_does_not_sign_a_third_party_package_until_an_admin_trusts_it(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = BundleKey });

        var untrusted = await host.InspectedAsync(package);
        await host.TrustAsync(BundleKey, "Bundle key as publisher");
        var trusted = await host.InspectedAsync(package);

        Assert.Equal((AddonTrust.Unsigned, BundleFingerprint), (untrusted.Trust, untrusted.KeyFingerprint));
        Assert.Equal((AddonTrust.Signed, BundleFingerprint, "Bundle key as publisher"), (trusted.Trust, trusted.KeyFingerprint, trusted.KeyName));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_signature_check_at_load_trusts_only_the_bundle_key_for_first_party_and_only_rows_for_others(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var publisher = TestPackages.Key(53);
        await host.TrustAsync(publisher, "Publisher");
        var publisherFingerprint = TestPackages.TrustedKey(publisher).Fingerprint;
        await CommitFirstPartyAsync(host, Bundled(host));
        var row = await host.StateAsync(Id);
        var check = host.Host.Host.Services.GetRequiredService<IAddonSignatureCheck>();
        AddonSignatureSubject Subject(string addonId, string fingerprint) =>
            new(addonId, host.VersionFolder("1.0.0", Id), row.ContentDigest, fingerprint, UnsignedConfirmed: false, Pending: false);

        var bundleForFirstParty = await check.CheckAsync(Subject(Id, BundleFingerprint), Ct);
        var publisherForFirstParty = await check.CheckAsync(Subject(Id, publisherFingerprint), Ct);
        var bundleForThirdParty = await check.CheckAsync(Subject(InstallHost.AddonId, BundleFingerprint), Ct);
        var publisherForThirdParty = await check.CheckAsync(Subject(InstallHost.AddonId, publisherFingerprint), Ct);

        Assert.Equal(
            [AddonSignatureOutcome.Ok, AddonSignatureOutcome.AwaitingConfirmation, AddonSignatureOutcome.AwaitingConfirmation, AddonSignatureOutcome.Ok],
            new[] { bundleForFirstParty, publisherForFirstParty, bundleForThirdParty, publisherForThirdParty }.Select(s => s.Outcome));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_id_signed_by_the_bundle_key_is_refused_from_the_volume_a_url_and_a_repository(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var package = Bundled(host);
        var sha256 = InstallHost.Sha256(package);

        var volume = await host.InspectAsync(package, AddonPackageSource.Volume, withHash: false);
        var url = await host.InspectAsync(package, AddonPackageSource.Url, sha256);
        var repository = await host.Installer.InspectAsync(new MemoryStream(package),
            new AddonInspectRequest(sha256, AddonPackageSource.Repository, "Example repository", (Id, "1.0.0")), Ct);

        Assert.Equal(
            [(400, AddonInstallErrors.IdReserved), (400, AddonInstallErrors.IdReserved), (400, AddonInstallErrors.IdReserved)],
            new[] { volume, url, repository }.Select(o => (o.Problem?.Status, o.Problem?.Code)));
        Assert.Null(await host.FindStateAsync(Id));
        Assert.Empty(host.Staged());
    }

    /// <summary>A bundle without packages that carries <paramref name="key"/>: the installer tests pass packages themselves.</summary>
    private sealed class KeyOnlyBundle(Snugshelf.Server.Addons.Packages.PublisherKey key) : IFirstPartyBundle
    {
        private readonly FirstPartyBundleContents _contents = new(key, [], []);

        public Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(_contents);
    }
}
