using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.VideoUpgrade;

/// <summary>
/// One database started by a row of images: each start gets a bundle with the real package of <c>snugshelf.video</c> in a
/// given version (or none) through <see cref="FirstPartyHost"/> and a clock that stands still, one hour after the start
/// before it, so no timer fires and a rewritten time shows in <see cref="DatabaseRows"/>.
/// </summary>
internal sealed class VideoUpgradeHost : IDisposable
{
    public const string VideoId = "snugshelf.video";
    public const string FileName = "snugshelf.video.snugaddon";

    private static readonly DateTimeOffset FirstStart = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private readonly FirstPartyHost _images;
    private readonly Dictionary<string, string> _bundles = new(StringComparer.Ordinal);
    private int _starts;

    private VideoUpgradeHost(FirstPartyHost images) => _images = images;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db => _images.Db;

    public string AddonFolder => Path.Combine(_images.AddonsRoot, VideoId);

    public static async Task<VideoUpgradeHost> CreateAsync(DatabaseKind kind, PostgresFixture postgres) =>
        new(await FirstPartyHost.CreateAsync(kind, postgres));

    /// <summary>
    /// A database an image without the addon has run on (its one-off start steps are done and no addon row exists), then
    /// filled with <see cref="OldVideoData"/>.
    /// </summary>
    public static async Task<(VideoUpgradeHost Host, OldVideoData Old)> CreateOldAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await CreateAsync(kind, postgres);
        await host.StartAsync(null, _ => Task.FromResult(0));
        return (host, await OldVideoData.SeedAsync(host.Db));
    }

    public Task<DatabaseRows> RowsAsync() => DatabaseRows.ReadAsync(Db);

    public Task<AddonState> StateAsync() => _images.StateAsync(VideoId);

    /// <summary>Starts the image that ships <paramref name="version"/> (null: no bundle), runs <paramref name="read"/> and stops it.</summary>
    public Task<T> StartAsync<T>(string? version, Func<ItemHost, Task<T>> read) =>
        _images.StartOnceAsync(version is null ? Path.Combine(Db.Root, "no-bundle") : Bundle(version), read, s =>
        {
            s.AddSingleton<TimeProvider>(new FakeTimeProvider(FirstStart.AddHours(_starts++)));
            s.AddSingleton<IChannelScheduleRequests>(new LiveTvApiRig.RecordingRequests());
        }, ("Library:FileWatcher", "false"));

    private string Bundle(string version)
    {
        if (!_bundles.TryGetValue(version, out var folder))
        {
            var output = BundledAddonPaths.All.Single(p => JsonNode.Parse(File.ReadAllText(Path.Combine(p, "addon.json")))!["id"]!.GetValue<string>() == VideoId);
            var package = TestPackages.Build(output, new TestPackageOptions { ManifestVersion = version, SigningKey = FirstPartyHost.BundleKey });
            _bundles[version] = folder = _images.Bundle(FirstPartyHost.BundleKey, (FileName, package));
        }
        return folder;
    }

    /// <summary>The addon audits in write order as <c>Kind install-kind previous->version</c>.</summary>
    public async Task<IReadOnlyList<string>> AuditsAsync() =>
        [.. (await _images.AuditsAsync()).Select(a =>
        {
            var detail = JsonNode.Parse(a.Detail)!;
            return $"{a.Kind.Value} {detail["kind"]} {detail["previousVersion"]}->{detail["version"]}";
        })];

    /// <summary>Every open notice as <c>code|scope|count</c>.</summary>
    public async Task<IReadOnlyList<string>> OpenNoticesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.AdminNotices.AsNoTracking().Where(n => n.AcknowledgedAt == null).ToListAsync(Ct))
            .Select(n => $"{n.Code}|{n.Scope}|{n.Count}").Order(StringComparer.Ordinal)];
    }

    /// <summary>The rules by name with <c>DryRun</c> and its reason.</summary>
    public async Task<IReadOnlyList<(string Name, bool DryRun, string? Reason)>> RulesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.CleanupRules.AsNoTracking().ToListAsync(Ct)).OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => (r.Name, r.DryRun, r.DryRunReason))];
    }

    /// <summary>The addon in <c>GET /addons</c> as <c>version status reason</c> and the types of <c>GET /library-types</c> as <c>name:addonId</c>.</summary>
    public static async Task<(string Addon, string Types)> LoadedAsync(ItemHost host)
    {
        var addons = await host.ReadAsync<JsonElement>(await host.SendAsync(HttpMethod.Get, "/addons"));
        var addon = addons.GetProperty("addons").EnumerateArray().Where(a => a.GetProperty("id").GetString() == VideoId)
            .Select(a => $"{a.GetProperty("version")} {a.GetProperty("status")} {a.GetProperty("reason")}".TrimEnd()).SingleOrDefault();
        var types = await host.ReadAsync<LibraryTypeList>(await host.SendAsync(HttpMethod.Get, "/library-types"));
        return (addon ?? "no row", string.Join(" ", types.Types.Select(t => $"{t.Name}:{t.AddonId}")));
    }

    /// <summary>The libraries <paramref name="userId"/> sees as <c>name type settings</c>, only available ones.</summary>
    public static async Task<IReadOnlyList<string>> VisibleLibrariesAsync(ItemHost host, Guid userId) =>
        [.. (await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries", userId: userId)))
            .Where(l => l.TypeAvailable).OrderBy(l => l.Name, StringComparer.Ordinal).Select(l => $"{l.Name} {l.Type} {l.Settings.ToJsonString()}")];

    public static async Task<HttpStatusCode> StatusAsync(ItemHost host, string path, Guid userId)
    {
        using var response = await host.SendAsync(HttpMethod.Get, path, userId: userId);
        return response.StatusCode;
    }

    public void Dispose() => Db.Dispose();
}
