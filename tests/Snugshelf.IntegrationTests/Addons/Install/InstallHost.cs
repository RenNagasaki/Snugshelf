using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.Install;

/// <summary>
/// A started host with the installer registered, a fake clock and a folder to build packages from. Packages are
/// synthetic: an <c>addon.json</c> and a placeholder entry assembly; the installer never loads the assembly. No first-party
/// bundle, so the addon folder, the rows and the audits are those of the installer alone.
/// </summary>
internal sealed class InstallHost : IAsyncDisposable
{
    public const string AddonId = "org.example.pkg";
    public const string EntryAssembly = "Example.Pkg.dll";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private int _sources;

    private InstallHost(ItemHost host, FakeTimeProvider clock)
    {
        Host = host;
        Clock = clock;
    }

    public ItemHost Host { get; }

    public FakeTimeProvider Clock { get; }

    public TestDatabase Db => Host.Db;

    public IAddonInstaller Installer => Host.Host.Services.GetRequiredService<IAddonInstaller>();

    public IJobLock Locks => Host.Host.Services.GetRequiredService<IJobLock>();

    public string AddonsRoot => AddonFixtures.AddonsRoot(Db);

    public string StagingRoot => Path.Combine(AddonsRoot, ".staging");

    public static async Task<InstallHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null,
        params (string Key, string? Value)[] settings)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.UseFirstPartyBundle(TestFirstPartyBundle.Empty);
            services?.Invoke(s);
            s.AddAddonInstall();
        }, settings);
        return new InstallHost(host, clock);
    }

    /// <summary>A new package source folder with a valid manifest, changed by <paramref name="change"/>.</summary>
    public string Source(string version = "1.0.0", Action<JsonObject>? change = null, string addonId = AddonId)
    {
        var folder = Path.Combine(Db.Root, "sources", (++_sources).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        var manifest = new JsonObject
        {
            ["id"] = addonId,
            ["version"] = version,
            ["contract"] = ">=1.0 <2",
            ["entry"] = new JsonObject { ["assembly"] = EntryAssembly, ["type"] = "Example.Pkg.PkgAddon" },
            ["publisher"] = "Example",
            ["license"] = "MIT",
            ["source"] = "https://example.org/pkg",
            ["names"] = new JsonObject { ["en"] = "Package", ["de"] = "Paket" },
            ["descriptions"] = new JsonObject { ["en"] = "A test package." },
            ["contributes"] = new JsonObject { ["libraryTypes"] = new JsonArray("casts") },
        };
        change?.Invoke(manifest);
        File.WriteAllText(Path.Combine(folder, "addon.json"), manifest.ToJsonString());
        File.WriteAllText(Path.Combine(folder, EntryAssembly), "placeholder " + version);
        File.WriteAllText(Path.Combine(folder, "lib", "data.txt"), "data " + version);
        return folder;
    }

    public static byte[] Package(string folder, TestPackageOptions? options = null) => TestPackages.Build(folder, options);

    public static string Sha256(byte[] package) => Convert.ToHexStringLower(SHA256.HashData(package));

    public Task<AddonOutcome<AddonInspection>> InspectAsync(byte[] package, AddonPackageSource source = AddonPackageSource.Url,
        string? sha256 = null, bool withHash = true) =>
        Installer.InspectAsync(new MemoryStream(package),
            new AddonInspectRequest(withHash ? sha256 ?? Sha256(package) : null, source, source == AddonPackageSource.Volume ? "pkg.snugaddon" : "https://example.org/pkg.snugaddon"), Ct);

    /// <summary>Inspects <paramref name="package"/> and expects an inspection.</summary>
    public async Task<AddonInspection> InspectedAsync(byte[] package, AddonPackageSource source = AddonPackageSource.Url)
    {
        var outcome = await InspectAsync(package, source, withHash: source != AddonPackageSource.Volume);
        Assert.True(outcome.Problem is null, outcome.Problem?.Code + ": " + outcome.Problem?.Message);
        return outcome.Value!;
    }

    public Task<AddonOutcome<AddonCommitted>> CommitAsync(string token, bool confirmUnsigned = false) =>
        Installer.CommitAsync(token, confirmUnsigned, Host.AdminId, Ct);

    /// <summary>Inspects and commits <paramref name="package"/>, expecting both to succeed.</summary>
    public async Task<AddonCommitted> InstallAsync(byte[] package, bool confirmUnsigned = true, AddonPackageSource source = AddonPackageSource.Url)
    {
        var inspection = await InspectedAsync(package, source);
        var outcome = await CommitAsync(inspection.Token, confirmUnsigned);
        Assert.True(outcome.Problem is null, outcome.Problem?.Code + ": " + outcome.Problem?.Message);
        return outcome.Value!;
    }

    public async Task TrustAsync(Ed25519PrivateKeyParameters key, string? name = "Example key")
    {
        var trusted = TestPackages.TrustedKey(key);
        await using var context = Db.CreateContexts().CreateDbContext();
        context.AddonPublisherKeys.Add(new AddonPublisherKey
        {
            Fingerprint = trusted.Fingerprint, PublicKey = trusted.PublicKey, Name = name, TrustedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync(Ct);
    }

    public async Task UntrustAsync(Ed25519PrivateKeyParameters key)
    {
        var fingerprint = TestPackages.TrustedKey(key).Fingerprint;
        await using var context = Db.CreateContexts().CreateDbContext();
        await context.AddonPublisherKeys.Where(k => k.Fingerprint == fingerprint).ExecuteDeleteAsync(Ct);
    }

    public Task<AddonState> StateAsync(string addonId = AddonId) => AddonFixtures.StateAsync(Db, addonId);

    public async Task<AddonState?> FindStateAsync(string addonId = AddonId)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return await context.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == addonId, Ct);
    }

    /// <summary>Changes the row of <paramref name="addonId"/> directly (seeding the states the installer meets).</summary>
    public async Task ChangeStateAsync(Action<AddonState> change, string addonId = AddonId)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var row = await context.AddonStates.SingleAsync(a => a.AddonId == addonId, Ct);
        change(row);
        await context.SaveChangesAsync(Ct);
    }

    public string VersionFolder(string version, string addonId = AddonId) => Path.Combine(AddonsRoot, addonId, version);

    /// <summary>Every file and folder below the addons folder, relative, with <c>/</c>, sorted.</summary>
    public IReadOnlyList<string> Tree()
    {
        if (!Directory.Exists(AddonsRoot))
            return [];
        return [.. Directory.EnumerateFileSystemEntries(AddonsRoot, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(AddonsRoot, p).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>The names of the entries in the staging folder.</summary>
    public IReadOnlyList<string> Staged() =>
        Directory.Exists(StagingRoot) ? [.. Directory.EnumerateFileSystemEntries(StagingRoot).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)] : [];

    public async Task<IReadOnlyList<SecurityAudit>> AuditsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => a.Kind.Value.StartsWith("Addon", StringComparison.Ordinal))];
    }

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();
}

/// <summary>Seam that runs <see cref="OnBeforeSwitch"/> between the checks and the folder switch of a commit.</summary>
internal sealed class TestInstallSeam : IAddonInstallSeam
{
    public Func<string, CancellationToken, Task>? OnBeforeSwitch { get; set; }

    public Task BeforeSwitchAsync(string addonId, CancellationToken cancellationToken) =>
        OnBeforeSwitch?.Invoke(addonId, cancellationToken) ?? Task.CompletedTask;
}
