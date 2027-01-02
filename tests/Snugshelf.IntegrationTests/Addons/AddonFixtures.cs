using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>One fixture addon: its build output folder, id and version (as its <c>addon.json</c> says).</summary>
internal sealed record AddonFixture(string Output, string Id, string Version)
{
    public static AddonFixture Full { get; } = new(AddonFixturePaths.Full, "org.example.full", "1.2.0");

    public static AddonFixture Throws { get; } = new(AddonFixturePaths.Throws, "org.example.throws", "1.0.0");

    public static AddonFixture Future { get; } = new(AddonFixturePaths.Future, "org.example.future", "1.0.0");

    public static AddonFixture Old { get; } = new(AddonFixturePaths.Old, "org.example.old", "1.0.0");

    public static AddonFixture New { get; } = new(AddonFixturePaths.New, "org.example.new", "2.0.0");

    public static AddonFixture Library { get; } = new(AddonFixturePaths.Library, "org.example.books", "1.0.0");
}

/// <summary>
/// Installs fixture addons into a test database's config folder the way the installation leaves them
/// (<c>/config/addons/&lt;id&gt;/&lt;version&gt;/</c> plus an <c>AddonState</c> row), writes manifest variants and starts a
/// host with test sign-in on it.
/// </summary>
internal static class AddonFixtures
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string AddonsRoot(TestDatabase db) => Path.Combine(db.Root, "config", "addons");

    public static string Folder(TestDatabase db, AddonFixture fixture) => Path.Combine(AddonsRoot(db), fixture.Id, fixture.Version);

    /// <summary>Copies the fixture's output with its subfolders (<c>translations/</c>) into its addon folder; returns the folder.</summary>
    public static string Copy(TestDatabase db, AddonFixture fixture)
    {
        var folder = Folder(db, fixture);
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.EnumerateFiles(fixture.Output, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(fixture.Output, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        return folder;
    }

    public const string ArrId = "snugshelf.arr";

    public const string NfoId = "snugshelf.nfo";

    public const string PlexId = "snugshelf.plex";

    public const string TmdbId = "snugshelf.tmdb";

    public const string VideoId = "snugshelf.video";

    public const string YouTubeId = "snugshelf.youtube";

    /// <summary>The library type of <see cref="YouTubeId"/>.</summary>
    public const string YouTubeType = "youtube";

    /// <summary>The first-party addons every test host loads first, in this order (<c>TestFirstPartyBundle.Default</c>).</summary>
    public static readonly IReadOnlyList<string> FirstPartyIds = [ArrId, NfoId, PlexId, TmdbId, VideoId, YouTubeId];

    /// <summary>Copies the fixture and writes its state row (enabled unless told otherwise).</summary>
    public static async Task InstallAsync(TestDatabase db, AddonFixture fixture, bool enabled = true, int storeSchemaVersion = 0,
        bool restorePending = false)
    {
        Copy(db, fixture);
        await AddStateAsync(db, fixture.Id, fixture.Version, enabled, storeSchemaVersion, restorePending);
    }

    public static async Task AddStateAsync(TestDatabase db, string addonId, string version, bool enabled = true, int storeSchemaVersion = 0,
        bool restorePending = false)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        context.AddonStates.Add(new AddonState
        {
            AddonId = addonId, InstalledVersion = version, Enabled = enabled, Status = AddonStatus.Loaded,
            StoreSchemaVersion = storeSchemaVersion, RestorePending = restorePending, UnsignedConfirmed = true, CreatedAt = now, UpdatedAt = now,
        });
        await context.SaveChangesAsync(Ct);
    }

    /// <summary>Rewrites the installed <c>addon.json</c> of <paramref name="fixture"/> through <paramref name="change"/>.</summary>
    public static void ChangeManifest(TestDatabase db, AddonFixture fixture, Action<JsonObject> change)
    {
        var path = Path.Combine(Folder(db, fixture), "addon.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        change(manifest);
        File.WriteAllText(path, manifest.ToJsonString());
        // The variant stands for a package installed this way: the next load computes its digest instead of
        // refusing the changed file.
        using var context = db.CreateContexts().CreateDbContext();
        context.AddonStates.Where(a => a.AddonId == fixture.Id).ExecuteUpdate(u => u.SetProperty(a => a.ContentDigest, (string?)null));
    }

    public static async Task<AddonState> StateAsync(TestDatabase db, string addonId)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        return await context.AddonStates.AsNoTracking().SingleAsync(a => a.AddonId == addonId, Ct);
    }

    /// <summary>A host with test sign-in and an admin row (<see cref="ItemHost.AdminId"/>); the start must succeed.</summary>
    public static async Task<ItemHost> StartAsync(TestDatabase db, Action<IServiceCollection>? services = null, params (string Key, string? Value)[] settings)
    {
        var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            services?.Invoke(s);
        }, Ct, settings);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        var running = new ItemHost(db, host);
        await using var context = await running.ContextAsync();
        if (!await context.Users.AnyAsync(u => u.Id == running.AdminId, Ct))
        {
            // A new AdminId per host: a restarted host on the same database needs a name of its own.
            var name = "admin-" + running.AdminId.ToString("N");
            context.Users.Add(new User { Id = running.AdminId, Name = name, NameKey = name, Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        return running;
    }

    /// <summary>Stops the host and keeps the database (<see cref="ItemHost.DisposeAsync"/> also disposes it).</summary>
    public static async Task StopAsync(this ItemHost host)
    {
        host.Client.Dispose();
        await host.Host.DisposeAsync();
    }

    /// <summary>A fresh database with <paramref name="fixtures"/> installed and a started host.</summary>
    public static async Task<ItemHost> StartWithAsync(DatabaseKind kind, PostgresFixture postgres, params AddonFixture[] fixtures)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        foreach (var fixture in fixtures)
            await InstallAsync(db, fixture);
        return await StartAsync(db);
    }

    /// <summary>A request to an endpoint of <paramref name="addonId"/> (<paramref name="path"/> relative to its prefix).</summary>
    public static Task<HttpResponseMessage> AddonAsync(this ItemHost host, HttpMethod method, string addonId, string path, object? body = null,
        Guid? userId = null) =>
        host.SendAsync(method, $"/addons/{addonId}/{path}", body, userId);

    public static Task<HttpResponseMessage> FullAsync(this ItemHost host, HttpMethod method, string path, object? body = null, Guid? userId = null) =>
        host.AddonAsync(method, AddonFixture.Full.Id, path, body, userId);

    /// <summary>The run counters of the Full fixture (<c>GET counters</c>).</summary>
    public static async Task<IReadOnlyDictionary<string, int>> CountersAsync(this ItemHost host) =>
        await host.ReadAsync<Dictionary<string, int>>(await host.FullAsync(HttpMethod.Get, "counters"));

    /// <summary>Waits until <paramref name="counter"/> of the Full fixture reaches <paramref name="expected"/>.</summary>
    public static async Task<int> WaitForCounterAsync(this ItemHost host, string counter, int expected)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var value = (await host.CountersAsync()).GetValueOrDefault(counter);
            if (value >= expected || DateTime.UtcNow > deadline)
                return value;
            await Task.Delay(20, Ct);
        }
    }

    public static async Task SwitchAsync(this ItemHost host, string name, bool on = true)
    {
        var response = await host.FullAsync(on ? HttpMethod.Put : HttpMethod.Delete, "switches/" + name);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Writes a global store row of the Full fixture before a start (switches that act during the start).</summary>
    public static async Task WriteGlobalAsync(TestDatabase db, string addonId, string key, string json)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        context.AddonData.Add(AddonData.Create(addonId, AddonDataScope.Global, key, json, now));
        await context.SaveChangesAsync(Ct);
    }

    public static async Task<List<AdminNotice>> NoticesAsync(this ItemHost host, string code)
    {
        await using var context = await host.ContextAsync();
        return await context.AdminNotices.AsNoTracking().Where(n => n.Code == code).ToListAsync(Ct);
    }

    public static JsonContent Json(object value) => JsonContent.Create(value);

    public static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value);
}
