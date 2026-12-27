using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>
/// One database and the bundles of its starts: each bundle is a folder with <c>first-party-key.pub</c> and packages of
/// the FirstParty fixture (<c>snugshelf.fixture</c>) built by <see cref="TestPackages"/>, read by the real
/// <see cref="FirstPartyBundle"/> that replaces the host's (a new instance per start, as each start reads its image).
/// </summary>
internal sealed class FirstPartyHost
{
    public const string Id = "snugshelf.fixture";
    public const string FileName = "fixture.snugaddon";

    /// <summary>The fixture's <c>FirstPartyAddon.FailMarker</c>: its <c>Configure</c> throws while this file is in the folder.</summary>
    public const string FailMarker = "fail-configure";

    public static readonly Ed25519PrivateKeyParameters BundleKey = TestPackages.Key(61);
    public static readonly Ed25519PrivateKeyParameters SecondKey = TestPackages.Key(62);
    public static readonly string BundleFingerprint = TestPackages.TrustedKey(BundleKey).Fingerprint;
    public static readonly string SecondFingerprint = TestPackages.TrustedKey(SecondKey).Fingerprint;

    private int _folders;

    private FirstPartyHost(TestDatabase db) => Db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    public string AddonsRoot => AddonFixtures.AddonsRoot(Db);

    public static async Task<FirstPartyHost> CreateAsync(DatabaseKind kind, PostgresFixture postgres) =>
        new(await TestDatabase.CreateAsync(kind, postgres, Ct));

    /// <summary>
    /// The fixture's output as version <paramref name="version"/> with <paramref name="storeSchemaVersion"/>, a
    /// <c>marker.txt</c> when <paramref name="marker"/> is set and the file <c>fail-configure</c> when asked.
    /// </summary>
    public string Source(string version = "1.0.0", int storeSchemaVersion = 1, string? marker = null, bool failConfigure = false, string id = Id)
    {
        var folder = NewFolder("sources");
        foreach (var file in Directory.EnumerateFiles(AddonFixturePaths.FirstParty, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(AddonFixturePaths.FirstParty, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var manifestPath = Path.Combine(folder, "addon.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["id"] = id;
        manifest["version"] = version;
        manifest["storeSchemaVersion"] = storeSchemaVersion;
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        if (marker is not null)
            File.WriteAllText(Path.Combine(folder, "marker.txt"), marker);
        if (failConfigure)
            File.WriteAllText(Path.Combine(folder, FailMarker), "fail");
        return folder;
    }

    /// <summary>A package of <see cref="Source"/> signed by <paramref name="key"/> (default the bundle key).</summary>
    public byte[] Package(string version = "1.0.0", int storeSchemaVersion = 1, string? marker = null, bool failConfigure = false,
        Ed25519PrivateKeyParameters? key = null, string id = Id) =>
        TestPackages.Build(Source(version, storeSchemaVersion, marker, failConfigure, id), new TestPackageOptions { SigningKey = key ?? BundleKey });

    public static async Task<string> DigestAsync(byte[] package) => (await AddonContentDigest.FromZipAsync(new MemoryStream(package), Ct)).Digest;

    /// <summary>A bundle folder with the public half of <paramref name="key"/> and <paramref name="packages"/> by file name.</summary>
    public string Bundle(Ed25519PrivateKeyParameters key, params (string FileName, byte[] Content)[] packages)
    {
        var folder = NewFolder("bundles");
        File.WriteAllText(Path.Combine(folder, FirstPartyBundle.KeyFile), TestPackages.PublicKey(key));
        foreach (var (fileName, content) in packages)
            File.WriteAllBytes(Path.Combine(folder, fileName), content);
        return folder;
    }

    /// <summary>A bundle signed by the bundle key with one package <see cref="FileName"/>.</summary>
    public string Bundle(byte[] package) => Bundle(BundleKey, (FileName, package));

    /// <summary>Starts a host whose first-party bundle is the folder <paramref name="bundle"/>.</summary>
    public Task<ItemHost> StartAsync(string bundle, Action<IServiceCollection>? services = null, params (string Key, string? Value)[] settings) =>
        AddonFixtures.StartAsync(Db, s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IFirstPartyBundle>(sp => new FirstPartyBundle(bundle, sp.GetRequiredService<ILogger<FirstPartyBundle>>())));
            services?.Invoke(s);
        }, settings);

    /// <summary>Starts with <paramref name="bundle"/>, runs <paramref name="read"/> on the started host and stops it.</summary>
    public async Task<T> StartOnceAsync<T>(string bundle, Func<ItemHost, Task<T>> read, Action<IServiceCollection>? services = null,
        params (string Key, string? Value)[] settings)
    {
        var host = await StartAsync(bundle, services, settings);
        try
        {
            return await read(host);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    /// <summary>Starts with <paramref name="bundle"/> and stops again.</summary>
    public Task StartOnceAsync(string bundle, Action<IServiceCollection>? services = null) =>
        StartOnceAsync(bundle, _ => Task.FromResult(0), services);

    /// <summary><c>version</c>, <c>status</c>, <c>pendingVersion</c> and <c>pendingAwaitingConfirmation</c> of the fixture in <c>GET /addons</c>.</summary>
    public static async Task<Listed> ListedAsync(ItemHost host)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/addons");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var addon = document.RootElement.GetProperty("addons").EnumerateArray().Single(a => a.GetProperty("id").GetString() == Id);
        return new Listed(addon.GetProperty("version").GetString(), addon.GetProperty("status").GetString(), addon.GetProperty("pendingVersion").GetString(),
            addon.GetProperty("pendingAwaitingConfirmation").GetBoolean(), addon.GetProperty("reason").GetString());
    }

    /// <summary>The version the loaded fixture answers on <c>GET ping</c>; null when the addon is not loaded (404).</summary>
    public static async Task<string?> PingAsync(ItemHost host)
    {
        using var response = await host.AddonAsync(HttpMethod.Get, Id, "ping");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.GetProperty("version").GetString();
    }

    public Task<AddonState> StateAsync(string addonId = Id) => AddonFixtures.StateAsync(Db, addonId);

    public async Task ChangeStateAsync(Action<AddonState> change, string addonId = Id)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var row = await context.AddonStates.SingleAsync(a => a.AddonId == addonId, Ct);
        change(row);
        await context.SaveChangesAsync(Ct);
    }

    /// <summary>The addon audit rows in write order.</summary>
    public async Task<IReadOnlyList<SecurityAudit>> AuditsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.SecurityAudits.AsNoTracking().ToListAsync(Ct))
            .Where(a => a.Kind.Value.StartsWith("Addon", StringComparison.Ordinal)).OrderBy(a => a.At).ThenBy(a => a.Id)];
    }

    public async Task<IReadOnlyList<AdminNotice>> NoticesAsync(string code)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.AdminNotices.AsNoTracking().Where(n => n.Code == code).ToListAsync(Ct)).OrderBy(n => n.Scope, StringComparer.Ordinal)];
    }

    public async Task AcknowledgeAsync(string code)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        await context.AdminNotices.Where(n => n.Code == code)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.AcknowledgedAt, DateTimeOffset.UtcNow), Ct);
    }

    public string VersionFolder(string version, string addonId = Id) => Path.Combine(AddonsRoot, addonId, version);

    private string NewFolder(string kind)
    {
        var folder = Path.Combine(Db.Root, "first-party-" + kind, (++_folders).ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        return folder;
    }
}

internal sealed record Listed(string? Version, string? Status, string? PendingVersion, bool PendingAwaitingConfirmation, string? Reason);
