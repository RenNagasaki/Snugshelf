using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// The library sync (D148, timer <c>arr-library-sync</c>) against <see cref="FakeArrHandler"/> with the fixtures of
/// <c>tests/fixtures/arr/library</c> and an injected clock. The request sync loop is frozen; tests call it directly.
/// </summary>
public sealed class ArrLibrarySyncTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Start = SnugshelfDbContext.TruncateToMicroseconds(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

    private sealed record Row(string Host, int Entry, DiscoverKind Kind, string? Tmdb, string? Tvdb, int Profile, string? Seasons, DateTimeOffset SyncedAt);

    private sealed class CountingLibrarySync : IArrLibrarySync
    {
        private int _triggers;

        public int Triggers => Volatile.Read(ref _triggers);

        public void Trigger() => Interlocked.Increment(ref _triggers);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(ArrTestHost running, FakeTimeProvider clock)
        {
            Running = running;
            Clock = clock;
        }

        public ArrTestHost Running { get; }

        public FakeTimeProvider Clock { get; }

        public FakeArrHandler Arr => Running.Arr;

        public Dictionary<Guid, string> Hosts { get; } = [];

        public Dictionary<string, Guid> Ids { get; } = [];

        public Dictionary<string, string> Secrets { get; } = [];

        public ArrLibrarySync Sync => Running.Host.Services.GetRequiredService<ArrLibrarySync>();

        public RequestSync RequestSync => Running.Host.Services.GetRequiredService<RequestSync>();

        public IRequestDownloads Downloads => Running.Host.Services.GetRequiredService<IRequestDownloads>();

        public static async Task<Rig> StartAsync(PostgresFixture postgres, DatabaseKind kind, bool loop = false, Action<IServiceCollection>? configure = null)
        {
            var clock = new FakeTimeProvider(Start);
            var running = await ArrTestHost.StartAsync(kind, postgres, s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
                configure?.Invoke(s);
            }, librarySync: loop);
            return new Rig(running, clock);
        }

        public FakeArrScenario Scenario(string host) => Arr.Scenarios[host];

        /// <summary>An instance at <paramref name="host"/> answering from the library fixtures, with a target unless told otherwise.</summary>
        public async Task<Guid> InstanceAsync(ArrKind kind, string host, bool target = true)
        {
            Arr.Scenarios[host] = new FakeArrScenario("library");
            var created = await Running.CreateInstanceAtAsync(kind, host);
            var id = created.Instance.Id;
            (Hosts[id], Ids[host], Secrets[host]) = (host, id, created.WebhookSecret);
            if (target)
                await TargetAsync(id, kind);
            return id;
        }

        public async Task<Guid> TargetAsync(Guid instanceId, ArrKind kind)
        {
            object body = kind == ArrKind.Radarr
                ? new { name = "HD", qualityProfileId = 6, rootFolderPath = "/movies" }
                : new { name = "HD", qualityProfileId = 4, rootFolderPath = "/tv" };
            return (await Running.ReadAsync<ArrRequestTargetView>(
                await Running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instanceId}/targets", body), HttpStatusCode.Created)).Id;
        }

        public async Task<List<Row>> RowsAsync()
        {
            await using var context = await Running.ContextAsync();
            var rows = await ArrRows.HoldingsAsync(context, Ct);
            return
            [
                .. rows.Select(r => new Row(Hosts[r.InstanceId], r.EntryId, r.Kind, r.TmdbId, r.TvdbId, r.QualityProfileId,
                        r.HeldSeasons is null ? null : string.Join(',', r.HeldSeasons), r.SyncedAt))
                    .OrderBy(r => r.Host, StringComparer.Ordinal).ThenBy(r => r.Entry),
            ];
        }

        public async Task<Dictionary<(string Host, int Entry), Guid>> RowIdsAsync()
        {
            await using var context = await Running.ContextAsync();
            return (await ArrRows.HoldingsAsync(context, Ct)).ToDictionary(r => (Hosts[r.InstanceId], r.EntryId), r => r.Id);
        }

        public async Task SeedAsync(Guid instanceId, int entryId)
        {
            await using var context = await Running.ContextAsync();
            ArrRows.Holding(instanceId, entryId, DiscoverKind.Movie, "1", null, 6, null, Clock.GetUtcNow()).AddTo(context);
            await context.SaveChangesAsync(Ct);
        }

        public ValueTask DisposeAsync() => Running.DisposeAsync();
    }

    private static List<Row> Held(DateTimeOffset at, string radarr = "radarr.test", string sonarr = "sonarr.test") =>
    [
        new(radarr, 101, DiscoverKind.Movie, "810101", null, 6, null, at),
        new(radarr, 102, DiscoverKind.Movie, "810102", null, 7, null, at),
        new(sonarr, 201, DiscoverKind.Show, "920201", "370201", 4, "1,2", at),
        new(sonarr, 203, DiscoverKind.Show, null, "370203", 5, "1", at),
    ];

    private static string Ids(params IEnumerable<Guid> ids) => string.Join(',', ids);

    private static JsonNode Movie(FakeArrScenario scenario, int id) => scenario.Movies.Single(m => (int)m!["id"]! == id)!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_writes_the_held_entries_of_every_instance_with_a_target_and_diffs_them_on_the_next(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var untargeted = await rig.InstanceAsync(ArrKind.Radarr, "radarr2.test", target: false);
        await rig.SeedAsync(untargeted, 900);
        rig.Arr.Log.Clear();

        var first = await rig.Sync.RunAsync(Ct);

        Assert.Equal(["GET radarr.test/api/v3/movie", "GET sonarr.test/api/v3/series"], rig.Arr.Log.Select(r => r.WithHost).Order(StringComparer.Ordinal));
        Assert.Equal((4, 0, 1), (first.Inserted, first.Updated, first.Deleted));
        Assert.Equal((2, 0, 0), (first.InstancesSynced.Count, first.InstancesFailed.Count, first.InstancesSkipped.Count));
        Assert.Equal(Held(Start), await rig.RowsAsync());
        var ids = await rig.RowIdsAsync();

        var scenario = rig.Scenario("radarr.test");
        Movie(scenario, 101)["monitored"] = false;
        Movie(scenario, 102)["qualityProfileId"] = 8;
        scenario.Movies.Add(new JsonObject { ["id"] = 104, ["title"] = "Ember Line", ["tmdbId"] = 810104, ["hasFile"] = false, ["monitored"] = true, ["qualityProfileId"] = 6, ["movieFileId"] = 0 });
        rig.Clock.Advance(TimeSpan.FromMinutes(15));
        var now = rig.Clock.GetUtcNow();
        rig.Arr.Log.Clear();

        var second = await rig.Sync.RunAsync(Ct);

        Assert.Equal(2, rig.Arr.Log.Count);
        Assert.Equal((1, 1, 1), (second.Inserted, second.Updated, second.Deleted));
        Assert.Equal(
        [
            new("radarr.test", 102, DiscoverKind.Movie, "810102", null, 8, null, now),
            new("radarr.test", 104, DiscoverKind.Movie, "810104", null, 6, null, now),
            new("sonarr.test", 201, DiscoverKind.Show, "920201", "370201", 4, "1,2", now),
            new("sonarr.test", 203, DiscoverKind.Show, null, "370203", 5, "1", now),
        ], await rig.RowsAsync());
        var kept = await rig.RowIdsAsync();
        Assert.Equal(
            [ids[("radarr.test", 102)], ids[("sonarr.test", 201)], ids[("sonarr.test", 203)]],
            [kept[("radarr.test", 102)], kept[("sonarr.test", 201)], kept[("sonarr.test", 203)]]);
    }

    private static JsonObject HeldSeries(int id, int? tmdbId, int? tvdbId) => new()
    {
        ["id"] = id, ["title"] = "Series " + id, ["path"] = $"/tv/{id}", ["monitored"] = true, ["qualityProfileId"] = 4,
        ["tmdbId"] = tmdbId ?? 0, ["tvdbId"] = tvdbId ?? 0,
        ["seasons"] = new JsonArray(new JsonObject { ["seasonNumber"] = 1, ["monitored"] = true }),
    };

    /// <summary>Every catalogue id row of the holdings, as <c>entry provider:key</c>, by entry and provider.</summary>
    private static async Task<List<string>> CatalogueRowsAsync(Rig rig)
    {
        await using var context = await rig.Running.ContextAsync();
        var rows = await (
                from c in context.ExternalHoldingCatalogueIds.AsNoTracking()
                join h in context.ExternalHoldings.AsNoTracking() on c.HoldingId equals h.Id
                select new { h.ExternalEntryKey, c.Provider, c.Key })
            .ToListAsync(Ct);
        return [.. rows.OrderBy(r => int.Parse(r.ExternalEntryKey, System.Globalization.CultureInfo.InvariantCulture)).ThenBy(r => r.Provider, StringComparer.Ordinal)
            .Select(r => $"{r.ExternalEntryKey} {r.Provider}:{r.Key}")];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_series_keeps_one_holding_whose_catalogue_id_rows_follow_the_ids_of_its_entry(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var series = rig.Scenario("sonarr.test").Series;
        series.Clear();
        series.Add(HeldSeries(10, 1399, 121361));
        series.Add(HeldSeries(9, null, 999));

        await rig.Sync.RunAsync(Ct);

        Assert.Equal(["9 tvdb:999", "10 tmdb:1399", "10 tvdb:121361"], await CatalogueRowsAsync(rig));
        Assert.Equal([9, 10], (await rig.RowsAsync()).Select(r => r.Entry));
        var holding = (await rig.RowIdsAsync())[("sonarr.test", 9)];

        series[1]!["tmdbId"] = 555;
        rig.Clock.Advance(TimeSpan.FromMinutes(15));
        var gained = await rig.Sync.RunAsync(Ct);

        Assert.Equal((0, 1, 0), (gained.Inserted, gained.Updated, gained.Deleted));
        Assert.Equal(["9 tmdb:555", "9 tvdb:999", "10 tmdb:1399", "10 tvdb:121361"], await CatalogueRowsAsync(rig));
        Assert.Equal(holding, (await rig.RowIdsAsync())[("sonarr.test", 9)]);

        series[1]!["tvdbId"] = 0;
        rig.Clock.Advance(TimeSpan.FromMinutes(15));
        var lost = await rig.Sync.RunAsync(Ct);

        Assert.Equal((0, 1, 0), (lost.Inserted, lost.Updated, lost.Deleted));
        Assert.Equal(["9 tmdb:555", "10 tmdb:1399", "10 tvdb:121361"], await CatalogueRowsAsync(rig));
        Assert.Equal(holding, (await rig.RowIdsAsync())[("sonarr.test", 9)]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_instance_keeps_its_rows_and_rows_of_an_instance_whose_last_target_goes_are_deleted(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        await rig.Sync.RunAsync(Ct);

        rig.Arr.DownHosts["radarr.test"] = true;
        rig.Clock.Advance(TimeSpan.FromMinutes(15));
        var later = rig.Clock.GetUtcNow();
        var down = await rig.Sync.RunAsync(Ct);

        Assert.Equal((Ids(radarr), Ids(sonarr)), (Ids(down.InstancesFailed), Ids(down.InstancesSynced)));
        Assert.Equal((0, 0, 0), (down.Inserted, down.Updated, down.Deleted));
        var held = Held(Start);
        Assert.Equal([held[0], held[1], held[2] with { SyncedAt = later }, held[3] with { SyncedAt = later }], await rig.RowsAsync());

        await using (var context = await rig.Running.ContextAsync())
        {
            var target = await context.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.ServiceId == radarr, Ct);
            Assert.Equal(HttpStatusCode.NoContent, (await rig.Running.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{target.Id}")).StatusCode);
        }
        rig.Arr.Log.Clear();
        var untargeted = await rig.Sync.RunAsync(Ct);

        Assert.Equal(["GET sonarr.test/api/v3/series"], rig.Arr.Log.Select(r => r.WithHost));
        Assert.Equal(2, untargeted.Deleted);
        Assert.Equal([held[2] with { SyncedAt = later }, held[3] with { SyncedAt = later }], await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_instance_deleted_between_load_and_write_is_skipped_and_the_others_are_written(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var contexts = rig.Running.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        rig.Scenario("radarr.test").Intercept = request =>
        {
            using var context = contexts.CreateDbContext();
            context.ExternalServices.Where(i => i.Id == radarr).ExecuteDelete();
            return null;
        };

        var result = await rig.Sync.RunAsync(Ct);

        Assert.Equal((Ids(sonarr), Ids(radarr), 2), (Ids(result.InstancesSynced), Ids(result.InstancesSkipped), result.Inserted));
        var held = Held(Start);
        Assert.Equal([held[2], held[3]], await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_instance_changed_between_load_and_write_rewrites_no_row(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        await rig.Sync.RunAsync(Ct);
        var contexts = rig.Running.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var scenario = rig.Scenario("radarr.test");
        Movie(scenario, 101)["monitored"] = false;
        scenario.Intercept = request =>
        {
            using var context = contexts.CreateDbContext();
            context.ExternalServices.Where(i => i.Id == radarr).ExecuteUpdate(u => u.SetProperty(i => i.Name, "Renamed").SetProperty(i => i.Version, i => i.Version + 1));
            return null;
        };
        rig.Clock.Advance(TimeSpan.FromMinutes(15));

        var changed = await rig.Sync.RunAsync(Ct);

        Assert.Equal((Ids(radarr), 0, 0, 0), (Ids(changed.InstancesSkipped), changed.Inserted, changed.Updated, changed.Deleted));
        Assert.Equal(Held(Start)[..2], await rig.RowsAsync());

        scenario.Intercept = null;
        var next = await rig.Sync.RunAsync(Ct);
        Assert.Equal((Ids(radarr), 1), (Ids(next.InstancesSynced), next.Deleted));
        Assert.Equal([Held(Start)[1] with { SyncedAt = rig.Clock.GetUtcNow() }], await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_ownership_change_deletes_the_rows_of_its_instance_a_rename_keeps_them_and_a_delete_cascades(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        await rig.Sync.RunAsync(Ct);
        var held = Held(Start);
        async Task Put(Guid id, string name, string url) => Assert.Equal(HttpStatusCode.OK,
            (await rig.Running.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", new { name, baseUrl = url, pathMappings = Array.Empty<ArrMapping>() })).StatusCode);

        await Put(radarr, "Renamed", "http://radarr.test");
        Assert.Equal(held, await rig.RowsAsync());

        await Put(radarr, "Renamed", "http://radarr9.test");
        Assert.Equal([held[2], held[3]], await rig.RowsAsync());

        await using (var context = await rig.Running.ContextAsync())
            await context.ExternalServices.Where(i => i.Id == sonarr).ExecuteDeleteAsync(Ct);
        Assert.Empty(await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_runs_at_start_and_the_first_target_triggers_a_debounced_run(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind, loop: true);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test", target: false);
        var service = rig.Running.Host.Services.GetRequiredService<ArrLibrarySyncService>();
        var results = new ConcurrentQueue<ArrLibrarySyncResult>();
        var ran = new SemaphoreSlim(0);
        service.RunCompleted += result =>
        {
            results.Enqueue(result);
            ran.Release();
        };
        var options = new ArrLibrarySyncOptions();
        rig.Arr.Log.Clear();

        Assert.True(await AdvanceUntilRunAsync(rig.Clock, ran, options.PollInterval) < options.Interval);
        Assert.Empty(rig.Arr.Log);
        Assert.False(service.TriggerPending);

        await rig.TargetAsync(radarr, ArrKind.Radarr);
        Assert.True(service.TriggerPending);
        rig.Arr.Log.Clear();
        var waited = await AdvanceUntilRunAsync(rig.Clock, ran, options.PollInterval);

        Assert.InRange(waited, options.Debounce, options.Interval - options.PollInterval);
        Assert.Equal(["GET radarr.test/api/v3/movie"], rig.Arr.Log.Select(r => r.WithHost));
        Assert.Equal([0, 2], results.Select(r => r.Inserted));
        Assert.Equal([101, 102], (await rig.RowsAsync()).Select(r => r.Entry));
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
        throw new TimeoutException("The library sync loop did not run.");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_library_event_of_a_known_instance_triggers_the_library_sync(DatabaseKind kind)
    {
        var counter = new CountingLibrarySync();
        await using var rig = await Rig.StartAsync(postgres, kind, configure: s => s.AddSingleton<IArrLibrarySync>(counter));
        await rig.InstanceAsync(ArrKind.Radarr, "radarr.test", target: false);
        await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test", target: false);
        var seen = new List<(string Event, int Triggers)>();
        foreach (var (host, eventType) in new[]
        {
            ("radarr.test", "MovieAdded"), ("radarr.test", "Download"), ("radarr.test", "MovieDelete"), ("radarr.test", "MovieFileDelete"),
            ("sonarr.test", "SeriesAdd"), ("sonarr.test", "Download"), ("sonarr.test", "SeriesDelete"), ("sonarr.test", "EpisodeFileDelete"),
            ("radarr.test", "Grab"), ("radarr.test", "Rename"), ("sonarr.test", "Test"), ("sonarr.test", "Health"),
        })
        {
            var answer = await rig.Running.HookAsync(rig.Ids[host], rig.Secrets[host], $$"""{"eventType":"{{eventType}}"}""");
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            seen.Add((eventType, counter.Triggers));
        }

        Assert.Equal(
        [
            ("MovieAdded", 1), ("Download", 2), ("MovieDelete", 3), ("MovieFileDelete", 4),
            ("SeriesAdd", 5), ("Download", 6), ("SeriesDelete", 7), ("EpisodeFileDelete", 8),
            ("Grab", 8), ("Rename", 8), ("Test", 8), ("Health", 8),
        ], seen);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Running.HookAsync(Guid.CreateVersion7(), rig.Secrets["radarr.test"], """{"eventType":"MovieAdded"}""")).StatusCode);
        Assert.Equal(8, counter.Triggers);

        await rig.TargetAsync(rig.Ids["radarr.test"], ArrKind.Radarr);
        Assert.Equal(9, counter.Triggers);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_ownership_change_triggers_a_resync_and_a_rename_does_not(DatabaseKind kind)
    {
        var counter = new CountingLibrarySync();
        await using var rig = await Rig.StartAsync(postgres, kind, configure: s => s.AddSingleton<IArrLibrarySync>(counter));
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test", target: false);
        async Task Put(string name, string url) => Assert.Equal(HttpStatusCode.OK,
            (await rig.Running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr}", new { name, baseUrl = url, pathMappings = Array.Empty<ArrMapping>() })).StatusCode);

        await Put("Renamed", "http://radarr.test");
        Assert.Equal(0, counter.Triggers);

        rig.Arr.Scenarios["radarr9.test"] = new FakeArrScenario("library");
        await Put("Renamed", "http://radarr9.test");
        Assert.Equal(1, counter.Triggers);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_entry_in_the_queue_shows_its_download_without_any_request_and_drops_with_its_row(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(postgres, kind);
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var untargeted = await rig.InstanceAsync(ArrKind.Radarr, "radarr2.test", target: false);
        var scenario = rig.Scenario("radarr.test");
        scenario.Queue.Add(new JsonObject { ["id"] = 1, ["movieId"] = 101, ["size"] = 1000, ["sizeleft"] = 580, ["estimatedCompletionTime"] = "2026-12-09T13:00:00Z" });
        scenario.Queue.Add(new JsonObject { ["id"] = 2, ["movieId"] = 103, ["size"] = 1000, ["sizeleft"] = 10 });
        await rig.Sync.RunAsync(Ct);
        await rig.SeedAsync(untargeted, 900);
        rig.Arr.Log.Clear();

        var result = await rig.RequestSync.RunAsync(Ct);

        Assert.Equal((0, 0, 0, 0, 0), (result.Resent, result.Available, result.Failed, result.Checked, result.InstancesFailed.Count));
        Assert.Equal(["GET radarr.test/api/v3/queue?page=1&pageSize=100&movieIds=101&movieIds=102"], rig.Arr.Log.Select(r => r.WithHost));
        Assert.Equal([new RequestDownload(radarr, 101, 0.42, new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero))], rig.Downloads.Current);

        Movie(scenario, 101)["monitored"] = false;
        await rig.Sync.RunAsync(Ct);
        Assert.Equal([102], (await rig.RowsAsync()).Select(r => r.Entry));
        rig.Arr.Log.Clear();
        await rig.RequestSync.RunAsync(Ct);

        Assert.Equal(["GET radarr.test/api/v3/queue?page=1&pageSize=100&movieIds=102"], rig.Arr.Log.Select(r => r.WithHost));
        Assert.Empty(rig.Downloads.Current);

        Movie(scenario, 102)["hasFile"] = false;
        await rig.Sync.RunAsync(Ct);
        rig.Arr.Log.Clear();
        Assert.Equal(RequestSyncResult.Idle, await rig.RequestSync.RunAsync(Ct));
        Assert.Empty(rig.Arr.Log);
    }
}
