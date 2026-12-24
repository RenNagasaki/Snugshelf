using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Install;

/// <summary>
/// Inspect then commit (work package scope items 5 and 7): the inspection answer, trust, the version rule branches,
/// tokens, locks, the switch with its rollback and an interrupted install (both providers).
/// </summary>
public sealed class InstallCommitTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_signed_package_inspects_with_its_details_and_commits_a_new_installed_row(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var key = TestPackages.Key(3);
        await host.TrustAsync(key, "Example 2026");
        var fingerprint = TestPackages.TrustedKey(key).Fingerprint;
        var package = InstallHost.Package(host.Source("1.2.0"), new TestPackageOptions { SigningKey = key });

        var inspection = await host.InspectedAsync(package);

        Assert.Matches("^[0-9a-f]{32}$", inspection.Token);
        Assert.Equal((InstallHost.AddonId, "1.2.0", "Example", "MIT", "https://example.org/pkg"),
            (inspection.AddonId, inspection.Version, inspection.Publisher, inspection.License, inspection.Source));
        Assert.Equal((AddonTrust.Signed, fingerprint, "Example 2026"), (inspection.Trust, inspection.KeyFingerprint, inspection.KeyName));
        Assert.Equal((AddonInstallKind.New, (string?)null, (string?)null), (inspection.Kind, inspection.InstalledVersion, inspection.PendingVersion));
        Assert.Equal(["casts"], inspection.Contributes["libraryTypes"]);
        Assert.Equal("Paket", inspection.Names["de"]);
        Assert.Equal("A test package.", inspection.Descriptions["en"]);
        Assert.Equal(host.Clock.GetUtcNow() + TimeSpan.FromMinutes(30), inspection.ExpiresAt);
        Assert.Null(await host.FindStateAsync());
        Assert.False(Directory.Exists(Path.Combine(host.AddonsRoot, InstallHost.AddonId)));

        var outcome = await host.CommitAsync(inspection.Token);

        Assert.Equal(new AddonCommitted(InstallHost.AddonId, "1.2.0", AddonInstallKind.New, AddonTrust.Signed, fingerprint, false), outcome.Value);
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Installed, true, "1.2.0", fingerprint, inspection.ContentDigest, false, host.Host.AdminId),
            (row.Status, row.Enabled, row.InstalledVersion, row.TrustedPublisherKey, row.ContentDigest, row.UnsignedConfirmed, row.InstalledByUserId));
        Assert.Equal("{\"libraryTypes\":[\"casts\"]}", row.Contributes);
        Assert.Equal(("Example", "MIT", (string?)null), (row.Publisher, row.License, row.PendingVersion));
        Assert.Equal("placeholder 1.2.0", File.ReadAllText(Path.Combine(host.VersionFolder("1.2.0"), InstallHost.EntryAssembly)));
        Assert.True(File.Exists(Path.Combine(host.VersionFolder("1.2.0"), "signature.json")));
        Assert.Empty(host.Staged());
        var audit = Assert.Single(await host.AuditsAsync());
        Assert.Equal((SecurityAuditKind.AddonInstalled, host.Host.AdminId), (audit.Kind, audit.ActorId));
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((InstallHost.AddonId, "1.2.0", "url", "signed", fingerprint, "new"),
            ((string?)detail["addonId"], (string?)detail["version"], (string?)detail["source"], (string?)detail["trust"], (string?)detail["fingerprint"],
                (string?)detail["kind"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_package_commits_only_with_the_confirmation(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));
        Assert.Equal((AddonTrust.Unsigned, (string?)null), (inspection.Trust, inspection.KeyFingerprint));

        var refused = await host.CommitAsync(inspection.Token, confirmUnsigned: false);

        Assert.Equal((400, AddonInstallErrors.UnsignedNeedsConfirmation), (refused.Problem!.Status, refused.Problem.Code));
        Assert.Null(await host.FindStateAsync());
        Assert.False(Directory.Exists(host.VersionFolder("1.0.0")));

        var committed = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal((AddonTrust.Unsigned, false), (committed.Value!.Trust, committed.Value.AwaitingConfirmation));
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Installed, true, (string?)null), (row.Status, row.UnsignedConfirmed, row.TrustedPublisherKey));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_package_signed_by_an_unknown_key_counts_as_unsigned_and_names_the_fingerprint(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var key = TestPackages.Key(9);

        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = key }));

        Assert.Equal((AddonTrust.Unsigned, TestPackages.TrustedKey(key).Fingerprint, (string?)null), (inspection.Trust, inspection.KeyFingerprint, inspection.KeyName));
        Assert.Equal(AddonInstallErrors.UnsignedNeedsConfirmation, (await host.CommitAsync(inspection.Token)).Problem!.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_volume_package_commits_without_confirmation_and_waits(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()), AddonPackageSource.Volume);

        var outcome = await host.Installer.CommitAsync(inspection.Token, confirmUnsigned: false, userId: null, Ct);

        Assert.True(outcome.Value!.AwaitingConfirmation);
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.AwaitingConfirmation, false, (Guid?)null), (row.Status, row.UnsignedConfirmed, row.InstalledByUserId));
        Assert.True(Directory.Exists(host.VersionFolder("1.0.0")));
        var detail = JsonNode.Parse(Assert.Single(await host.AuditsAsync()).Detail)!;
        Assert.Equal(("volume", "pkg.snugaddon"), ((string?)detail["source"], (string?)detail["sourceLabel"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_without_its_folder_takes_any_version_as_reinstall_and_keeps_its_data(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0")));
        Directory.Delete(host.VersionFolder("1.0.0"), recursive: true);
        await host.ChangeStateAsync(r =>
        {
            r.Status = AddonStatus.Missing;
            r.Reason = "removed";
            r.RestorePending = true;
            r.StoreSchemaVersion = 2;
        });
        await using (var context = host.Db.CreateContexts().CreateDbContext())
        {
            context.AddonData.Add(AddonData.Create(InstallHost.AddonId, AddonDataScope.Global, "kept", "\"value\"", DateTimeOffset.UtcNow));
            await context.SaveChangesAsync(Ct);
        }

        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source("0.5.0")));
        Assert.Equal((AddonInstallKind.Reinstall, "1.0.0"), (inspection.Kind, inspection.InstalledVersion));
        var outcome = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal(AddonInstallKind.Reinstall, outcome.Value!.Kind);
        var row = await host.StateAsync();
        Assert.Equal(("0.5.0", AddonStatus.Installed, (string?)null, true, 2), (row.InstalledVersion, row.Status, row.Reason, row.RestorePending, row.StoreSchemaVersion));
        Assert.True(Directory.Exists(host.VersionFolder("0.5.0")));
        await using var read = host.Db.CreateContexts().CreateDbContext();
        Assert.Equal("\"value\"", (await read.AddonData.AsNoTracking().SingleAsync(d => d.AddonId == InstallHost.AddonId, Ct)).Value);
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonInstalled], (await host.AuditsAsync()).Select(a => a.Kind));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_row_accepts_the_same_version_as_a_repair_and_replaces_the_folder(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0")));
        var before = await host.StateAsync();
        await host.ChangeStateAsync(r =>
        {
            r.Status = AddonStatus.Failed;
            r.Reason = "Configure threw.";
        });
        var repaired = host.Source("1.0.0");
        File.WriteAllText(Path.Combine(repaired, "lib", "data.txt"), "repaired");

        var inspection = await host.InspectedAsync(InstallHost.Package(repaired));
        Assert.Equal(AddonInstallKind.Repair, inspection.Kind);
        var outcome = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal(AddonInstallKind.Repair, outcome.Value!.Kind);
        Assert.Equal("repaired", File.ReadAllText(Path.Combine(host.VersionFolder("1.0.0"), "lib", "data.txt")));
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Installed, (string?)null, inspection.ContentDigest), (row.Status, row.Reason, row.ContentDigest));
        Assert.NotEqual(before.ContentDigest, row.ContentDigest);
        Assert.Empty(host.Staged());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_newer_version_becomes_pending_and_a_second_one_replaces_it(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var key = TestPackages.Key(5);
        await host.TrustAsync(key);
        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0")));
        var installed = await host.StateAsync();

        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source("2.0.0"), new TestPackageOptions { SigningKey = key }));
        Assert.Equal((AddonInstallKind.Pending, "1.0.0", (string?)null), (inspection.Kind, inspection.InstalledVersion, inspection.PendingVersion));
        Assert.Equal(AddonInstallKind.Pending, (await host.CommitAsync(inspection.Token)).Value!.Kind);

        var row = await host.StateAsync();
        Assert.Equal(("1.0.0", installed.ContentDigest, installed.Contributes, AddonStatus.Installed), (row.InstalledVersion, row.ContentDigest, row.Contributes, row.Status));
        Assert.Equal(("2.0.0", inspection.ContentDigest, TestPackages.TrustedKey(key).Fingerprint, false, 0),
            (row.PendingVersion, row.PendingContentDigest, row.PendingPublisherKey, row.PendingUnsignedConfirmed, row.PendingAttempts));
        var update = (await host.AuditsAsync()).Single(a => a.Kind == SecurityAuditKind.AddonUpdated);
        Assert.Equal(("2.0.0", "1.0.0"), ((string?)JsonNode.Parse(update.Detail)!["version"], (string?)JsonNode.Parse(update.Detail)!["previousVersion"]));

        var second = await host.InspectedAsync(InstallHost.Package(host.Source("1.5.0")));
        Assert.Equal((AddonInstallKind.Pending, "2.0.0"), (second.Kind, second.PendingVersion));
        await host.CommitAsync(second.Token, confirmUnsigned: true);

        row = await host.StateAsync();
        Assert.Equal(("1.0.0", "1.5.0", second.ContentDigest, (string?)null, true),
            (row.InstalledVersion, row.PendingVersion, row.PendingContentDigest, row.PendingPublisherKey, row.PendingUnsignedConfirmed));
        Assert.True(Directory.Exists(host.VersionFolder("1.0.0")));
        Assert.True(Directory.Exists(host.VersionFolder("1.5.0")));
        Assert.True(Directory.Exists(host.VersionFolder("2.0.0")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_taken_addon_lock_answers_busy_and_the_token_stays_valid(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));

        await using (var held = await host.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(InstallHost.AddonId), Ct))
        {
            Assert.NotNull(held);
            var busy = await host.CommitAsync(inspection.Token, confirmUnsigned: true);
            Assert.Equal((409, AddonInstallErrors.Busy), (busy.Problem!.Status, busy.Problem.Code));
            Assert.Null(await host.FindStateAsync());
        }

        Assert.NotNull((await host.CommitAsync(inspection.Token, confirmUnsigned: true)).Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_backup_lock_answers_server_busy(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));
        await using var backup = await host.Locks.TryAcquireAsync(JobLockKeys.Backup, Ct);
        Assert.NotNull(backup);

        var outcome = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal((409, AddonErrors.ServerBusy), (outcome.Problem!.Status, outcome.Problem.Code));
        Assert.Null(await host.FindStateAsync());
        Assert.False(Directory.Exists(host.VersionFolder("1.0.0")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_expired_token_answers_not_found_and_the_next_inspect_deletes_its_staging_folder(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var expired = await host.InspectedAsync(InstallHost.Package(host.Source()));
        host.Clock.Advance(TimeSpan.FromMinutes(30));

        var outcome = await host.CommitAsync(expired.Token, confirmUnsigned: true);

        Assert.Equal((404, AddonInstallErrors.InspectionNotFound), (outcome.Problem!.Status, outcome.Problem.Code));
        Assert.Equal([expired.Token], host.Staged());
        var next = await host.InspectedAsync(InstallHost.Package(host.Source()));
        Assert.Equal([next.Token], host.Staged());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_malformed_or_unknown_token_answers_not_found(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        Directory.CreateDirectory(Path.Combine(host.Db.Root, "config", "x"));

        foreach (var token in new[] { "../x", "", new string('a', 32), new string('A', 32), "../" + new string('a', 29) })
        {
            var outcome = await host.CommitAsync(token, confirmUnsigned: true);
            Assert.Equal((404, AddonInstallErrors.InspectionNotFound), (outcome.Problem!.Status, outcome.Problem.Code));
        }
        Assert.True(Directory.Exists(Path.Combine(host.Db.Root, "config", "x")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_fourth_inspection_evicts_the_oldest(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var inspections = new List<AddonInspection>();
        for (var i = 0; i < 4; i++)
            inspections.Add(await host.InspectedAsync(InstallHost.Package(host.Source())));

        Assert.Equal(inspections.Skip(1).Select(i => i.Token).Order(StringComparer.Ordinal), host.Staged());
        Assert.Equal(AddonInstallErrors.InspectionNotFound, (await host.CommitAsync(inspections[0].Token, confirmUnsigned: true)).Problem!.Code);
        Assert.NotNull((await host.CommitAsync(inspections[1].Token, confirmUnsigned: true)).Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_untrusted_between_inspect_and_commit_needs_the_unsigned_confirmation(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var key = TestPackages.Key(11);
        await host.TrustAsync(key);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = key }));
        Assert.Equal(AddonTrust.Signed, inspection.Trust);
        await host.UntrustAsync(key);

        Assert.Equal(AddonInstallErrors.UnsignedNeedsConfirmation, (await host.CommitAsync(inspection.Token)).Problem!.Code);
        var outcome = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal((AddonTrust.Unsigned, TestPackages.TrustedKey(key).Fingerprint), (outcome.Value!.Trust, outcome.Value.KeyFingerprint));
        var row = await host.StateAsync();
        Assert.Equal(((string?)null, true), (row.TrustedPublisherKey, row.UnsignedConfirmed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_repair_write_swaps_the_old_folder_back(DatabaseKind kind)
    {
        var seam = new TestInstallSeam();
        await using var host = await InstallHost.StartAsync(kind, postgres, s => s.AddSingleton<IAddonInstallSeam>(seam));
        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0")));
        await host.ChangeStateAsync(r => r.Status = AddonStatus.Failed);
        var before = await host.StateAsync();
        var repaired = host.Source("1.0.0");
        File.WriteAllText(Path.Combine(repaired, "lib", "data.txt"), "repaired");
        var inspection = await host.InspectedAsync(InstallHost.Package(repaired));
        seam.OnBeforeSwitch = async (id, ct) =>
        {
            // Another writer changes the row, so the commit's write fails on the row version.
            await using var context = host.Db.CreateContexts().CreateDbContext();
            await context.AddonStates.Where(a => a.AddonId == id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Version, a => a.Version + 1), ct);
        };

        var outcome = await host.CommitAsync(inspection.Token, confirmUnsigned: true);

        Assert.Equal((409, AddonInstallErrors.Busy), (outcome.Problem!.Status, outcome.Problem.Code));
        Assert.Equal("data 1.0.0", File.ReadAllText(Path.Combine(host.VersionFolder("1.0.0"), "lib", "data.txt")));
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Failed, before.ContentDigest), (row.Status, row.ContentDigest));
        Assert.Equal([inspection.Token], host.Staged());

        seam.OnBeforeSwitch = null;
        Assert.NotNull((await host.CommitAsync(inspection.Token, confirmUnsigned: true)).Value);
        Assert.Equal("repaired", File.ReadAllText(Path.Combine(host.VersionFolder("1.0.0"), "lib", "data.txt")));
        Assert.Empty(host.Staged());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_new_install_write_moves_the_folder_back_to_staging(DatabaseKind kind)
    {
        var seam = new TestInstallSeam();
        await using var host = await InstallHost.StartAsync(kind, postgres, s => s.AddSingleton<IAddonInstallSeam>(seam));
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));
        seam.OnBeforeSwitch = async (id, ct) =>
        {
            // A row of the same id appears, so the commit's insert fails on the unique id.
            await using var context = host.Db.CreateContexts().CreateDbContext();
            var now = DateTimeOffset.UtcNow;
            context.AddonStates.Add(new AddonState { AddonId = id, InstalledVersion = "0.1.0", Status = AddonStatus.Missing, CreatedAt = now, UpdatedAt = now });
            await context.SaveChangesAsync(ct);
        };

        await Assert.ThrowsAsync<DbUpdateException>(() => host.CommitAsync(inspection.Token, confirmUnsigned: true));

        Assert.False(Directory.Exists(Path.Combine(host.AddonsRoot, InstallHost.AddonId)));
        Assert.Equal([inspection.Token], host.Staged());
        Assert.True(File.Exists(Path.Combine(host.StagingRoot, inspection.Token, "content", "addon.json")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_install_stopped_between_extraction_and_switch_leaves_no_version_folder(DatabaseKind kind)
    {
        var seam = new TestInstallSeam { OnBeforeSwitch = (_, _) => throw new OperationCanceledException("The server stopped.") };
        await using var host = await InstallHost.StartAsync(kind, postgres, s => s.AddSingleton<IAddonInstallSeam>(seam));
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));

        await Assert.ThrowsAsync<OperationCanceledException>(() => host.CommitAsync(inspection.Token, confirmUnsigned: true));

        Assert.Null(await host.FindStateAsync());
        Assert.Equal([".staging", $".staging/{inspection.Token}"], host.Tree().Take(2));
        Assert.DoesNotContain(host.Tree(), p => p.StartsWith(InstallHost.AddonId, StringComparison.Ordinal));

        host.Installer.ExpireStaging();

        Assert.Equal([".staging"], host.Tree());
        Assert.Equal(AddonInstallErrors.InspectionNotFound, (await host.CommitAsync(inspection.Token, confirmUnsigned: true)).Problem!.Code);
    }
}
