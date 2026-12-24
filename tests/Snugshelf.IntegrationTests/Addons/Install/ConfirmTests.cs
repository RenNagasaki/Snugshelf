using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Install;

/// <summary><c>IAddonInstaller.ConfirmAsync</c> (work package scope items 3 and 8): what waits, what it clears, its lock (both providers).</summary>
public sealed class ConfirmTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<InstallHost> WaitingAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await InstallHost.StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()), AddonPackageSource.Volume);
        Assert.True((await host.Installer.CommitAsync(inspection.Token, false, null, Ct)).Value!.AwaitingConfirmation);
        return host;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirming_a_waiting_volume_install_lets_it_load_and_clears_its_notice(DatabaseKind kind)
    {
        await using var host = await WaitingAsync(kind, postgres);
        await using (var context = host.Db.CreateContexts().CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            context.AdminNotices.Add(new AdminNotice { Code = AddonErrors.AwaitingConfirmation, Scope = InstallHost.AddonId, Message = "waits", CreatedAt = now, LastSeenAt = now });
            context.AdminNotices.Add(new AdminNotice { Code = AddonErrors.AwaitingConfirmation, Scope = "org.example.other", Message = "waits", CreatedAt = now, LastSeenAt = now });
            await context.SaveChangesAsync(Ct);
        }

        var outcome = await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct);

        Assert.Equal(new AddonConfirmed(InstallHost.AddonId, "1.0.0", null, null), outcome.Value);
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Installed, true), (row.Status, row.UnsignedConfirmed));
        var audit = (await host.AuditsAsync()).Single(a => a.Kind == SecurityAuditKind.AddonUnsignedConfirmed);
        Assert.Equal((host.Host.AdminId, InstallHost.AddonId, "1.0.0"), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["addonId"], (string?)JsonNode.Parse(audit.Detail)!["version"]));
        await using var read = host.Db.CreateContexts().CreateDbContext();
        Assert.Equal(["org.example.other"], await read.AdminNotices.AsNoTracking().Select(n => n.Scope).ToListAsync(Ct));

        var again = await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct);
        Assert.Equal((409, AddonInstallErrors.NotAwaitingConfirmation), (again.Problem!.Status, again.Problem.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirming_a_row_whose_key_lost_trust_clears_the_key_and_audits_the_fingerprint(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        var key = TestPackages.Key(13);
        await host.TrustAsync(key);
        await host.InstallAsync(InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = key }));
        var fingerprint = TestPackages.TrustedKey(key).Fingerprint;
        await host.UntrustAsync(key);
        await host.ChangeStateAsync(r =>
        {
            r.Status = AddonStatus.AwaitingConfirmation;
            r.Reason = $"The key {fingerprint} is no longer trusted.";
        });

        var outcome = await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct);

        Assert.Equal(fingerprint, outcome.Value!.LostFingerprint);
        var row = await host.StateAsync();
        Assert.Equal(((string?)null, true, AddonStatus.Installed, (string?)null), (row.TrustedPublisherKey, row.UnsignedConfirmed, row.Status, row.Reason));
        var audit = (await host.AuditsAsync()).Single(a => a.Kind == SecurityAuditKind.AddonUnsignedConfirmed);
        Assert.Equal(fingerprint, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirming_a_waiting_pending_version_confirms_only_the_pending_version(DatabaseKind kind)
    {
        await using var host = await InstallHost.StartAsync(kind, postgres);
        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0")));
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source("2.0.0")), AddonPackageSource.Volume);
        await host.Installer.CommitAsync(inspection.Token, false, null, Ct);
        Assert.Equal(("2.0.0", false), ((await host.StateAsync()).PendingVersion, (await host.StateAsync()).PendingUnsignedConfirmed));

        var outcome = await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct);

        Assert.Equal(new AddonConfirmed(InstallHost.AddonId, null, "2.0.0", null), outcome.Value);
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Installed, "2.0.0", true), (row.Status, row.PendingVersion, row.PendingUnsignedConfirmed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirm_refuses_a_taken_lock_an_unknown_addon_and_an_addon_that_does_not_wait(DatabaseKind kind)
    {
        await using var host = await WaitingAsync(kind, postgres);

        await using (var held = await host.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(InstallHost.AddonId), Ct))
        {
            var busy = await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct);
            Assert.Equal((409, AddonInstallErrors.Busy), (busy.Problem!.Status, busy.Problem.Code));
            Assert.Equal(AddonStatus.AwaitingConfirmation, (await host.StateAsync()).Status);
        }
        var unknown = await host.Installer.ConfirmAsync("org.example.unknown", host.Host.AdminId, Ct);
        Assert.Equal((404, AddonErrors.NotFound), (unknown.Problem!.Status, unknown.Problem.Code));

        await host.InstallAsync(InstallHost.Package(host.Source("1.0.0", addonId: "org.example.signedless")));
        var notWaiting = await host.Installer.ConfirmAsync("org.example.signedless", host.Host.AdminId, Ct);
        Assert.Equal(AddonInstallErrors.NotAwaitingConfirmation, notWaiting.Problem!.Code);
    }
}
