using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Addons.Install;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Startup;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Startup;

/// <summary>
/// The start steps before the loader (work package scope item 8, both providers). Each "start" calls
/// <see cref="IAddonPreLoad.RunAsync"/> on a started host after the files are in place, the way the loader calls it
/// first, so the loader never sees the synthetic packages.
/// </summary>
public sealed class PreLoadTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<InstallHost> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        InstallHost.StartAsync(kind, postgres, s => s.AddAddonStartup());

    private static Task RunAsync(InstallHost host) => host.Host.Host.Services.GetRequiredService<IAddonPreLoad>().RunAsync(Ct);

    private static string PackagesRoot(InstallHost host) => Path.Combine(host.AddonsRoot, "packages");

    private static string Drop(InstallHost host, string name, byte[] content)
    {
        Directory.CreateDirectory(PackagesRoot(host));
        var path = Path.Combine(PackagesRoot(host), name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static async Task<IReadOnlyList<(string Code, string Scope, string Message, int Count)>> NoticesAsync(InstallHost host)
    {
        await using var context = host.Db.CreateContexts().CreateDbContext();
        var rows = await context.AdminNotices.AsNoTracking().Where(n => n.Code.StartsWith("addon.")).ToListAsync(Ct);
        return [.. rows.Select(n => (n.Code, n.Scope, n.Message, n.Count)).OrderBy(n => n.Code, StringComparer.Ordinal).ThenBy(n => n.Scope, StringComparer.Ordinal)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_signed_volume_package_is_installed_and_its_file_deleted(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var key = TestPackages.Key(41);
        await host.TrustAsync(key);
        var file = Drop(host, "pkg.snugaddon", InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = key }));

        await RunAsync(host);

        Assert.False(File.Exists(file));
        var row = await host.StateAsync();
        Assert.Equal(("1.0.0", AddonStatus.Installed, TestPackages.TrustedKey(key).Fingerprint, false, (Guid?)null),
            (row.InstalledVersion, row.Status, row.TrustedPublisherKey, row.UnsignedConfirmed, row.InstalledByUserId));
        Assert.True(File.Exists(Path.Combine(host.VersionFolder("1.0.0"), "addon.json")));
        Assert.Empty(host.Staged());
        Assert.Empty(await NoticesAsync(host));
        var audit = (await host.AuditsAsync()).Single();
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((SecurityAuditKind.AddonInstalled, (Guid?)null, "volume", "pkg.snugaddon", "signed"),
            (audit.Kind, audit.ActorId, (string?)detail["source"], (string?)detail["sourceLabel"], (string?)detail["trust"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_volume_package_waits_keeps_its_file_and_is_not_processed_again_until_confirmed(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var file = Drop(host, "pkg.snugaddon", InstallHost.Package(host.Source()));

        await RunAsync(host);

        Assert.True(File.Exists(file));
        var waiting = await host.StateAsync();
        Assert.Equal((AddonStatus.AwaitingConfirmation, false), (waiting.Status, waiting.UnsignedConfirmed));
        var notice = (AddonErrors.AwaitingConfirmation, InstallHost.AddonId,
            "Addon org.example.pkg 1.0.0 from the packages folder is unsigned and waits for a confirmation.", 1);
        Assert.Equal([notice], await NoticesAsync(host));

        await RunAsync(host);

        Assert.True(File.Exists(file));
        Assert.Equal(waiting.UpdatedAt, (await host.StateAsync()).UpdatedAt);
        Assert.Single(await host.AuditsAsync());
        Assert.Equal([notice], await NoticesAsync(host));
        Assert.Empty(host.Staged());

        Assert.Null((await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct)).Problem);
        await RunAsync(host);

        Assert.False(File.Exists(file));
        Assert.Equal((AddonStatus.Installed, true), ((await host.StateAsync()).Status, (await host.StateAsync()).UnsignedConfirmed));
        Assert.Empty(await NoticesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unsigned_newer_volume_package_waits_as_pending_version_and_goes_after_the_confirmation(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.InstallAsync(InstallHost.Package(host.Source()));
        var file = Drop(host, "update.snugaddon", InstallHost.Package(host.Source("1.1.0")));

        await RunAsync(host);
        await RunAsync(host);

        Assert.True(File.Exists(file));
        var row = await host.StateAsync();
        Assert.Equal(("1.0.0", "1.1.0", false), (row.InstalledVersion, row.PendingVersion, row.PendingUnsignedConfirmed));
        Assert.Equal([(AddonErrors.AwaitingConfirmation, InstallHost.AddonId,
            "Version 1.1.0 of addon org.example.pkg from the packages folder is unsigned and waits for a confirmation.", 1)], await NoticesAsync(host));
        Assert.Equal(1, (await host.AuditsAsync()).Count(a => a.Kind == SecurityAuditKind.AddonUpdated));

        Assert.Null((await host.Installer.ConfirmAsync(InstallHost.AddonId, host.Host.AdminId, Ct)).Problem);
        await RunAsync(host);

        Assert.False(File.Exists(file));
        Assert.Equal(["org.example.pkg/1.0.0", "org.example.pkg/1.1.0"], host.Tree().Where(p => p.Count(c => c == '/') == 1 && p.StartsWith(InstallHost.AddonId, StringComparison.Ordinal)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refused_file_is_kept_with_a_notice_until_it_is_gone(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var file = Drop(host, "bad.snugaddon", "no zip"u8.ToArray());
        var other = Drop(host, "readme.txt", "ignored"u8.ToArray());

        await RunAsync(host);
        await RunAsync(host);

        Assert.True(File.Exists(file));
        Assert.True(File.Exists(other));
        Assert.Equal([(AddonErrors.PackageRefused, "bad.snugaddon", "The package bad.snugaddon in the packages folder was refused: The package breaks the rule 'archive'.", 2)],
            await NoticesAsync(host));
        Assert.Empty(host.Staged());
        Assert.Null(await host.FindStateAsync());

        File.Delete(file);
        await RunAsync(host);

        Assert.Empty(await NoticesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refused_file_with_a_name_longer_than_the_notice_scope_gets_a_shortened_scope(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var name = new string('a', 230) + ".snugaddon";
        var file = Drop(host, name, "no zip"u8.ToArray());

        await RunAsync(host);

        var scope = Assert.Single(await NoticesAsync(host)).Scope;
        Assert.Equal((200, new string('a', 183) + "~"), (scope.Length, scope[..184]));
        Assert.Equal(AddonPreLoad.NoticeScope(name), scope);
        Assert.NotEqual(AddonPreLoad.NoticeScope(new string('a', 231) + ".snugaddon"), scope);

        File.Delete(file);
        await RunAsync(host);

        Assert.Empty(await NoticesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_staging_folder_is_emptied_and_open_inspections_expire(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var inspection = await host.InspectedAsync(InstallHost.Package(host.Source()));
        Directory.CreateDirectory(Path.Combine(host.StagingRoot, "left", "content"));
        File.WriteAllText(Path.Combine(host.StagingRoot, "left", "content", "addon.json"), "{}");
        File.WriteAllText(Path.Combine(host.StagingRoot, "loose.txt"), "x");

        await RunAsync(host);

        Assert.Empty(host.Staged());
        var commit = await host.CommitAsync(inspection.Token, confirmUnsigned: true);
        Assert.Equal((404, AddonInstallErrors.InspectionNotFound), (commit.Problem!.Status, commit.Problem.Code));
        Assert.Null(await host.FindStateAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_removal_deletes_the_folder_keeps_the_data_and_the_same_package_installs_again(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var key = TestPackages.Key(42);
        await host.TrustAsync(key);
        var package = InstallHost.Package(host.Source(), new TestPackageOptions { SigningKey = key });
        await host.InstallAsync(package);
        await host.InstallAsync(InstallHost.Package(host.Source("1.1.0"), new TestPackageOptions { SigningKey = key }));
        await using (var context = host.Db.CreateContexts().CreateDbContext())
        {
            context.AddonData.Add(new AddonData { AddonId = InstallHost.AddonId, Scope = AddonDataScope.Global, Key = "kept", Value = "\"yes\"", UpdatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        await host.ChangeStateAsync(r => r.RemovePending = true);

        await RunAsync(host);

        Assert.False(Directory.Exists(Path.Combine(host.AddonsRoot, InstallHost.AddonId)));
        var row = await host.StateAsync();
        Assert.Equal((AddonStatus.Missing, AddonPreLoad.RemovedReason, false, (string?)null, (string?)null, "1.0.0"),
            (row.Status, row.Reason, row.RemovePending, row.PendingVersion, row.PendingContentDigest, row.InstalledVersion));
        await using (var read = host.Db.CreateContexts().CreateDbContext())
            Assert.Equal([("kept", "\"yes\"")], (await read.AddonData.AsNoTracking().Where(d => d.AddonId == InstallHost.AddonId).ToListAsync(Ct)).Select(d => (d.Key, d.Value)));

        var file = Drop(host, "again.snugaddon", package);
        await RunAsync(host);

        Assert.False(File.Exists(file));
        var reinstalled = await host.StateAsync();
        Assert.Equal(("1.0.0", AddonStatus.Installed), (reinstalled.InstalledVersion, reinstalled.Status));
        Assert.True(File.Exists(Path.Combine(host.VersionFolder("1.0.0"), "addon.json")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Version_folders_that_are_neither_installed_nor_pending_are_deleted(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.InstallAsync(InstallHost.Package(host.Source()));
        await host.InstallAsync(InstallHost.Package(host.Source("1.1.0")));
        Directory.CreateDirectory(Path.Combine(host.VersionFolder("0.9.0"), "lib"));
        File.WriteAllText(Path.Combine(host.VersionFolder("0.9.0"), "lib", "old.txt"), "old");
        Directory.CreateDirectory(host.VersionFolder("1.0.0", "org.example.orphan"));

        await RunAsync(host);

        Assert.Equal(["org.example.orphan/1.0.0", "org.example.pkg/1.0.0", "org.example.pkg/1.1.0"],
            host.Tree().Where(p => p.Count(c => c == '/') == 1 && !p.StartsWith('.')));
    }
}
