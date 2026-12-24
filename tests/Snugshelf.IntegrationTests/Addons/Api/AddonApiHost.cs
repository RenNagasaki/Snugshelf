using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Downloads;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// An <see cref="AuthHost"/> with the addon admin API, a signed-in admin <c>root</c> and a user <c>bob</c>, a fake address
/// check (<c>repo.example.org</c> and <c>dl.example.org</c> on private addresses) and a fake primary handler serving
/// packages and indexes by URL. Packages are built from source folders with <see cref="TestPackages"/>.
/// </summary>
internal sealed class AddonApiHost : IAsyncDisposable
{
    public const string Password = "correct horse";
    public const string Base = "/api/v1/addons";
    public const string AddonId = "org.example.pkg";
    public const string IndexUrl = "https://repo.example.org/index.json";
    public const string PackageUrl = "https://dl.example.org/pkg.snugaddon";

    private int _sources;

    private AddonApiHost(AuthHost host, FakeAddonWeb web, User root, string adminToken, string userToken)
    {
        Host = host;
        Web = web;
        Root = root;
        AdminToken = adminToken;
        UserToken = userToken;
    }

    public AuthHost Host { get; }

    public FakeAddonWeb Web { get; }

    public User Root { get; }

    public string AdminToken { get; }

    public string UserToken { get; }

    public TestDatabase Db => Host.Database;

    public string AddonsRoot => AddonFixtures.AddonsRoot(Db);

    public IJobLock Locks => Host.Service<IJobLock>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<AddonApiHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? extra = null,
        params (string Key, string? Value)[] settings)
    {
        var web = new FakeAddonWeb();
        var addresses = new FakeAddressCheck().Map("repo.example.org", "192.168.1.10").Map("dl.example.org", "192.168.1.20");
        var host = await AuthHost.StartAsync(kind, postgres, Ct, s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IAddonAddressCheck>(addresses));
            s.AddHttpClient(AddonDownloader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => web);
            extra?.Invoke(s);
        }, settings);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var adminToken = (await host.LoginAsync("root", Password, Ct)).AccessToken;
        var userToken = (await host.LoginAsync("bob", Password, Ct)).AccessToken;
        return new AddonApiHost(host, web, root, adminToken, userToken);
    }

    /// <summary>Replaces the handler of <paramref name="handler"/>'s kind with it (a gate that keeps the job running).</summary>
    public static void ReplaceHandler(IServiceCollection services, IJobHandler handler)
    {
        var replaced = handler.Kind switch
        {
            JobKinds.AddonUpdateCheck => typeof(AddonUpdateCheckJob),
            JobKinds.AddonDeleteData => typeof(AddonDeleteDataJob),
            _ => throw new ArgumentOutOfRangeException(nameof(handler), handler.Kind, "No test replacement for this kind."),
        };
        services.Remove(services.Single(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == replaced));
        services.AddSingleton(handler);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? token = null) =>
        Host.SendAsync(HttpMethod.Get, Base + path, token ?? AdminToken, Ct);

    public Task<HttpResponseMessage> DeleteAsync(string path, string? token = null) =>
        Host.SendAsync(HttpMethod.Delete, Base + path, token ?? AdminToken, Ct);

    public Task<HttpResponseMessage> PostAsync(string path, object body, string? token = null) =>
        Host.SendJsonAsync(HttpMethod.Post, Base + path, token ?? AdminToken, body, Ct);

    public Task<HttpResponseMessage> PutAsync(string path, object body, string? token = null) =>
        Host.SendJsonAsync(HttpMethod.Put, Base + path, token ?? AdminToken, body, Ct);

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.Clone();
    }

    public static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, await AuthHost.CodeAsync(response, Ct));

    /// <summary>The addon of <paramref name="addonId"/> in <c>GET /addons</c> and the overall <c>restartPending</c>.</summary>
    public async Task<(JsonElement Addon, bool RestartPending)> ListedAsync(string addonId = AddonId)
    {
        using var response = await GetAsync("");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var addon = body.GetProperty("addons").EnumerateArray().Single(a => a.GetProperty("id").GetString() == addonId);
        return (addon, body.GetProperty("restartPending").GetBoolean());
    }

    /// <summary>A new package source folder with a synthetic manifest (the installer never loads the placeholder assembly).</summary>
    public string Source(string version = "1.0.0", string addonId = AddonId, Action<JsonObject>? change = null)
    {
        var folder = NewSourceFolder();
        var manifest = new JsonObject
        {
            ["id"] = addonId,
            ["version"] = version,
            ["contract"] = ">=1.0 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Example.Pkg.dll", ["type"] = "Example.Pkg.PkgAddon" },
            ["publisher"] = "Example",
            ["license"] = "MIT",
            ["source"] = "https://example.org/pkg",
            ["names"] = new JsonObject { ["en"] = "Package", ["de"] = "Paket" },
            ["descriptions"] = new JsonObject { ["en"] = "A test package." },
            ["contributes"] = new JsonObject { ["libraryTypes"] = new JsonArray("casts") },
        };
        change?.Invoke(manifest);
        File.WriteAllText(Path.Combine(folder, "addon.json"), manifest.ToJsonString());
        File.WriteAllText(Path.Combine(folder, "Example.Pkg.dll"), "placeholder " + version);
        return folder;
    }

    /// <summary>A copy of the Full fixture's build output as <paramref name="version"/>: a package that really loads.</summary>
    public string FullSource(string version)
    {
        var folder = NewSourceFolder();
        foreach (var file in Directory.EnumerateFiles(AddonFixture.Full.Output, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(AddonFixture.Full.Output, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var path = Path.Combine(folder, "addon.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        manifest["version"] = version;
        File.WriteAllText(path, manifest.ToJsonString());
        return folder;
    }

    private string NewSourceFolder()
    {
        var folder = Path.Combine(Db.Root, "sources", (++_sources).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static byte[] Package(string folder, TestPackageOptions? options = null) => TestPackages.Build(folder, options);

    public static string Sha256(byte[] package) => Convert.ToHexStringLower(SHA256.HashData(package));

    /// <summary>Serves <paramref name="package"/> at <paramref name="url"/> and returns the URL form of the inspect body.</summary>
    public object ServeUrl(byte[] package, string url = PackageUrl)
    {
        Web.Serve(url, package);
        return new { url, sha256 = Sha256(package) };
    }

    /// <summary>Inspects <paramref name="package"/> through the URL form and expects 200; returns the token.</summary>
    public async Task<string> InspectAsync(byte[] package, string url = PackageUrl)
    {
        using var response = await PostAsync("/install/inspect", ServeUrl(package, url));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("token").GetString()!;
    }

    /// <summary>Inspects and installs <paramref name="package"/> (unsigned confirmed) through the API.</summary>
    public async Task<JsonElement> InstallAsync(byte[] package, string url = PackageUrl)
    {
        var token = await InspectAsync(package, url);
        using var response = await PostAsync("/install", new { token, confirmUnsigned = true, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>Serves an index at <see cref="IndexUrl"/> listing <paramref name="package"/> as <paramref name="addonId"/> <paramref name="version"/>.</summary>
    public string ServeIndex(byte[] package, string version, string addonId = AddonId, string? sha256 = null, string name = "Example addons")
    {
        var url = $"https://repo.example.org/pkg/{addonId}-{version}.snugaddon";
        Web.Serve(url, package);
        var index = new
        {
            name,
            publisherKeys = Array.Empty<object>(),
            addons = new[] { new { id = addonId, version, contract = ">=1.0 <2", url, sha256 = sha256 ?? Sha256(package), size = package.Length } },
        };
        Web.Serve(IndexUrl, JsonSerializer.SerializeToUtf8Bytes(index));
        return url;
    }

    public async Task<Guid> AddRepositoryAsync()
    {
        await using var db = await Host.DbAsync(Ct);
        var row = new AddonRepository { Url = IndexUrl, Name = "Example addons", CreatedAt = Host.Clock.GetUtcNow() };
        db.AddonRepositories.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    public async Task TrustAsync(Ed25519PrivateKeyParameters key, string name = "Example key")
    {
        var trusted = TestPackages.TrustedKey(key);
        await using var db = await Host.DbAsync(Ct);
        db.AddonPublisherKeys.Add(new AddonPublisherKey
        {
            Fingerprint = trusted.Fingerprint, PublicKey = trusted.PublicKey, Name = name, TrustedAt = Host.Clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Writes an <c>AddonState</c> row directly, changed by <paramref name="change"/>.</summary>
    public async Task<AddonState> AddStateAsync(string addonId = AddonId, AddonStatus status = AddonStatus.Loaded, Action<AddonState>? change = null)
    {
        var now = Host.Clock.GetUtcNow();
        var row = new AddonState
        {
            AddonId = addonId, InstalledVersion = "1.0.0", Enabled = true, Status = status, UnsignedConfirmed = true, CreatedAt = now, UpdatedAt = now,
        };
        change?.Invoke(row);
        await using var db = await Host.DbAsync(Ct);
        db.AddonStates.Add(row);
        await db.SaveChangesAsync(Ct);
        return row;
    }

    public async Task<AddonState?> StateAsync(string addonId = AddonId)
    {
        await using var db = await Host.DbAsync(Ct);
        return await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == addonId, Ct);
    }

    public async Task ChangeStateAsync(Action<AddonState> change, string addonId = AddonId)
    {
        await using var db = await Host.DbAsync(Ct);
        var row = await db.AddonStates.SingleAsync(a => a.AddonId == addonId, Ct);
        change(row);
        await db.SaveChangesAsync(Ct);
    }

    public async Task<List<SecurityAudit>> AuditsAsync(SecurityAuditKind kind)
    {
        await using var db = await Host.DbAsync(Ct);
        return (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => a.Kind == kind).ToList();
    }

    public async Task<Job> JobAsync(Guid id)
    {
        await using var db = await Host.DbAsync(Ct);
        return await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
    }

    /// <summary>The version of <paramref name="addonId"/> the registry loaded at this start, null when not loaded.</summary>
    public string? LoadedVersion(string addonId) =>
        Host.Service<AddonRegistry>().Addons.SingleOrDefault(a => a.Id == addonId)?.Manifest.Version;

    public string VersionFolder(string addonId, string version) => Path.Combine(AddonsRoot, addonId, version);

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>A job handler that keeps its job running until <see cref="Release"/> completes.</summary>
internal sealed class GateJobHandler(string kind) : IJobHandler
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Kind => kind;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        Started.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
    }
}
