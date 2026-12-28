using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Kinds;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// Starts on one database around the switch of the bundled <c>snugshelf.video</c>: seeded while the addon is loaded, then
/// switched through the API as an admin does, then started again. The file watcher is off.
/// </summary>
internal static class VideoSwitch
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (string Key, string? Value) NoWatcher = ("Library:FileWatcher", "false");

    /// <summary>A fresh database with <paramref name="fixtures"/> installed and a host with the video addon loaded.</summary>
    public static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null,
        params AddonFixture[] fixtures)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        foreach (var fixture in fixtures)
            await AddonFixtures.InstallAsync(db, fixture);
        var host = await AddonFixtures.StartAsync(db, services, NoWatcher);
        Assert.Equal((AddonStatus.Loaded, true), await StateAsync(db));
        return host;
    }

    /// <summary><c>PUT /addons/snugshelf.video/enabled</c>; counts for the library types at the next start.</summary>
    public static async Task SetVideoAsync(this ItemHost host, bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixtures.VideoId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Switches the addon, stops <paramref name="host"/> and starts on its database again.</summary>
    public static async Task<ItemHost> RestartWithVideoAsync(this ItemHost host, bool enabled, Action<IServiceCollection>? services = null)
    {
        await host.SetVideoAsync(enabled);
        await host.StopAsync();
        var next = await AddonFixtures.StartAsync(host.Db, services, NoWatcher);
        Assert.Equal((enabled ? AddonStatus.Loaded : AddonStatus.Disabled, enabled), await StateAsync(host.Db));
        return next;
    }

    /// <summary>Status and <c>code</c> of a problem answer.</summary>
    public static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(this ItemHost host, HttpMethod method, string url, object? body = null,
        Guid? userId = null)
    {
        using var response = await host.SendAsync(method, url, body, userId);
        Assert.False(response.IsSuccessStatusCode, $"{method} {url}: {response.StatusCode}");
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    public static async Task<JsonNode> JsonAsync(this ItemHost host, string url, Guid? userId = null) =>
        await host.ReadAsync<JsonNode>(await host.SendAsync(HttpMethod.Get, url, userId: userId));

    private static async Task<(AddonStatus, bool)> StateAsync(TestDatabase db)
    {
        var state = await AddonFixtures.StateAsync(db, AddonFixtures.VideoId);
        return (state.Status, state.Enabled);
    }
}

/// <summary>
/// A scanned library of each video type (movie "Heat", show "Dark" with one season and episode, clip "Ad") and the
/// library "Films" of the built-in test type <c>testfilms</c>, which stays available, with the film "Arrival". The reader
/// sees all four, watched the movie and rated the episode.
/// </summary>
internal sealed record VideoScene(Guid Movies, Guid Shows, Guid Clips, Guid Films, Guid Movie, Guid Show, Guid Season, Guid Episode, Guid Clip,
    Guid Film, Guid Reader)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public IReadOnlyList<Guid> VideoLibraries => [Movies, Shows, Clips];

    public IReadOnlyList<Guid> VideoItems => [Movie, Show, Season, Episode, Clip];

    /// <summary>The services of every start of a host with this scene: no network, a fake ffprobe, the test types.</summary>
    public static void Services(IServiceCollection services)
    {
        TestLibraryTypes.AddTo(services);
        FakeProviders.Use(services, new FakeWeb(), withTmdb: false);
        services.AddSingleton<IMediaProbe>(new FakeProbe());
    }

    public static async Task<(ItemHost Host, VideoScene Scene)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await VideoSwitch.StartAsync(kind, postgres, Services);
        var movies = await LibraryAsync(host, "Movies", VideoTypeNames.Movies, "Heat (1995)/Heat (1995).mkv");
        var shows = await LibraryAsync(host, "Shows", VideoTypeNames.Shows, "Dark/Season 01/Dark - S01E01.mkv");
        var clips = await LibraryAsync(host, "Clips", VideoTypeNames.Clips, "Ad.mkv");
        var films = await LibraryAsync(host, "Films", TestLibraryTypes.Films, "Arrival (2016)/Arrival (2016).mkv");
        await host.WaitForIdleAsync(JobKinds.Scan);
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        Dictionary<string, Guid> items;
        await using (var db = await host.ContextAsync())
            items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Kind.Value, i => i.Id, Ct);
        Assert.Equal(["clip", "episode", "film", "movie", "season", "show"], items.Keys.Order(StringComparer.Ordinal));
        var reader = await BrowseSeed.UserAsync(host, movies, shows, clips, films);
        await BrowseSeed.StateAsync(host, reader, items["movie"], watched: true);
        await BrowseSeed.StateAsync(host, reader, items["episode"], rating: 80);
        return (host, new VideoScene(movies, shows, clips, films, items["movie"], items["show"], items["season"], items["episode"], items["clip"],
            items["film"], reader));
    }

    /// <summary>Starts with the addon loaded, seeds, then disables it and starts again.</summary>
    public static async Task<(ItemHost Host, VideoScene Scene)> StartDisabledAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var (first, scene) = await StartAsync(kind, postgres);
        return (await first.RestartWithVideoAsync(false, Services), scene);
    }

    /// <summary>Every item id by library, and the reader's states.</summary>
    public static async Task<(List<(Guid Library, Guid Item, DateTimeOffset? RemovedAt)> Items, List<(Guid Item, bool Watched, int? Rating)> States)> StoredAsync(
        ItemHost host, Guid reader)
    {
        await using var db = await host.ContextAsync();
        var items = await db.Items.AsNoTracking().OrderBy(i => i.Id).ToListAsync(Ct);
        var states = await db.UserItemStates.AsNoTracking().Where(s => s.UserId == reader).OrderBy(s => s.ItemId).ToListAsync(Ct);
        return ([.. items.Select(i => (i.LibraryId, i.Id, i.RemovedAt))], [.. states.Select(s => (s.ItemId, s.Watched, s.Rating))]);
    }

    private static async Task<Guid> LibraryAsync(ItemHost host, string name, string type, string file)
    {
        var folder = host.Folder(type);
        var path = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "video", Ct);
        var library = await host.CreateLibraryAsync(name, type, folder);
        using var scan = await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/scan");
        Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
        return library.Id;
    }
}
