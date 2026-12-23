using Snugshelf.Core.Catalogue;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Registries;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// A host with the real request service, sender, sync, TMDB titles, availability check and watchlist writer (D146), with
/// <see cref="FakeArrHandler"/> as Sonarr/Radarr, <see cref="FakeWeb"/> as TMDB and an injected clock (2026-12-07 12:00 UTC).
/// TMDB knows movies 603 and 550, the show 1399 (tvdb 121361; seasons 1 to 3 aired with two episodes each, season 4 not
/// started) and the show 2000 without a tvdb id. Instance fixtures: Radarr profiles 6/9, tags 3/5, root <c>/movies</c>;
/// Sonarr profiles 4/8, tags 2/7, roots <c>/tv</c> and <c>/anime</c>.
/// </summary>
internal sealed class RequestRig : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly IDisposable _subscription;

    private RequestRig(ArrTestHost running, FakeTimeProvider clock, FakeWeb tmdb)
    {
        Running = running;
        Clock = clock;
        Tmdb = tmdb;
        _subscription = running.Host.Services.GetRequiredService<IEventBus>().Subscribe<RequestChangedClientEvent>(Events.Enqueue);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ArrTestHost Running { get; }

    public FakeTimeProvider Clock { get; }

    public FakeWeb Tmdb { get; }

    public FakeArrHandler Arr => Running.Arr;

    public Guid AdminId => Running.AdminId;

    public ConcurrentQueue<RequestChangedClientEvent> Events { get; } = new();

    public RequestSync Sync => Running.Host.Services.GetRequiredService<RequestSync>();

    public static async Task<RequestRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? configure = null)
    {
        var clock = new FakeTimeProvider(Start);
        var tmdb = TmdbFixture();
        var running = await ArrTestHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            FakeProviders.Use(s, tmdb);
            // The hosted sync loop never runs on its own: tests call RequestSync.RunAsync.
            s.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(4000));
            configure?.Invoke(s);
        });
        return new RequestRig(running, clock, tmdb);
    }

    private static FakeWeb TmdbFixture() => new FakeWeb()
        .Json("/3/movie/603", """{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "original_language": "en", "genres": [{"id": 28}]}""")
        .Json("/3/movie/550", """{"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg", "original_language": "en", "genres": [{"id": 18}]}""")
        .Json("/3/tv/1399", """
            {"id": 1399, "name": "Game of Thrones", "first_air_date": "2011-04-17", "poster_path": "/got.jpg", "original_language": "en",
             "genres": [{"id": 18}], "external_ids": {"tvdb_id": 121361},
             "seasons": [
               {"season_number": 0, "name": "Specials", "episode_count": 1, "air_date": "2010-12-05"},
               {"season_number": 1, "name": "Season 1", "episode_count": 2, "air_date": "2011-04-17"},
               {"season_number": 2, "name": "Season 2", "episode_count": 2, "air_date": "2012-04-01"},
               {"season_number": 3, "name": "Season 3", "episode_count": 2, "air_date": "2013-03-31"},
               {"season_number": 4, "name": "Season 4", "episode_count": 10, "air_date": "2099-01-01"}]}
            """)
        .Json("/3/tv/1399/season/0", """{"episodes": [{"episode_number": 1, "air_date": "2010-12-05"}]}""")
        .Json("/3/tv/1399/season/1", """{"episodes": [{"episode_number": 1, "air_date": "2011-04-17"}, {"episode_number": 2, "air_date": "2011-04-24"}]}""")
        .Json("/3/tv/1399/season/2", """{"episodes": [{"episode_number": 1, "air_date": "2012-04-01"}, {"episode_number": 2, "air_date": "2012-04-08"}]}""")
        .Json("/3/tv/1399/season/3", """{"episodes": [{"episode_number": 1, "air_date": "2013-03-31"}, {"episode_number": 2, "air_date": "2013-04-07"}]}""")
        .Json("/3/tv/2000", """
            {"id": 2000, "name": "No Tvdb", "first_air_date": "2020-01-01", "original_language": "en", "genres": [], "external_ids": {},
             "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 1, "air_date": "2020-01-01"}]}
            """)
        .Json("/3/tv/2000/season/1", """{"episodes": [{"episode_number": 1, "air_date": "2020-01-01"}]}""");

    /// <summary>The Sonarr lookup of show 1399 with the given seasons (TVDB numbering).</summary>
    public static JsonObject SeriesLookup(params int[] seasons) => new()
    {
        ["title"] = "Game of Thrones",
        ["tvdbId"] = 121361,
        ["year"] = 2011,
        ["titleSlug"] = "game-of-thrones",
        ["images"] = new JsonArray(),
        ["seasons"] = new JsonArray([.. seasons.Select(n => (JsonNode)new JsonObject { ["seasonNumber"] = n, ["monitored"] = false })]),
    };

    public FakeArrScenario Scenario(string host) => Arr.Scenarios.GetOrAdd(host, _ => new FakeArrScenario("requests"));

    public async Task<Guid> InstanceAsync(ArrKind kind, string host)
    {
        Scenario(host);
        return (await Running.CreateInstanceAtAsync(kind, host)).Instance.Id;
    }

    public async Task<Guid> TargetAsync(Guid instance, object body) =>
        (await Running.ReadAsync<ArrRequestTargetView>(await Running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instance}/targets", body), HttpStatusCode.Created)).Id;

    /// <summary>A Radarr instance at <paramref name="host"/> with a standard default target (profile 6, root <c>/movies</c>, tag 3).</summary>
    public async Task<(Guid Instance, Guid Target)> RadarrAsync(string host = "radarr.test", bool tagUser = false)
    {
        var instance = await InstanceAsync(ArrKind.Radarr, host);
        var target = await TargetAsync(instance, new
        {
            name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 },
            minimumAvailability = ArrMinimumAvailability.InCinemas, searchOnAdd = true, tagRequestsWithUser = tagUser,
        });
        return (instance, target);
    }

    /// <summary>A Sonarr instance at <paramref name="host"/> with a default target (profile 4, root <c>/tv</c>) in the quality.</summary>
    public async Task<(Guid Instance, Guid Target)> SonarrAsync(string host = "sonarr.test", bool is4K = false)
    {
        var instance = await InstanceAsync(ArrKind.Sonarr, host);
        var target = await TargetAsync(instance, new { name = is4K ? "UHD" : "HD", is4K, isDefault = true, qualityProfileId = is4K ? 8 : 4, rootFolderPath = "/tv", searchOnAdd = true });
        return (instance, target);
    }

    /// <summary>
    /// A service row of <see cref="FakeRequestBackend"/> (register the backend through <see cref="FakeRequestBackend.Register"/>)
    /// with a standard default target per content kind given.
    /// </summary>
    public async Task<(Guid Service, IReadOnlyList<Guid> Targets)> ShopServiceAsync(params string[] contentKinds)
    {
        await using var db = await ContextAsync();
        var service = new ExternalService
        {
            AddonId = FakeRequestBackend.Addon, Kind = FakeRequestBackend.ServiceKind, Name = "Shop", BaseUrl = "http://shop.test", SecretEncrypted = "",
            Points = "request-backend", CreatedAt = Start,
        };
        db.ExternalServices.Add(service);
        var targets = contentKinds.Select(kind => new ExternalServiceTarget
        {
            ServiceId = service.Id, ContentKind = kind, Name = "Shop " + kind, Quality = ExternalQuality.Standard, IsDefault = true,
            Settings = """{"shelf":"main"}""", CreatedAt = Start,
        }).ToList();
        db.ExternalServiceTargets.AddRange(targets);
        await db.SaveChangesAsync(Ct);
        return (service.Id, [.. targets.Select(t => t.Id)]);
    }

    public async Task<Guid> UserAsync(string name, Action<User>? setup = null, params Guid[] libraries)
    {
        await using var db = await ContextAsync();
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CanRequest = true, CreatedAt = Start };
        setup?.Invoke(user);
        db.Users.Add(user);
        db.UserLibraryAccess.AddRange(libraries.Select(l => new UserLibraryAccess { UserId = user.Id, LibraryId = l }));
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    public async Task<Guid> LibraryAsync(string type) =>
        (await Running.CreateLibraryAsync(type, Running.Folder(type + Guid.NewGuid().ToString("N")[..6]))).Id;

    public static string Movies => LibraryTypeNames.Movies;

    public static string Shows => LibraryTypeNames.Shows;

    /// <summary>A movie with a TMDB id and versions of the given sizes.</summary>
    public async Task<Guid> MovieItemAsync(Guid libraryId, string tmdbId, params (int? W, int? H)[] versions)
    {
        await using var db = await ContextAsync();
        var movie = NewItem(libraryId, VideoKinds.Movie, "Movie " + tmdbId);
        db.Items.Add(movie);
        db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = tmdbId });
        db.MediaVersions.AddRange(versions.Select(v => new MediaVersion { ItemId = movie.Id, Width = v.W, Height = v.H }));
        await db.SaveChangesAsync(Ct);
        return movie.Id;
    }

    /// <summary>A show with a TMDB id; each episode with versions of the given sizes.</summary>
    public async Task<Guid> ShowItemAsync(Guid libraryId, string tmdbId, params (int Season, int Episode, (int? W, int? H)[] Versions)[] episodes)
    {
        await using var db = await ContextAsync();
        var show = NewItem(libraryId, VideoKinds.Show, "Show " + tmdbId);
        db.Items.Add(show);
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = tmdbId });
        foreach (var group in episodes.GroupBy(e => e.Season))
        {
            var season = NewItem(libraryId, VideoKinds.Season, $"Season {group.Key}", show.Id, group.Key);
            db.Items.Add(season);
            foreach (var (number, episode, versions) in group)
            {
                var item = NewItem(libraryId, VideoKinds.Episode, $"Episode {number}x{episode}", season.Id, episode, number);
                db.Items.Add(item);
                db.MediaVersions.AddRange(versions.Select(v => new MediaVersion { ItemId = item.Id, Width = v.W, Height = v.H }));
            }
        }
        await db.SaveChangesAsync(Ct);
        return show.Id;
    }

    /// <summary>Adds an episode with one version to a show item (e.g. a 4K download that arrived).</summary>
    public async Task AddEpisodeVersionAsync(Guid showId, int season, int episode, (int? W, int? H) size)
    {
        await using var db = await ContextAsync();
        var seasonItem = await db.Items.SingleAsync(i => i.ParentId == showId && i.Kind == VideoKinds.Season && i.IndexNumber == season, Ct);
        var item = await db.Items.SingleAsync(i => i.ParentId == seasonItem.Id && i.IndexNumber == episode, Ct);
        db.MediaVersions.Add(new MediaVersion { ItemId = item.Id, Width = size.W, Height = size.H });
        await db.SaveChangesAsync(Ct);
    }

    private static Item NewItem(Guid libraryId, ItemKind kind, string title, Guid? parentId = null, int? index = null, int? parentIndex = null) => new()
    {
        LibraryId = libraryId, ParentId = parentId, Kind = kind, Title = title, SortTitle = title, IndexNumber = index, ParentIndexNumber = parentIndex,
        AddedAt = Start, AddedAtSource = AddedAtSource.Scan, CreatedAt = Start, UpdatedAt = Start,
    };

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, AuthenticationHeaderValue auth, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: ArrTestHost.Json) };
        request.Headers.Authorization = auth;
        return Running.Client.SendAsync(request, Ct);
    }

    public Task<HttpResponseMessage> AsUserAsync(Guid user, HttpMethod method, string url, object? body = null) => SendAsync(method, url, TestAuth.User(user), body);

    public Task<HttpResponseMessage> AsAdminAsync(HttpMethod method, string url, object? body = null) => SendAsync(method, url, TestAuth.Admin(AdminId), body);

    public Task<HttpResponseMessage> CreateAsync(Guid user, object body) => AsUserAsync(user, HttpMethod.Post, "/requests", body);

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, ArrTestHost.Json)!;
    }

    /// <summary>Status and <c>code</c> of a problem answer.</summary>
    public static async Task<(HttpStatusCode, string)> ProblemAsync(HttpResponseMessage response) => await ArrTestHost.ProblemAsync(response);

    public async Task<SnugshelfDbContext> ContextAsync() => await Running.ContextAsync();

    public async Task<MediaRequest> RowAsync(Guid id)
    {
        await using var db = await ContextAsync();
        return await db.MediaRequests.AsNoTracking().SingleAsync(r => r.Id == id, Ct);
    }

    public async Task<List<MediaRequest>> RowsAsync()
    {
        await using var db = await ContextAsync();
        return await db.MediaRequests.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(Ct);
    }

    /// <summary>A request row written directly (history for quotas, states the API reaches only through *arr).</summary>
    public async Task<MediaRequest> AddRowAsync(Guid user, Action<MediaRequest> setup)
    {
        var request = new MediaRequest { UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1", Title = "Row", Status = MediaRequestStatus.Pending, CreatedAt = Clock.GetUtcNow() };
        setup(request);
        await using var db = await ContextAsync();
        db.MediaRequests.Add(request);
        await db.SaveChangesAsync(Ct);
        return request;
    }

    /// <summary>The calls of every instance as <c>METHOD host/path?query</c>, in order.</summary>
    public List<string> Calls() => [.. Arr.Log.Select(r => r.WithHost)];

    /// <summary>The writing calls only (no GET).</summary>
    public List<string> Writes() => [.. Arr.Log.Where(r => r.Method != HttpMethod.Get).Select(r => $"{r.Method} {r.Host}{r.Path}")];

    public JsonObject Body(HttpMethod method, string host, string path) =>
        JsonNode.Parse(Arr.Log.Single(r => r.Method == method && r.Host == host && r.Path == path).Body!)!.AsObject();

    public async Task<List<string>> NoticeScopesAsync()
    {
        await using var db = await ContextAsync();
        return await db.AdminNotices.AsNoTracking().Where(n => n.Code == RequestErrors.SendFailedNotice).Select(n => n.Scope).ToListAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _subscription.Dispose();
        await Running.DisposeAsync();
    }
}

/// <summary>
/// A request backend registered as a built-in of addon <see cref="Addon"/>, kind <see cref="ServiceKind"/>: movies and series
/// of the <c>tmdb</c> catalogue, series only with an <c>imdb</c> alternate id; no advanced options unless
/// <see cref="Advanced"/>. <see cref="Active"/> switches it off; every send is recorded and answers <see cref="Outcome"/>.
/// </summary>
internal sealed class FakeRequestBackend : IBuiltInRequestBackend
{
    public const string Addon = "org.example.shop";

    public const string ServiceKind = "shop";

    public bool Active { get; set; } = true;

    public bool Advanced { get; init; }

    public RequestSendOutcome Outcome { get; set; } = RequestSendOutcome.Sent("entry-1");

    public ConcurrentQueue<RequestSendContext> Sent { get; } = new();

    public ConcurrentQueue<string> Validated { get; } = new();

    public string AddonId => Addon;

    public string Kind => ServiceKind;

    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie, ServiceRules.Series];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport =>
        [new(ServiceRules.Movie, ["tmdb"], [], []), new(ServiceRules.Series, ["tmdb"], ["imdb"], ["imdb"])];

    public bool SupportsAdvancedOptions => Advanced;

    /// <summary>Registers <paramref name="backend"/> as a built-in request backend of the host.</summary>
    public static void Register(IServiceCollection services, FakeRequestBackend backend) => services.AddSingleton<IBuiltInRequestBackend>(backend);

    public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

    /// <summary>Refuses a profile of 13 with the core code <c>request.invalid</c> (a built-in backend answers core codes, D173), else answers the JSON as given.</summary>
    public RequestValidation ValidateOverrides(string overridesJson)
    {
        Validated.Enqueue(overridesJson);
        return overridesJson.Contains("\"qualityProfileId\":13", StringComparison.Ordinal)
            ? RequestValidation.Invalid("request.invalid", "No profile 13.")
            : RequestValidation.Valid(overridesJson);
    }

    public bool IsActive(IReadOnlyList<RequestServiceState> services) => Active && services.Any(s => s.TargetCounts.Values.Any(c => c > 0));

    public Task<RequestCallResult<RequestAdvancedOptions>?> GetAdvancedOptionsAsync(ServiceRecord service, string contentKind, CancellationToken cancellationToken) =>
        Task.FromResult<RequestCallResult<RequestAdvancedOptions>?>(Advanced
            ? RequestCallResult<RequestAdvancedOptions>.Ok(new RequestAdvancedOptions([new RequestOption(1, "Any")], ["/shelf"], []))
            : null);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        Sent.Enqueue(context);
        return Task.FromResult(Outcome);
    }

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(
            entries.ToDictionary(e => e, _ => RequestEntryState.Incomplete)));

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]));

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Ok([]));

    public string? HoldingQuality(HoldingQualityInput input) => null;
}
