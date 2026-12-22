using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.Data;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// The request sync (D146, timer <c>request-sync</c>) against <see cref="FakeArrHandler"/> with an injected clock. The request
/// service is a test double that runs the real sender for <see cref="IRequestService.ResendAsync"/> (the real service is T3's);
/// local presence and TMDB titles are test doubles.
/// </summary>
public sealed class RequestSyncTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Presence : IRequestAvailabilityCheck
    {
        public ConcurrentDictionary<(string TmdbId, bool Is4K), TitlePresence> Titles { get; } = new();

        public ConcurrentQueue<(string TmdbId, IReadOnlyDictionary<int, IReadOnlyCollection<int>>? Aired)> Calls { get; } = new();

        public Task<TitlePresence> PresenceAsync(ItemViewer? viewer, DiscoverKind kind, CatalogueId catalogueId, bool is4K,
            IReadOnlyDictionary<int, IReadOnlyCollection<int>>? airedEpisodes, CancellationToken cancellationToken)
        {
            Assert.Null(viewer);
            var tmdbId = catalogueId.Key;
            Calls.Enqueue((tmdbId, airedEpisodes));
            return Task.FromResult(Titles.GetValueOrDefault((tmdbId, is4K), TitlePresence.None));
        }
    }

    private sealed class Titles : IDiscoverTitles
    {
        public ConcurrentDictionary<string, DiscoverTitle> Shows { get; } = new();

        public ConcurrentQueue<string> Calls { get; } = new();

        public Task<RequestResult<DiscoverTitle>> GetTitleAsync(DiscoverKind kind, CatalogueId catalogueId, bool includeAiredEpisodes, CancellationToken cancellationToken)
        {
            var tmdbId = catalogueId.Key;
            Assert.True(includeAiredEpisodes);
            Calls.Enqueue(tmdbId);
            return Task.FromResult(Shows.TryGetValue(tmdbId, out var title)
                ? RequestResult<DiscoverTitle>.Ok(title)
                : RequestResult<DiscoverTitle>.Fail(503, "metadata.provider_unavailable", "down"));
        }
    }

    /// <summary>Only <see cref="ResendAsync"/>: the sending protocol's resend branch with the real sender, without locks.</summary>
    private sealed class ResendingRequests(IDbContextFactory<SnugshelfDbContext> contexts, ArrRequestSender sender) : IRequestService
    {
        public async Task<MediaRequestStatus?> ResendAsync(Guid requestId, CancellationToken cancellationToken)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var request = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken);
            if (request is null || request.Status != MediaRequestStatus.Approved)
                return request?.Status;
            var target = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == request.TargetId, cancellationToken);
            var result = await sender.SendAsync(ArrRequestSenderTests.SendContext(request, target, "admin", anime: false), cancellationToken);
            request.Status = result.Success ? MediaRequestStatus.Sent : MediaRequestStatus.Failed;
            (request.ServiceId, request.ExternalEntryKey, request.FailureCode) = (result.ServiceId, result.EntryKey, result.FailureCode);
            await db.SaveChangesAsync(cancellationToken);
            return request.Status;
        }

        public Task<RequestResult<RequestView>> CreateAsync(RequestActor actor, RequestCreate input, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestView>> ApproveAsync(RequestActor actor, Guid requestId, RequestDecision input, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestView>> DeclineAsync(RequestActor actor, Guid requestId, RequestDecline input, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestView>> RetryAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<bool>> CancelAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestPage>> ListAsync(RequestActor actor, RequestScope scope, MediaRequestStatus? status, int page, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestView>> GetAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RequestResult<RequestOptions>> OptionsAsync(RequestActor actor, DiscoverKind kind, bool is4K, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly IDisposable _subscription;

        private Rig(ArrTestHost running, FakeTimeProvider clock, Presence presence, Titles titles)
        {
            Running = running;
            Clock = clock;
            Presence = presence;
            Titles = titles;
            _subscription = running.Host.Services.GetRequiredService<IEventBus>().Subscribe<RequestChangedClientEvent>(Events.Enqueue);
        }

        public ArrTestHost Running { get; }

        public FakeTimeProvider Clock { get; }

        public Presence Presence { get; }

        public Titles Titles { get; }

        public ConcurrentQueue<RequestChangedClientEvent> Events { get; } = new();

        public FakeArrHandler Arr => Running.Arr;

        public RequestSync Sync => Running.Host.Services.GetRequiredService<RequestSync>();

        public IRequestDownloads Downloads => Running.Host.Services.GetRequiredService<IRequestDownloads>();

        /// <param name="loop">Whether the hosted loop may run; otherwise its poll interval lies beyond every clock step.</param>
        public static async Task<Rig> StartAsync(PostgresFixture postgres, DatabaseKind kind = DatabaseKind.Sqlite, bool loop = false)
        {
            var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            var presence = new Presence();
            var titles = new Titles();
            var running = await ArrTestHost.StartAsync(kind, postgres, s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<IRequestAvailabilityCheck>(presence);
                s.AddSingleton<IDiscoverTitles>(titles);
                s.AddSingleton<IRequestService, ResendingRequests>();
                if (!loop)
                    s.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
            });
            return new Rig(running, clock, presence, titles);
        }

        public FakeArrScenario Scenario(string host) => Arr.Scenarios.GetOrAdd(host, _ => new FakeArrScenario("requests"));

        /// <summary>An instance with a standard target, so the built-in backend of its kind is active (decision 15).</summary>
        public async Task<Guid> InstanceAsync(ArrKind kind, string host)
        {
            Scenario(host);
            var id = (await Running.CreateInstanceAtAsync(kind, host)).Instance.Id;
            await Running.CreateTargetAsync(id, kind);
            return id;
        }

        public async Task<MediaRequest> AddAsync(Action<MediaRequest> setup)
        {
            var request = new MediaRequest
            {
                UserId = Running.AdminId, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1", Title = "Title", Status = MediaRequestStatus.Sent,
                CreatedAt = Clock.GetUtcNow(), SentAt = Clock.GetUtcNow(),
            };
            setup(request);
            await using var context = await Running.ContextAsync();
            context.MediaRequests.Add(request);
            await context.SaveChangesAsync(Ct);
            return request;
        }

        public async Task<MediaRequest> ReadAsync(Guid id)
        {
            await using var context = await Running.ContextAsync();
            return await context.MediaRequests.AsNoTracking().SingleAsync(r => r.Id == id, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            _subscription.Dispose();
            await Running.DisposeAsync();
        }
    }

    private static JsonObject MovieEntry(int id, int tmdbId, bool hasFile) => new()
    {
        ["id"] = id, ["title"] = "Movie " + tmdbId, ["tmdbId"] = tmdbId, ["hasFile"] = hasFile, ["monitored"] = true, ["qualityProfileId"] = 6,
        ["movieFileId"] = 0, ["path"] = "/movies/" + id,
    };

    private static JsonObject SeriesEntry(int id, int tvdbId, params (int Number, int Count, int Files)[] seasons) => new()
    {
        ["id"] = id, ["title"] = "Show", ["tvdbId"] = tvdbId, ["monitored"] = true, ["qualityProfileId"] = 4, ["path"] = "/tv/" + id,
        ["seasons"] = new JsonArray([.. seasons.Select(s => (JsonNode)new JsonObject
        {
            ["seasonNumber"] = s.Number, ["monitored"] = true,
            ["statistics"] = new JsonObject { ["episodeCount"] = s.Count, ["episodeFileCount"] = s.Files, ["totalEpisodeCount"] = s.Count },
        })]),
    };

    private static TitlePresence Full => new(LocalPresence.Full, new Dictionary<int, LocalPresence>(), Guid.CreateVersion7());

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sync_reports_downloads_turns_present_requests_available_and_fails_gone_entries(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var scenario = rig.Scenario("radarr.test");
        scenario.Movies.Add(MovieEntry(31, 1001, hasFile: false));
        scenario.Movies.Add(MovieEntry(32, 1002, hasFile: true));
        scenario.Movies.Add(MovieEntry(33, 1003, hasFile: true));
        scenario.Queue.Add(new JsonObject { ["id"] = 1, ["movieId"] = 31, ["size"] = 1000, ["sizeleft"] = 580, ["estimatedCompletionTime"] = "2026-12-07T13:00:00Z" });
        scenario.Queue.Add(new JsonObject { ["id"] = 2, ["movieId"] = 99, ["size"] = 1000, ["sizeleft"] = 10 });
        var downloading = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1001", radarr, "31"));
        var present = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey, r.Is4K) = ("1002", radarr, "32", true));
        var missing = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1003", radarr, "33"));
        var gone = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1004", radarr, "34"));
        var orphan = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1005", null, "35"));
        var pending = await rig.AddAsync(r => (r.CatalogueKey, r.Status) = ("1006", MediaRequestStatus.Pending));
        rig.Presence.Titles[("1002", true)] = Full;
        rig.Presence.Titles[("1003", true)] = Full;
        rig.Arr.Log.Clear();

        var result = await rig.Sync.RunAsync(Ct);

        Assert.Equal((0, 1, 2, 2), (result.Resent, result.Available, result.Failed, result.Checked));
        Assert.Equal([new RequestDownload(radarr, "31", 0.42, new DateTimeOffset(2026, 12, 7, 13, 0, 0, TimeSpan.Zero))], rig.Downloads.Current);
        Assert.Equal(
            ["GET radarr.test/api/v3/movie", "GET radarr.test/api/v3/queue?page=1&pageSize=100&movieIds=31&movieIds=32&movieIds=33&movieIds=34"],
            rig.Arr.Log.Select(r => r.WithHost));
        var now = rig.Clock.GetUtcNow();
        var after = await rig.ReadAsync(present.Id);
        Assert.Equal((MediaRequestStatus.Available, now, now, 1L), (after.Status, after.AvailableAt, after.LastCheckedAt, after.Version));
        var notYet = await rig.ReadAsync(missing.Id);
        Assert.Equal((MediaRequestStatus.Sent, (DateTimeOffset?)null, now, 0L), (notYet.Status, notYet.AvailableAt, notYet.LastCheckedAt, notYet.Version));
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.ArrEntryGone), ((await rig.ReadAsync(gone.Id)).Status, (await rig.ReadAsync(gone.Id)).FailureCode));
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.ArrInstanceGone), ((await rig.ReadAsync(orphan.Id)).Status, (await rig.ReadAsync(orphan.Id)).FailureCode));
        Assert.Equal((MediaRequestStatus.Sent, MediaRequestStatus.Pending), ((await rig.ReadAsync(downloading.Id)).Status, (await rig.ReadAsync(pending.Id)).Status));
        Assert.Equal(
            new[] { (present.Id, "available"), (gone.Id, "failed"), (orphan.Id, "failed") }.OrderBy(e => e.Item1),
            rig.Events.Select(e => (e.RequestId, e.Status)).OrderBy(e => e.RequestId));
        await using (var context = await rig.Running.ContextAsync())
        {
            var notices = await context.AdminNotices.AsNoTracking().Where(n => n.Code == RequestErrors.SendFailedNotice).Select(n => n.Scope).ToListAsync(Ct);
            Assert.Equal(new[] { gone.Id.ToString("D"), orphan.Id.ToString("D") }.Order(StringComparer.Ordinal), notices.Order(StringComparer.Ordinal));
        }

        // Complete in *arr but not local: checked again only after an hour.
        rig.Presence.Titles[("1003", false)] = Full;
        rig.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(0, (await rig.Sync.RunAsync(Ct)).Checked);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.ReadAsync(missing.Id)).Status);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = await rig.Sync.RunAsync(Ct);
        Assert.Equal((1, 1), (third.Checked, third.Available));
        Assert.Equal(MediaRequestStatus.Available, (await rig.ReadAsync(missing.Id)).Status);
        Assert.Equal(["1002", "1003", "1003"], rig.Presence.Calls.Select(c => c.TmdbId));
    }

    [Fact]
    public async Task An_unreachable_instance_keeps_its_snapshot_for_ten_minutes_and_changes_no_status()
    {
        await using var rig = await Rig.StartAsync(postgres);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        rig.Scenario("radarr.test").Movies.Add(MovieEntry(31, 1001, hasFile: false));
        rig.Scenario("radarr.test").Queue.Add(new JsonObject { ["movieId"] = 31, ["size"] = 200, ["sizeleft"] = 50 });
        var request = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1001", radarr, "31"));
        await rig.Sync.RunAsync(Ct);
        Assert.Equal([0.75], rig.Downloads.Current.Select(d => d.Progress));

        rig.Arr.DownHosts["radarr.test"] = true;
        rig.Scenario("radarr.test").Movies.Clear();
        rig.Clock.Advance(TimeSpan.FromMinutes(10));
        var down = await rig.Sync.RunAsync(Ct);
        Assert.Equal([radarr], down.InstancesFailed);
        Assert.Equal([0.75], rig.Downloads.Current.Select(d => d.Progress));
        Assert.Equal(MediaRequestStatus.Sent, (await rig.ReadAsync(request.Id)).Status);

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(rig.Downloads.Current);
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.ReadAsync(request.Id)).Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_series_turns_available_only_when_every_requested_season_has_aired_episodes_present(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var scenario = rig.Scenario("sonarr.test");
        scenario.Series.Add(SeriesEntry(41, 81189, (1, 2, 2), (2, 0, 0)));
        var request = await rig.AddAsync(r =>
        {
            (r.Kind, r.CatalogueKey, r.Seasons, r.ServiceId, r.ExternalEntryKey) = (DiscoverKind.Show, "1399", [1, 2], sonarr, "41");
            r.AlternateIds = new Dictionary<string, string> { ["tvdb"] = "81189" };
            r.AiredEpisodes = new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [] };
        });
        var allSeasons = new TitlePresence(LocalPresence.Full, new Dictionary<int, LocalPresence> { [1] = LocalPresence.Full, [2] = LocalPresence.Full }, null);
        rig.Presence.Titles[("1399", false)] = allSeasons;
        rig.Titles.Shows["1399"] = new DiscoverTitle(DiscoverKind.Show, TransitionalCatalogue.Tmdb("1399"), "Show", 2021, null, null, new Dictionary<string, string> { ["tvdb"] = "81189" }, false,
            [new DiscoverSeason(1, null, 2, null, [1, 2]), new DiscoverSeason(2, null, 8, null, [])]);

        // Season 2 has no aired episode: TMDB is asked once a day, the request stays sent.
        await rig.Sync.RunAsync(Ct);
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(["1399"], rig.Titles.Calls);
        var first = await rig.ReadAsync(request.Id);
        Assert.Equal((MediaRequestStatus.Sent, rig.Clock.GetUtcNow()), (first.Status, first.AiredEpisodesAt));
        Assert.Empty(rig.Presence.Calls);

        // *arr counts season 2 complete, but without aired episodes it never counts as present.
        scenario.Series[0]!["seasons"]![1]!["statistics"] = new JsonObject { ["episodeCount"] = 1, ["episodeFileCount"] = 1 };
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.ReadAsync(request.Id)).Status);
        Assert.Empty(rig.Presence.Calls);

        rig.Titles.Shows["1399"] = rig.Titles.Shows["1399"] with { Seasons = [new DiscoverSeason(1, null, 2, null, [1, 2]), new DiscoverSeason(2, null, 8, null, [1])] };
        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.Sync.RunAsync(Ct);
        var done = await rig.ReadAsync(request.Id);
        Assert.Equal((MediaRequestStatus.Available, "[1,2]", "[1]"), (done.Status, Json(done.AiredEpisodes![1]), Json(done.AiredEpisodes[2])));
        var call = Assert.Single(rig.Presence.Calls);
        Assert.Equal([(1, "[1,2]"), (2, "[1]")], call.Aired!.OrderBy(a => a.Key).Select(a => (a.Key, Json(a.Value))));
        Assert.Equal(["1399", "1399"], rig.Titles.Calls);

        static string Json(IEnumerable<int> values) => new JsonArray([.. values.Select(v => (JsonNode)v)]).ToJsonString();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_approved_request_left_over_from_a_restart_is_sent_with_a_lookup_first_and_only_once(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var target = await rig.Running.ReadAsync<ArrRequestTargetView>(await rig.Running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr}/targets",
            new { name = "Default", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies" }), HttpStatusCode.Created);
        var request = await rig.AddAsync(r =>
        {
            (r.CatalogueKey, r.Status, r.TargetId) = ("603", MediaRequestStatus.Approved, target.Id);
            r.SentAt = null;
        });
        rig.Arr.Log.Clear();

        var result = await rig.Sync.RunAsync(Ct);

        Assert.Equal(1, result.Resent);
        Assert.Equal(["GET /api/v3/movie?tmdbId=603", "GET /api/v3/movie/lookup/tmdb?tmdbId=603", "POST /api/v3/movie"],
            rig.Arr.Log.Select(r => $"{r.Method} {r.Path}{r.Query}"));
        var sent = await rig.ReadAsync(request.Id);
        Assert.Equal((MediaRequestStatus.Sent, (Guid?)radarr, (int?)9001), (sent.Status, sent.ServiceId, ArrRows.EntryOf(sent)));

        rig.Arr.Log.Clear();
        Assert.Equal(0, (await rig.Sync.RunAsync(Ct)).Resent);
        Assert.Equal(["GET /api/v3/movie", "GET /api/v3/queue?page=1&pageSize=100&movieIds=9001"], rig.Arr.Log.Select(r => $"{r.Method} {r.Path}{r.Query}"));
        Assert.Single(rig.Scenario("radarr.test").Movies);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_service_whose_backend_is_not_active_is_skipped_and_its_requests_keep_their_state(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        rig.Scenario("sonarr.test").Series.Add(SeriesEntry(41, 81189, (1, 2, 2)));
        var sonarr = (await rig.Running.CreateInstanceAtAsync(ArrKind.Sonarr, "sonarr.test")).Instance.Id;
        rig.Scenario("radarr.test").Movies.Add(MovieEntry(31, 1001, hasFile: true));
        var movie = await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1001", radarr, "31"));
        var show = await rig.AddAsync(r =>
        {
            (r.Kind, r.CatalogueKey, r.Seasons, r.ServiceId, r.ExternalEntryKey) = (DiscoverKind.Show, "1399", [1], sonarr, "99");
            r.AiredEpisodes = new Dictionary<int, List<int>> { [1] = [1, 2] };
        });
        rig.Presence.Titles[("1001", false)] = Full;
        rig.Arr.Log.Clear();

        var result = await rig.Sync.RunAsync(Ct);

        // Sonarr has no target, so the Sonarr backend is not active: its entry 99 is not asked and not failed as gone.
        Assert.Equal((0, 1, 0, 1, 0), (result.Resent, result.Available, result.Failed, result.Checked, result.InstancesFailed.Count));
        Assert.Equal(["GET radarr.test/api/v3/movie", "GET radarr.test/api/v3/queue?page=1&pageSize=100&movieIds=31"], rig.Arr.Log.Select(r => r.WithHost));
        var kept = await rig.ReadAsync(show.Id);
        Assert.Equal((MediaRequestStatus.Sent, (string?)null, 0L, (DateTimeOffset?)null), (kept.Status, kept.FailureCode, kept.Version, kept.LastCheckedAt));
        Assert.Equal(MediaRequestStatus.Available, (await rig.ReadAsync(movie.Id)).Status);
        Assert.Equal(["1001"], rig.Presence.Calls.Select(c => c.TmdbId));
    }

    [Fact]
    public async Task Without_open_requests_the_sync_makes_no_call()
    {
        await using var rig = await Rig.StartAsync(postgres);
        await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        await rig.AddAsync(r => r.Status = MediaRequestStatus.Available);
        rig.Arr.Log.Clear();
        Assert.Equal(RequestSyncResult.Idle, await rig.Sync.RunAsync(Ct));
        Assert.Empty(rig.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_grab_webhook_triggers_a_run_before_the_timer_interval(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind, loop: true);
        var created = await rig.Running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test");
        rig.Scenario("radarr.test").Movies.Add(MovieEntry(31, 1001, hasFile: false));
        await rig.AddAsync(r => (r.CatalogueKey, r.ServiceId, r.ExternalEntryKey) = ("1001", created.Instance.Id, "31"));
        var service = rig.Running.Host.Services.GetRequiredService<RequestSyncService>();
        var runs = 0;
        var ran = new SemaphoreSlim(0);
        service.RunCompleted += _ =>
        {
            Interlocked.Increment(ref runs);
            ran.Release();
        };
        var options = new RequestSyncOptions();

        // The first run comes with a poll right after the start (requests left approved by a restart).
        Assert.True(await AdvanceUntilRunAsync(rig.Clock, ran, options.PollInterval) < options.Interval);

        var grab = await rig.Running.HookAsync(created.Instance.Id, created.WebhookSecret, """{"eventType":"Grab","movie":{"id":31,"folderPath":"/movies/31"}}""");
        Assert.Equal(HttpStatusCode.OK, grab.StatusCode);
        Assert.True(service.TriggerPending);
        var waited = await AdvanceUntilRunAsync(rig.Clock, ran, options.PollInterval);
        Assert.InRange(waited, options.Debounce, options.Interval - options.PollInterval);
        Assert.Equal(2, Volatile.Read(ref runs));
        Assert.Empty(await rig.Running.ScanJobsAsync());

        // A test event of an unknown instance triggers nothing.
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Running.HookAsync(Guid.CreateVersion7(), created.WebhookSecret, """{"eventType":"Grab"}""")).StatusCode);
        Assert.False(service.TriggerPending);
    }

    /// <summary>Steps the clock poll by poll until the loop finished a run; returns the simulated time it took.</summary>
    private static async Task<TimeSpan> AdvanceUntilRunAsync(FakeTimeProvider clock, SemaphoreSlim ran, TimeSpan step)
    {
        var waited = TimeSpan.Zero;
        for (var i = 0; i < 100; i++)
        {
            clock.Advance(step);
            waited += step;
            // The loop registers its next delay asynchronously; a short real wait lets it catch the step.
            if (await ran.WaitAsync(TimeSpan.FromMilliseconds(250), Ct))
                return waited;
        }
        throw new TimeoutException("The request sync loop did not run.");
    }

    [Fact]
    public async Task Benchmark_500_open_requests_on_two_instances_use_one_bulk_call_and_the_queue_pages_per_instance()
    {
        await using var rig = await Rig.StartAsync(postgres);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var movies = rig.Scenario("radarr.test");
        var shows = rig.Scenario("sonarr.test");
        for (var i = 1; i <= 250; i++)
        {
            movies.Movies.Add(MovieEntry(i, 10_000 + i, hasFile: false));
            shows.Series.Add(SeriesEntry(i, 20_000 + i, (1, 10, 0)));
            if (i <= 150)
            {
                movies.Queue.Add(new JsonObject { ["movieId"] = i, ["size"] = 100, ["sizeleft"] = 50 });
                shows.Queue.Add(new JsonObject { ["seriesId"] = i, ["seasonNumber"] = 1, ["size"] = 100, ["sizeleft"] = 25 });
            }
        }
        await using (var context = await rig.Running.ContextAsync())
        {
            for (var i = 1; i <= 250; i++)
            {
                context.MediaRequests.Add(new MediaRequest
                {
                    UserId = rig.Running.AdminId, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = (10_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Title = "M", Status = MediaRequestStatus.Sent, ServiceId = radarr, ExternalEntryKey = ArrRows.EntryKey(i), CreatedAt = rig.Clock.GetUtcNow(),
                });
                context.MediaRequests.Add(new MediaRequest
                {
                    UserId = rig.Running.AdminId, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = (30_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    AlternateIds = new Dictionary<string, string> { ["tvdb"] = (20_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture) }, Seasons = [1],
                    AiredEpisodes = new Dictionary<int, List<int>> { [1] = [.. Enumerable.Range(1, 10)] }, Title = "S", Status = MediaRequestStatus.Sent,
                    ServiceId = sonarr, ExternalEntryKey = ArrRows.EntryKey(i), CreatedAt = rig.Clock.GetUtcNow(),
                });
            }
            await context.SaveChangesAsync(Ct);
        }
        rig.Arr.Log.Clear();

        var result = await rig.Sync.RunAsync(Ct);

        Assert.Equal((0, 0, 0, 0), (result.Resent, result.Available, result.Failed, result.Checked));
        Assert.Equal(
        [
            "GET radarr.test/api/v3/movie", "GET radarr.test/api/v3/queue?page=1&pageSize=100", "GET radarr.test/api/v3/queue?page=2&pageSize=100",
            "GET sonarr.test/api/v3/queue?page=1&pageSize=100", "GET sonarr.test/api/v3/queue?page=2&pageSize=100", "GET sonarr.test/api/v3/series",
        ], rig.Arr.Log.Select(r => r.WithHost).Order(StringComparer.Ordinal));
        Assert.Equal((150, 150), (rig.Downloads.Current.Count(d => d.ServiceId == radarr && d.Progress == 0.5), rig.Downloads.Current.Count(d => d.ServiceId == sonarr && d.Progress == 0.75)));
        Assert.Empty(rig.Presence.Calls);
        Assert.Empty(rig.Titles.Calls);
    }
}
