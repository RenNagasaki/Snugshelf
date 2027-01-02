using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Integrations.Managers;
using Snugshelf.Integrations.Sync;
using Snugshelf.Scanning.Probing;
using IdleJob = Snugshelf.IntegrationTests.Cleanup.ArrDelete.NoJob;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// Starts on one database around the switch of the bundled <c>snugshelf.arr</c>: Radarr and Sonarr with path mappings to
/// a movie and a show library, answered by one <see cref="FakeArrHandler"/> over every start. <see cref="ArrOffSeed"/>
/// adds rules, candidates and requests. The syncs never run on their own, the file watcher is off.
/// </summary>
internal sealed class ArrOffScene : IAsyncDisposable
{
    public const string RadarrUrl = "http://radarr.test";
    public const string SonarrUrl = "http://sonarr.test/base";

    private readonly Action<IServiceCollection> _services;

    private NotLoaded? _off;

    private ArrOffScene(ItemHost host, FakeArrHandler arr, FakeTimeProvider clock, Action<IServiceCollection> services)
    {
        (Host, Arr, Clock, _services) = (host, arr, clock, services);
        (MovieFolder, ShowFolder) = (host.Folder("movies"), host.Folder("tv"));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ItemHost Host { get; private set; }

    public IServiceProvider Services => Host.Host.Services;

    public FakeArrHandler Arr { get; }

    public FakeArrScenario Scenario => Arr.Scenario!;

    public FakeTimeProvider Clock { get; }

    public string MovieFolder { get; }

    public string ShowFolder { get; }

    public ArrCreatedData Radarr { get; private set; } = null!;

    public ArrCreatedData Sonarr { get; private set; } = null!;

    public Guid Movies { get; private set; }

    public Guid Shows { get; private set; }

    /// <param name="kind">The database.</param>
    /// <param name="postgres">The Postgres server.</param>
    /// <param name="scans">Scan jobs scan; otherwise they do nothing, so only the cleanup may change a file.</param>
    /// <param name="fixtures">Fixture addons to install.</param>
    public static async Task<ArrOffScene> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool scans = false, params AddonFixture[] fixtures)
    {
        var arr = new FakeArrHandler { Scenario = new FakeArrScenario() };
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var tmdb = ArrOffSeed.Tmdb();
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        foreach (var fixture in fixtures)
            await AddonFixtures.InstallAsync(db, fixture);
        void Configure(IServiceCollection s)
        {
            s.AddSingleton<TimeProvider>(clock);
            s.UseArr(arr);
            FakeProviders.Use(s, tmdb);
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            if (!scans)
                s.AddSingleton<IJobHandler>(new IdleJob(JobKinds.Scan));
            s.AddSingleton<IJobHandler>(new IdleJob(JobKinds.MetadataRefresh));
            s.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
            s.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
            s.Configure<ManagerScanOptions>(o => (o.Debounce, o.MaxDelay) = (TimeSpan.FromDays(1), TimeSpan.FromDays(1)));
        }

        var scene = new ArrOffScene(await AddonFixtures.StartAsync(db, Configure, Settings), arr, clock, Configure);
        try
        {
            await scene.AssertStatusAsync(AddonStatus.Loaded);
            scene.Scenario.Mappings["/movies"] = scene.MovieFolder;
            scene.Scenario.Mappings["/tv"] = scene.ShowFolder;
            scene.Movies = (await scene.Host.CreateLibraryAsync("Movies", ItemHost.Movies, scene.MovieFolder)).Id;
            scene.Shows = (await scene.Host.CreateLibraryAsync("Shows", ItemHost.Shows, scene.ShowFolder)).Id;
            scene.Radarr = await scene.InstanceAsync("radarr", RadarrUrl, "/movies", scene.MovieFolder);
            scene.Sonarr = await scene.InstanceAsync("sonarr", SonarrUrl, "/tv", scene.ShowFolder);
            return scene;
        }
        catch
        {
            await scene.DisposeAsync();
            throw;
        }
    }

    /// <summary>February 29 at midnight: a clock moved on never makes a rule or the nightly chain due, whatever the time of day.</summary>
    public const string Never = "0 0 29 2 *";

    private static (string Key, string? Value)[] Settings => [("Library:FileWatcher", "false"), ("Jobs:NightlyCron", Never)];

    private async Task<ArrCreatedData> InstanceAsync(string app, string url, string from, string to) =>
        await Host.ReadAsync<ArrCreatedData>(await Host.SendAsync(HttpMethod.Post, "/integrations/arr",
            new { kind = app, name = app, baseUrl = url, apiKey = FakeArrHandler.ApiKey, pathMappings = new[] { new { from, to } } }), HttpStatusCode.Created);

    /// <summary><c>PUT /addons/snugshelf.arr/enabled</c> without a restart. From here on the *arr log holds only later calls.</summary>
    public async Task SetEnabledAsync(bool enabled)
    {
        using var response = await Host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixtures.ArrId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Arr.Log.Clear();
    }

    /// <summary>Stops the server and starts it with the addon not loaded for <paramref name="reason"/>; the resumed cleanup has ended.</summary>
    public async Task RestartOffAsync(NotLoaded reason)
    {
        if (reason == NotLoaded.Disabled)
            await SetEnabledAsync(false);
        await Host.StopAsync();
        if (reason == NotLoaded.Failed)
            await StoreSchemaAsync(1);
        Arr.Log.Clear();
        _off = reason;
        await StartAgainAsync(reason switch
        {
            NotLoaded.Disabled => AddonStatus.Disabled,
            NotLoaded.Failed => AddonStatus.Failed,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "The bundle always has the addon here."),
        });
    }

    /// <summary>Undoes what kept the addon out and starts the server again; the resumed cleanup has ended.</summary>
    public async Task RestartOnAsync()
    {
        if (_off == NotLoaded.Disabled)
            await SetEnabledAsync(true);
        await Host.StopAsync();
        if (_off == NotLoaded.Failed)
            await StoreSchemaAsync(0);
        await StartAgainAsync(AddonStatus.Loaded);
    }

    // A stored schema newer than the addon's refuses its load, as a package older than the data does.
    private async Task StoreSchemaAsync(int version)
    {
        await using var db = Host.Db.CreateContexts().CreateDbContext();
        (await db.AddonStates.SingleAsync(a => a.AddonId == AddonFixtures.ArrId, Ct)).StoreSchemaVersion = version;
        await db.SaveChangesAsync(Ct);
    }

    private async Task StartAgainAsync(AddonStatus expected)
    {
        Host = await AddonFixtures.StartAsync(Host.Db, _services, Settings);
        await AssertStatusAsync(expected);
        await Host.WaitForIdleAsync(JobKinds.CleanupRun);
    }

    private async Task AssertStatusAsync(AddonStatus expected) =>
        Assert.Equal(expected, (await AddonFixtures.StateAsync(Host.Db, AddonFixtures.ArrId)).Status);

    public async Task<JsonNode> GetAsync(string url, Guid? user = null) =>
        await Host.ReadAsync<JsonNode>(await Host.SendAsync(HttpMethod.Get, url, userId: user));

    /// <summary>Status and <c>code</c> of a refused request of the admin or <paramref name="user"/>.</summary>
    public async Task<(HttpStatusCode Status, string? Code)> RefusedAsync(HttpMethod method, string url, object? body = null, Guid? user = null)
    {
        using var response = await Host.SendAsync(method, url, body, user);
        return await ServiceFixtureHost.ProblemAsync(response);
    }

    /// <summary>A webhook call as Sonarr and Radarr send it.</summary>
    public async Task<(HttpStatusCode Status, string? Code)> HookAsync(ArrCreatedData instance, string secret, object? payload = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/arr/{instance.Instance.Id}")
        {
            Content = JsonContent.Create(payload ?? new { eventType = "Test" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("any:" + secret)));
        using var response = await Host.Client.SendAsync(request, Ct);
        return await ServiceFixtureHost.ProblemAsync(response);
    }

    /// <summary>Runs a rule by hand and waits for its job to succeed.</summary>
    public async Task RunRuleAsync(Guid rule)
    {
        var accepted = await Host.ReadAsync<JsonObject>(await Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule}/run"), HttpStatusCode.Accepted);
        await Host.WaitForJobAsync(accepted["jobId"]!.GetValue<Guid>());
    }

    /// <summary>Every column of the service, target, holding, duty and request rows, one line per row.</summary>
    public async Task<List<string>> RowsAsync()
    {
        await using var db = await Host.ContextAsync();
        return
        [
            .. Lines(await db.ExternalServices.AsNoTracking().ToListAsync(Ct)),
            .. Lines(await db.ExternalServiceTargets.AsNoTracking().ToListAsync(Ct)),
            .. Lines(await db.ExternalHoldings.AsNoTracking().ToListAsync(Ct)),
            .. (await db.ExternalHoldingCatalogueIds.AsNoTracking().ToListAsync(Ct)).Select(i => $"{i.HoldingId} {i.Provider}:{i.Key}").Order(StringComparer.Ordinal),
            .. Lines(await db.ExternalPendingActions.AsNoTracking().ToListAsync(Ct)),
            .. Lines(await db.MediaRequests.AsNoTracking().ToListAsync(Ct)),
        ];
    }

    private static IEnumerable<string> Lines<T>(IEnumerable<T> rows)
        where T : Entity => rows.OrderBy(r => r.Id).Select(r => $"{typeof(T).Name} {JsonSerializer.Serialize(r)}");

    /// <summary>Every file of both libraries with its content and time.</summary>
    public List<string> FilesOnDisk() =>
    [
        .. new[] { MovieFolder, ShowFolder }.SelectMany(f => Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal)
            .Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O} {File.ReadAllText(f)}"),
    ];

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
