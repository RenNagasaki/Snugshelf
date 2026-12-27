using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.FirstParty.FirstPartyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>
/// The "Separation" criterion at the start (work package scope items 4 and 5): the bundle key and the keys of
/// <c>AddonPublisherKeys</c> never stand in for each other, and <c>snugshelf.*</c> from the packages folder stays
/// refused. URL and repository installs are covered at the installer by
/// <c>Install/FirstPartyInstallTests.A_first_party_id_signed_by_the_bundle_key_is_refused_from_the_volume_a_url_and_a_repository</c>.
/// Both providers.
/// </summary>
public sealed class FirstPartySeparationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Copies <paramref name="source"/> as the installed version of <paramref name="addonId"/> with a row signed by <paramref name="fingerprint"/>.</summary>
    private static async Task SeedAsync(FirstPartyHost h, string source, string addonId, string fingerprint)
    {
        var folder = h.VersionFolder("1.0.0", addonId);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var digest = (await AddonContentDigest.FromFolderAsync(folder, Ct)).Digest;
        await using var context = h.Db.CreateContexts().CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        context.AddonStates.Add(new AddonState
        {
            AddonId = addonId, InstalledVersion = "1.0.0", Enabled = true, Status = AddonStatus.Loaded, ContentDigest = digest,
            TrustedPublisherKey = fingerprint, CreatedAt = now, UpdatedAt = now,
        });
        await context.SaveChangesAsync(Ct);
    }

    private static async Task TrustAsync(FirstPartyHost h, PublisherKey key)
    {
        await using var context = h.Db.CreateContexts().CreateDbContext();
        context.AddonPublisherKeys.Add(new AddonPublisherKey { Fingerprint = key.Fingerprint, PublicKey = key.PublicKey, Name = "Publisher", TrustedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_package_signed_by_the_bundle_key_is_refused_from_the_packages_folder(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var packages = Path.Combine(h.AddonsRoot, "packages");
        Directory.CreateDirectory(packages);
        File.WriteAllBytes(Path.Combine(packages, "fixture.snugaddon"), h.Package());

        await using var host = await h.StartAsync(h.Bundle(BundleKey));

        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.PackageRefused));
        Assert.Equal("fixture.snugaddon", notice.Scope);
        Assert.Contains($"The id '{Id}' uses the prefix 'snugshelf.', which is reserved for first-party addons.", notice.Message, StringComparison.Ordinal);
        await using var context = await host.ContextAsync();
        Assert.Empty(await context.AddonStates.ToListAsync(Ct));
        Assert.Null(await PingAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_trusted_publisher_key_does_not_make_a_first_party_row_load(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        var publisher = TestPackages.Key(63);
        await TrustAsync(h, TestPackages.TrustedKey(publisher));
        var source = h.Source();
        await SeedAsync(h, source, Id, TestPackages.TrustedKey(publisher).Fingerprint);
        var bundled = TestPackages.Build(source, new TestPackageOptions { SigningKey = BundleKey });

        // Without the start step the row reaches the loader as stored; the step would re-sign it with the bundle key.
        await using var host = await h.StartAsync(h.Bundle(bundled), s => s.Replace(ServiceDescriptor.Singleton<IAddonPreLoad, NoAddonPreLoad>()));

        Assert.Equal((new Listed("1.0.0", "failed", null, false, $"Version 1.0.0 is not the bundled package {FileName} of this image."), (string?)null),
            (await ListedAsync(host), await PingAsync(host)));
        Assert.Equal((await DigestAsync(bundled), TestPackages.TrustedKey(publisher).Fingerprint),
            ((await h.StateAsync()).ContentDigest, (await h.StateAsync()).TrustedPublisherKey));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_bundle_key_does_not_make_a_third_party_row_load(DatabaseKind kind)
    {
        const string thirdParty = "org.example.firstparty";
        var h = await CreateAsync(kind, postgres);
        await SeedAsync(h, h.Source(id: thirdParty), thirdParty, BundleFingerprint);

        await using var host = await h.StartAsync(h.Bundle(BundleKey));

        var row = await h.StateAsync(thirdParty);
        Assert.Equal((AddonStatus.AwaitingConfirmation, $"The key {BundleFingerprint} that signed this version is no longer trusted; confirm the addon as unsigned or trust the key again."),
            (row.Status, row.Reason));
        using var response = await host.AddonAsync(HttpMethod.Get, thirdParty, "ping");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }
}
