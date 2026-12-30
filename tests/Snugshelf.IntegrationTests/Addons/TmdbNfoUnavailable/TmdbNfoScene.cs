using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>
/// One server with everything TMDB and NFO files leave behind: scanned movies and shows (with NFO file, with a path tag,
/// matched by nothing), a library numbered after the files with one show on <c>tmdb.aired</c>, states and plays, a wish, open
/// requests at Radarr and Sonarr, a recommendation and a Plex source. Built with both addons on; <see cref="RestartAsync"/>
/// switches them through the API and starts the server again. Injected clock, no file watcher.
/// </summary>
internal sealed class TmdbNfoScene : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly (string, string?) NoWatcher = ("Library:FileWatcher", "false");

    private TmdbNfoScene(ItemHost host, FakeWeb web, FakeArrHandler arr, PlexScenario plex, FakeTimeProvider clock)
    {
        (Host, Web, Arr, Plex, Clock) = (host, web, arr, plex, clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ItemHost Host { get; private set; }

    /// <summary>TMDB and its images.</summary>
    public FakeWeb Web { get; }

    public FakeArrHandler Arr { get; }

    public PlexScenario Plex { get; }

    public FakeTimeProvider Clock { get; }

    public Guid Movies { get; private set; }

    /// <summary>Default episode ordering.</summary>
    public Guid Shows { get; private set; }

    /// <summary>Episode ordering <c>file</c>, <see cref="Lantern"/> overrides it with <c>tmdb.aired</c>.</summary>
    public Guid Series { get; private set; }

    /// <summary>NFO file with a title and the id.</summary>
    public Guid Matrix { get; private set; }

    /// <summary>Path tag, everything from TMDB.</summary>
    public Guid Dune { get; private set; }

    /// <summary>NFO file with id, credits and added date.</summary>
    public Guid Heat { get; private set; }

    /// <summary>Only its NFO file knows it.</summary>
    public Guid Cabin { get; private set; }

    /// <summary>Known to nobody.</summary>
    public Guid HomeVideo { get; private set; }

    /// <summary>Neither NFO file nor path tag, matched by the TMDB search.</summary>
    public Guid Ronin { get; private set; }

    public Guid Harbor { get; private set; }

    public Guid HarborSeason { get; private set; }

    public Guid Arrival { get; private set; }

    public Guid Departure { get; private set; }

    public Guid Lantern { get; private set; }

    public Guid Spark { get; private set; }

    public Guid Quarry { get; private set; }

    /// <summary>User with access to every library, watched and rated titles, a wish, requests and a recommendation.</summary>
    public Guid Reader { get; private set; }

    public Guid Friend { get; private set; }

    public Guid PlexSource { get; private set; }

    /// <summary>Pending request of <see cref="Reader"/> for movie 550.</summary>
    public Guid PendingMovie { get; private set; }

    /// <summary>Pending request of <see cref="Reader"/> for season 2 of show 1500, which has not aired.</summary>
    public Guid PendingShow { get; private set; }

    /// <summary>Request for movie 551 that failed because Radarr was down.</summary>
    public Guid FailedMovie { get; private set; }

    /// <summary>Titles that top-level items of all three libraries stand for.</summary>
    public IReadOnlyList<Guid> Titles => [Matrix, Dune, Heat, Cabin, HomeVideo, Ronin, Harbor, Lantern, Quarry];

    public string MoviesRoot => Host.Folder("movies");

    public string MatrixNfoPath => Path.Combine(MoviesRoot, "The Matrix (1999)", "The Matrix (1999).nfo");

    public static async Task<TmdbNfoScene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var (web, arr, plex, clock) = (SceneSources.Tmdb(), new FakeArrHandler(), SceneSources.Plex(), new FakeTimeProvider(Start));
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await AddonFixtures.StartAsync(db, s => Services(s, web, arr, plex, clock), NoWatcher);
        var scene = new TmdbNfoScene(host, web, arr, plex, clock);
        try
        {
            await scene.AddLibrariesAsync();
            await scene.AddUserDataAsync();
            await scene.AddRequestsAsync();
            await scene.AddPlexAsync();
        }
        catch
        {
            await scene.DisposeAsync();
            throw;
        }
        return scene;
    }

    private static void Services(IServiceCollection services, FakeWeb web, FakeArrHandler arr, PlexScenario plex, FakeTimeProvider clock)
    {
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IMediaProbe>(new FakeProbe());
        FakeProviders.Use(services, web);
        services.AddHttpClient(ArrApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => arr);
        services.AddHttpClient(Snugshelf.Import.Plex.PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(plex.Server.CreateHandler);
        // The hosted loops never run on their own: a test calls the sync itself.
        services.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
        services.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
    }

    /// <summary><c>PUT /addons/{id}/enabled</c>; the addon goes or comes with the next start.</summary>
    public async Task SetEnabledAsync(string addonId, bool enabled)
    {
        using var response = await Host.SendAsync(HttpMethod.Put, $"/addons/{addonId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Switches the addons, stops the server, runs <paramref name="whileStopped"/> and starts it again. TMDB counts its
    /// calls from here (<see cref="TmdbCalls"/>).
    /// </summary>
    public async Task RestartAsync(bool tmdb, bool nfo, Action? whileStopped = null)
    {
        await SetEnabledAsync(AddonFixtures.TmdbId, tmdb);
        await SetEnabledAsync(AddonFixtures.NfoId, nfo);
        await Host.StopAsync();
        whileStopped?.Invoke();
        MarkCalls();
        Host = await AddonFixtures.StartAsync(Host.Db, s => Services(s, Web, Arr, Plex, Clock), NoWatcher);
        foreach (var (id, on) in new[] { (AddonFixtures.TmdbId, tmdb), (AddonFixtures.NfoId, nfo) })
        {
            var state = await AddonFixtures.StateAsync(Host.Db, id);
            Assert.Equal((id, on ? AddonStatus.Loaded : AddonStatus.Disabled, on), (id, state.Status, state.Enabled));
        }
    }

    private int _callsBefore;

    public void MarkCalls() => _callsBefore = Web.Requests.Count;

    /// <summary>The calls to TMDB since <see cref="MarkCalls"/> or the last <see cref="RestartAsync"/>.</summary>
    public IReadOnlyList<string> TmdbCalls => [.. Web.Requests.Skip(_callsBefore)];

    /// <summary>Refreshes a whole library and returns the counters of the job.</summary>
    public async Task<JsonElement> RefreshAsync(Guid libraryId)
    {
        var queued = await Host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(
            JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, libraryId, new MetadataRefreshJobParameters()), Ct);
        var job = await Host.WaitForJobAsync(queued.JobId);
        return JsonDocument.Parse(job.Result!).RootElement;
    }

    public async Task RefreshAllAsync()
    {
        foreach (var library in new[] { Movies, Shows, Series })
            await RefreshAsync(library);
    }

    /// <summary>
    /// Scans a library that has new files and waits for the refresh the scan asks for; returns the sum of
    /// <paramref name="counter"/> over the refresh jobs.
    /// </summary>
    public async Task<long> ScanAsync(Guid libraryId, string counter = MetadataRefreshJobHandler.ReactivatedResult)
    {
        var before = (await RefreshJobsAsync()).Select(j => j.Id).ToHashSet();
        await Host.Host.Services.GetRequiredService<LibraryScanner>().RunAsync(libraryId, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var asked = (await RefreshJobsAsync()).Where(j => !before.Contains(j.Id)).ToList();
            if (asked.Count > 0 && asked.All(j => j.State == JobState.Succeeded))
            {
                // The scan also queues trickplay, which writes to the media versions the tests compare.
                await Host.WaitForIdleAsync(JobKinds.Trickplay);
                return asked.Sum(j => JsonDocument.Parse(j.Result!).RootElement.GetProperty(counter).GetInt64());
            }
            Assert.True(DateTime.UtcNow < deadline, "The refresh after the scan did not finish.\n" + Host.Host.Messages);
            await Task.Delay(20, Ct);
        }
    }

    private async Task<List<Job>> RefreshJobsAsync()
    {
        await using var db = await Host.ContextAsync();
        return await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.MetadataRefresh).ToListAsync(Ct);
    }

    public Task<SceneRows> RowsAsync() => SceneRows.ReadAsync(Host);

    /// <summary>Stored item images without a file in the cache.</summary>
    public async Task<IReadOnlyList<string>> MissingImageFilesAsync()
    {
        var store = Host.Host.Services.GetRequiredService<ImageStore>();
        await using var db = await Host.ContextAsync();
        return [.. (await db.ItemImages.AsNoTracking().Select(i => i.Path).ToListAsync(Ct)).Where(p => !store.Exists(p))];
    }

    public async Task<JsonNode> JsonAsync(string url, Guid? userId = null) =>
        await Host.ReadAsync<JsonNode>(await Host.SendAsync(HttpMethod.Get, url, userId: userId));

    /// <summary>Status and <c>code</c> of a problem answer.</summary>
    public async Task<(HttpStatusCode Status, string Code)> ProblemAsync(HttpMethod method, string url, object? body = null, Guid? userId = null)
    {
        using var response = await Host.SendAsync(method, url, body, userId);
        Assert.False(response.IsSuccessStatusCode, $"{method} {url}: {response.StatusCode}");
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    /// <summary>The titles of the unmatched list of every library and the catalogue id of every title.</summary>
    public async Task<IReadOnlyList<string>> IdentityAsync()
    {
        var lines = new List<string>();
        foreach (var library in new[] { Movies, Shows, Series })
            lines.AddRange((await JsonAsync($"/libraries/{library}/unmatched"))["items"]!.AsArray().Select(i => $"unmatched {i!["id"]}"));
        foreach (var title in Titles)
            lines.Add($"{title} {(await JsonAsync($"/items/{title}"))["catalogueId"]}");
        return lines;
    }

    /// <summary>Runs the Plex source; <paramref name="watchlist"/> also takes over the watchlist.</summary>
    public async Task<ImportRunView> ImportAsync(bool watchlist)
    {
        var accepted = await Host.ReadAsync<JsonNode>(
            await Host.SendAsync(HttpMethod.Post, "/import/runs", new ImportRunCreate(PlexSource, DryRun: false, Watchlist: watchlist)), HttpStatusCode.Accepted);
        var jobId = (Guid)accepted["jobId"]!;
        await Host.WaitForJobAsync(jobId);
        var runs = await Host.ReadAsync<List<ImportRunView>>(await Host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={PlexSource}"));
        return await Host.ReadAsync<ImportRunView>(await Host.SendAsync(HttpMethod.Get, $"/import/runs/{runs.Single(r => r.JobId == jobId).Id}"));
    }

    /// <summary>What the import matched, by source key: status, item and how it was found.</summary>
    public async Task<IReadOnlyList<(string Source, ImportMatchStatus Status, Guid? Item, ImportMatchedBy By)>> MatchesAsync()
    {
        await using var db = await Host.ContextAsync();
        var rows = await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == PlexSource).OrderBy(s => s.SourceItemKey).ToListAsync(Ct);
        return [.. rows.Select(s => (s.SourceItemKey, s.Status, s.ItemId, s.MatchedBy))];
    }

    /// <summary>Forgets every match of the source, so the next run has to find the items again.</summary>
    public async Task ForgetMatchesAsync()
    {
        await using var db = await Host.ContextAsync();
        await db.ImportSourceItems.Where(s => s.ImportSourceId == PlexSource).ExecuteDeleteAsync(Ct);
    }

    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>A movie folder with its video and, if given, the NFO file beside it.</summary>
    public void WriteMovie(string name, string? nfo)
    {
        Write(MoviesRoot, $"{name}/{name}.mkv", "video " + name);
        if (nfo is not null)
            Write(MoviesRoot, $"{name}/{name}.nfo", nfo);
    }

    private async Task AddLibrariesAsync()
    {
        WriteMovie("The Matrix (1999)", SceneSources.MatrixNfo);
        WriteMovie("Dune (2021) {tmdb-438631}", null);
        WriteMovie("Heat (1995)", SceneSources.HeatNfo);
        WriteMovie("Cabin (2003)", SceneSources.CabinNfo);
        WriteMovie("Home Video (2001)", null);
        WriteMovie("Ronin (1998)", null);
        var (shows, series) = (Host.Folder("shows"), Host.Folder("series"));
        Write(shows, "Harbor/tvshow.nfo", SceneSources.HarborNfo);
        Write(shows, "Harbor/Season 01/Harbor S01E01.mkv", "e1");
        Write(shows, "Harbor/Season 01/Harbor S01E01.nfo", SceneSources.ArrivalNfo);
        Write(shows, "Harbor/Season 01/Harbor S01E02.mkv", "e2");
        Write(series, "Lantern/tvshow.nfo", SceneSources.LanternNfo);
        Write(series, "Lantern/Season 01/Lantern S01E01.mkv", "l1");
        Write(series, "Quarry/tvshow.nfo", SceneSources.QuarryNfo);
        Write(series, "Quarry/Season 01/Quarry S01E01.mkv", "q1");

        Movies = (await Host.CreateLibraryAsync("Movies", ItemHost.Movies, MoviesRoot)).Id;
        Shows = (await Host.CreateLibraryAsync("Shows", ItemHost.Shows, shows)).Id;
        Series = (await Host.CreateLibraryAsync("Series", ItemHost.Shows, series, new { episodeOrdering = "file" })).Id;
        foreach (var library in new[] { Movies, Shows, Series })
            await ScanAsync(library);

        await using (var db = await Host.ContextAsync())
        {
            var items = await db.Items.AsNoTracking().ToListAsync(Ct);
            Guid Top(string title) => items.Single(i => i.ParentId == null && i.Title == title).Id;
            (Matrix, Dune, Heat, Cabin, HomeVideo) = (Top("The Matrix NFO"), Top("Dune"), Top("Heat"), Top("Cabin"), Top("Home Video"));
            (Ronin, Harbor, Lantern, Quarry) = (Top("Ronin"), Top("Harbor NFO"), Top("Lantern"), Top("Quarry"));
            HarborSeason = items.Single(i => i.ParentId == Harbor).Id;
            Arrival = items.Single(i => i.ParentId == HarborSeason && i.IndexNumber == 1).Id;
            Departure = items.Single(i => i.ParentId == HarborSeason && i.IndexNumber == 2).Id;
            var lanternSeason = items.Single(i => i.ParentId == Lantern).Id;
            Spark = items.Single(i => i.ParentId == lanternSeason).Id;
        }
        using var patched = await Host.SendAsync(HttpMethod.Patch, $"/items/{Lantern}", new { episodeOrdering = "tmdb.aired" });
        Assert.True(patched.IsSuccessStatusCode, await patched.Content.ReadAsStringAsync(Ct));
        await Host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        await RefreshAllAsync();
    }

    private async Task AddUserDataAsync()
    {
        Reader = await BrowseSeed.UserAsync(Host, Movies, Shows, Series);
        Friend = await BrowseSeed.UserAsync(Host, Movies, Shows, Series);
        await using var db = await Host.ContextAsync();
        await db.Users.Where(u => u.Id == Reader).ExecuteUpdateAsync(u => u.SetProperty(x => x.CanRequest, true), Ct);
        foreach (var item in new[] { Matrix, Heat, Arrival, Spark })
        {
            db.UserItemStates.Add(new UserItemState
            {
                UserId = Reader, ItemId = item, Watched = true, PlayCount = 1, Rating = 80, Favorite = true, LastPlayedAt = Start.AddDays(-2), UpdatedAt = Start.AddDays(-2),
            });
            db.PlayEvents.Add(new PlayEvent { UserId = Reader, ItemId = item, PlayedAt = Start.AddDays(-2), Origin = PlayOrigin.Session });
        }
        // Harbor is watched for, and its second episode airs inside the open window of the air check.
        db.UserItemStates.Add(new UserItemState { UserId = Reader, ItemId = Harbor, WatchlistAddedAt = Start.AddDays(-30), UpdatedAt = Start.AddDays(-30) });
        await db.SaveChangesAsync(Ct);
        await db.ServerSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.EpisodeAirCheckedThrough, DateOnly.FromDateTime(Start.UtcDateTime).AddDays(-3)), Ct);
    }

    private async Task AddRequestsAsync()
    {
        await TargetAsync(ArrKind.Radarr, "radarr.test", "http://radarr.test", new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", searchOnAdd = true });
        await TargetAsync(ArrKind.Sonarr, "sonarr.test", "http://sonarr.test/base", new { name = "HD", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv", searchOnAdd = true });
        PendingMovie = (await RequestAsync(new { kind = "movie", catalogueId = "tmdb:550", is4K = false }, Reader, MediaRequestStatus.Pending)).Id;
        PendingShow = (await RequestAsync(new { kind = "show", catalogueId = "tmdb:1500", is4K = false, seasons = new[] { 2 } }, Reader, MediaRequestStatus.Pending)).Id;
        Arr.DownHosts["radarr.test"] = true;
        FailedMovie = (await RequestAsync(new { kind = "movie", catalogueId = "tmdb:551", is4K = false }, null, MediaRequestStatus.Failed)).Id;
        Arr.DownHosts.Clear();
        Arr.Log.Clear();

        using var wish = await Host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:550" }, Reader);
        Assert.True(wish.IsSuccessStatusCode, await wish.Content.ReadAsStringAsync(Ct));
        await RecommendAsync(new { kind = "movie", catalogueId = "tmdb:550", userIds = new[] { Reader } });
    }

    private async Task TargetAsync(ArrKind kind, string name, string url, object target)
    {
        Arr.Scenarios.GetOrAdd(name, _ => new FakeArrScenario("requests"));
        var created = await Host.ReadAsync<JsonNode>(await Host.SendAsync(HttpMethod.Post, "/integrations/arr",
            new { kind = kind.ToString().ToLowerInvariant(), name, baseUrl = url, apiKey = FakeArrHandler.ApiKey, pathMappings = Array.Empty<object>() }), HttpStatusCode.Created);
        var response = await Host.SendAsync(HttpMethod.Post, $"/integrations/arr/{created["instance"]!["id"]}/targets", target);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<RequestView> RequestAsync(object body, Guid? user, MediaRequestStatus expected)
    {
        var request = await Host.ReadAsync<RequestView>(await Host.SendAsync(HttpMethod.Post, "/requests", body, user));
        Assert.Equal(expected, request.Status);
        return request;
    }

    /// <summary>Recommends a title as the admin; every recipient must get it.</summary>
    public async Task RecommendAsync(object body)
    {
        var sent = await Host.ReadAsync<JsonNode>(await Host.SendAsync(HttpMethod.Post, "/recommendations", body));
        Assert.All(sent["results"]!.AsArray(), r => Assert.Null((string?)r!["code"]));
    }

    private async Task AddPlexAsync()
    {
        var source = await Host.ReadAsync<ImportSourceView>(await Host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(Snugshelf.Import.Plex.PlexSource.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken,
                Libraries: [new ImportSourceLibraryView("1", Movies), new ImportSourceLibraryView("2", Shows), new ImportSourceLibraryView("3", Series)])),
            HttpStatusCode.Created);
        PlexSource = source.Id;
        using var mapped = await Host.SendAsync(HttpMethod.Put, $"/import/sources/{PlexSource}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)Reader } } });
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
