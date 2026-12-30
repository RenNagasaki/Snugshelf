using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Registries;
using Snugshelf.Integrations.Sync;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>
/// <see cref="CleanupMatcher"/> gegen die echte DB (beide Provider): <c>itemIds</c>, Admin-Schutz gesperrter und gelöschter
/// Admins, aktive gegen ruhende Session, <c>inArrMonitored</c> gebündelt (Re-Review R-M5) und die Last 5.000 Items × 10 User.
/// </summary>
public sealed class CleanupMatcherTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Zählt Abfragen, solange <see cref="Counting"/> gesetzt ist.</summary>
    private sealed class QueryCounter : DbCommandInterceptor
    {
        private int _count;

        public volatile bool Counting;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting)
                Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FakeSessions : IActiveSessions
    {
        public List<ActiveSession> Open { get; } = [];

        public IReadOnlyList<ActiveSession> Snapshot() => Open;

        public ActiveSession? Find(Guid sessionId) => Open.FirstOrDefault(s => s.SessionId == sessionId);
    }

    private sealed record Harness(ItemHost Host, QueryCounter Queries, FakeSessions Sessions, FakeArrHandler Arr) : IAsyncDisposable
    {
        public FakeArrScenario Scenario => Arr.Scenario!;

        /// <summary>The *arr requests since the last call, in ordinal order.</summary>
        public List<string> TakeArrRequests()
        {
            List<string> requests = [.. Arr.Log.Select(r => r.WithHost).Order(StringComparer.Ordinal)];
            Arr.Log.Clear();
            return requests;
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<Harness> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var queries = new QueryCounter();
        var sessions = new FakeSessions();
        var arr = new FakeArrHandler { Scenario = new FakeArrScenario("none") };
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(),
                sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), queries)));
            s.AddSingleton<IActiveSessions>(sessions);
            s.UseArr(arr);
            s.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
        });
        return new Harness(host, queries, sessions, arr);
    }

    /// <summary>A service row with the point <c>media-manager</c> of an addon that is not loaded.</summary>
    private static Task<Guid> GoneManagerRowAsync(ItemHost host) => AddRowAsync(host, new ExternalService
    {
        AddonId = "org.example.gone", Kind = "vault", Name = "vault", BaseUrl = "http://vault.test/", SecretEncrypted = "x", Points = "media-manager",
        CreatedAt = DateTimeOffset.UtcNow,
    });

    /// <summary>An *arr row at <c>http://{kind}.test</c> with the point <c>media-manager</c> and one path mapping.</summary>
    private static Task<Guid> ArrRowAsync(ItemHost host, ArrApp app, string from, string to)
    {
        var row = ArrRows.Service(app, app.KindKey(), $"http://{app.KindKey()}.test/", DateTimeOffset.UtcNow,
            ArrRows.ProtectApiKey(host.Host.Services, FakeArrHandler.ApiKey));
        row.Points = "media-manager";
        row.Settings = ArrRows.ServiceSettings(false, new ArrMapping(from, to));
        return AddRowAsync(host, row);
    }

    private static async Task<Guid> AddRowAsync(ItemHost host, ExternalService row)
    {
        await using var db = await host.ContextAsync();
        db.ExternalServices.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    private static CleanupRule Rule(CleanupScope scope = CleanupScope.Movie, CleanupConditionNode? conditions = null) => new()
    {
        Name = "r", NameKey = "R", Scope = scope, Action = CleanupAction.NotifyOnly, Conditions = CleanupConditions.Write(conditions ?? And(AddedOver(30))),
    };

    private static async Task<CleanupRule> StoreAsync(ItemHost host, CleanupRule rule, params Guid[] libraries)
    {
        await using var db = await host.ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.AddRange(libraries.Select(l => new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = l }));
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_ids_limit_the_check_and_locked_keeps_of_disabled_or_deleted_admins_still_hold(DatabaseKind kind)
    {
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, 4);
        var rule = await StoreAsync(host, Rule(), movies.Id);

        var only = await host.Matcher().MatchAsync(rule, [films[2].Id, Guid.CreateVersion7()], Ct);
        Assert.Equal([films[2].Id], only.Select(m => m.ItemId));
        Assert.Equal([CleanupConditionFields.AddedDaysAgo], only[0].Reasons);
        Assert.Equal((1_000L, movies.Id), (only[0].Bytes, only[0].LibraryId));

        var disabledAdmin = await host.AddUserAsync(UserRole.Admin);
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == disabledAdmin).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
            db.KeepMarks.Add(new KeepMark { ItemId = films[0].Id, UserId = disabledAdmin, Locked = true, CreatedAt = DateTimeOffset.UtcNow });
            db.KeepMarks.Add(new KeepMark { ItemId = films[1].Id, UserId = SystemUsers.DeletedId, Locked = true, CreatedAt = DateTimeOffset.UtcNow });
            // Eine normale Markierung eines gesperrten Users zählt nicht.
            db.KeepMarks.Add(new KeepMark { ItemId = films[3].Id, UserId = disabledAdmin, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }
        var all = await host.Matcher().MatchAsync(rule, null, Ct);
        Assert.Equal(new[] { films[2].Id, films[3].Id }.Order(), all.Select(m => m.ItemId).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Active_sessions_hold_items_dormant_ones_do_not(DatabaseKind kind)
    {
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, 3);
        var rule = await StoreAsync(host, Rule(), movies.Id);
        var now = DateTimeOffset.UtcNow;
        ActiveSession Session(Guid itemId, SessionState state) => new(Guid.CreateVersion7(), host.AdminId, Guid.CreateVersion7(), itemId, Guid.CreateVersion7(),
            default!, false, 0, now, now, state == SessionState.Dormant ? now : null, state);
        harness.Sessions.Open.Add(Session(films[0].Id, SessionState.Active));
        harness.Sessions.Open.Add(Session(films[1].Id, SessionState.Dormant));
        // Fortschritt vor zwei Tagen (ActivePlaybackDays 7) hält ebenfalls.
        var user = await host.AddActiveUserAsync(movies.Id);
        await host.WatchAsync([(user, films[2].Id)], daysAgo: 2);

        var matches = await host.Matcher().MatchAsync(rule, null, Ct);
        Assert.Equal([films[1].Id], matches.Select(m => m.ItemId));
        rule.ActivePlaybackDays = 1;
        Assert.Equal(new[] { films[1].Id, films[2].Id }.Order(), (await host.Matcher().MatchAsync(rule, null, Ct)).Select(m => m.ItemId).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arr_monitored_asks_the_owner_once_per_series_and_once_per_instance_for_seasons(DatabaseKind kind)
    {
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var folder = host.Folder("shows");
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        await ArrRowAsync(host, ArrApp.Sonarr, "/tv", folder);
        var episodes = new List<Item>();
        foreach (var (title, tvdb, arrId) in new[] { ("A", "100", 1), ("B", "200", 2) })
        {
            var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, title);
            var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, title + " S1", show.Id, index: 1);
            for (var n = 1; n <= 3; n++)
            {
                var file = Path.Combine(folder, title, $"{title} E{n}.mkv");
                episodes.Add(await host.AddItemAsync(shows.Id, VideoKinds.Episode, $"{title} E{n}", season.Id, file, index: n));
            }
            await using var db = await host.ContextAsync();
            db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = tvdb });
            await db.SaveChangesAsync(Ct);
            harness.Scenario.Series.Add(new JsonObject
            {
                ["id"] = arrId, ["title"] = title, ["path"] = $"/tv/{title}", ["tvdbId"] = int.Parse(tvdb, System.Globalization.CultureInfo.InvariantCulture),
                ["monitored"] = true, ["seasons"] = new JsonArray(new JsonObject { ["seasonNumber"] = 1, ["monitored"] = true }),
            });
            // Only episode 2 of each series is still monitored.
            for (var n = 1; n <= 3; n++)
            {
                harness.Scenario.Episodes.Add(new JsonObject
                {
                    ["id"] = arrId * 10 + n, ["seriesId"] = arrId, ["seasonNumber"] = 1, ["episodeNumber"] = n, ["episodeFileId"] = 0, ["monitored"] = n == 2,
                });
            }
        }
        await using (var db = await host.ContextAsync())
        {
            // AddItemAsync setzt AddedAt auf jetzt: für addedDaysAgo nach hinten legen.
            await db.Items.Where(i => i.LibraryId == shows.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, DateTimeOffset.UtcNow.AddDays(-100)), Ct);
        }
        var rule = await StoreAsync(host, Rule(CleanupScope.Episode, And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false))),
            shows.Id);

        var matches = await host.Matcher().MatchAsync(rule, null, Ct);
        Assert.Equal(episodes.Where(e => !e.Title.EndsWith("E2", StringComparison.Ordinal)).Select(e => e.Id).Order(), matches.Select(m => m.ItemId).Order());
        // One bulk call and one episode list per series, no lookup of a single title.
        Assert.Equal(
            ["GET sonarr.test/api/v3/episode?seriesId=1", "GET sonarr.test/api/v3/episode?seriesId=2", "GET sonarr.test/api/v3/series"],
            harness.TakeArrRequests());

        // Season flags come from the series resource, one request per series; season 1 is monitored, so nothing matches.
        var seasons = await host.Matcher().MatchAsync(new CleanupRule { Id = rule.Id, Name = "s", NameKey = "S", Scope = CleanupScope.Season, Conditions = rule.Conditions }, null, Ct);
        Assert.Empty(seasons);
        Assert.Equal(["GET sonarr.test/api/v3/series", "GET sonarr.test/api/v3/series/1", "GET sonarr.test/api/v3/series/2"], harness.TakeArrRequests());

        // Owner cannot be told (instance not reachable): unbekannt, kein Treffer.
        harness.Arr.DownHosts["sonarr.test"] = true;
        Assert.Empty(await host.Matcher().MatchAsync(rule, null, Ct));
        // No file owned at all: not monitored, every episode matches.
        harness.Arr.DownHosts.Clear();
        harness.Scenario.Series.Clear();
        Assert.Equal(episodes.Select(e => e.Id).Order(), (await host.Matcher().MatchAsync(rule, null, Ct)).Select(m => m.ItemId).Order());
    }

    /// <summary>Owns every file below <c>/{service name}/{entry}/</c>, monitors episode 2 only and keeps the asked references per call.</summary>
    private sealed class ShelfManager : IBuiltInMediaManager
    {
        public const string Addon = "org.example.shelf";

        public List<(Guid ServiceId, IReadOnlyList<ManagerMonitorRef> References)> Asked { get; } = [];

        public string AddonId => Addon;

        public string Kind => "shelf";

        public IReadOnlyList<string> ContentKinds => [ServiceRules.Series];

        public IReadOnlyList<ManagerActionKind> ActionKinds => [];

        public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind, IReadOnlyList<ManagerLibrary> libraries,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) =>
            Task.FromResult<IOwnershipSnapshot>(new ShelfSnapshot(services, Asked));

        public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ShelfSnapshot(IReadOnlyList<ServiceRecord> services, List<(Guid ServiceId, IReadOnlyList<ManagerMonitorRef> References)> asked) : IOwnershipSnapshot
    {
        public bool Complete => true;

        public IReadOnlyList<ManagerServiceState> Services { get; } = [.. services.Select(s => new ManagerServiceState(s.Id, true))];

        public Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OwnershipResult>>([.. queries.Select(q => q.LocalPath.Split('/')).Select(p =>
                OwnershipResult.Owned(services.Single(s => s.Name == p[^3]).Id, p[^2]))]);

        public bool? IsMonitored(Guid serviceId, string entryKey) => throw new NotSupportedException();

        public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
            CancellationToken cancellationToken)
        {
            asked.Add((serviceId, references));
            return Task.FromResult(ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok([.. references.Select(r => new ManagerMonitorState(r, r.EpisodeNumber == 2))]));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_asks_a_manager_once_per_service_for_the_episodes_of_every_series(DatabaseKind kind)
    {
        var manager = new ShelfManager();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IBuiltInMediaManager>(manager));
        var folder = host.Folder("shows");
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var services = new Dictionary<string, Guid>();
        foreach (var name in new[] { "left", "right" })
        {
            services[name] = await AddRowAsync(host, new ExternalService
            {
                AddonId = ShelfManager.Addon, Kind = "shelf", Name = name, BaseUrl = $"http://{name}.test/", SecretEncrypted = "x", Points = "media-manager",
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }
        var unmonitored = new List<Guid>();
        foreach (var (service, entry) in new[] { ("left", "a"), ("left", "b"), ("left", "c"), ("right", "d") })
        {
            var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, entry);
            var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, entry + " S1", show.Id, index: 1);
            for (var n = 1; n <= 2; n++)
            {
                var episode = await host.AddItemAsync(shows.Id, VideoKinds.Episode, $"{entry} E{n}", season.Id, Path.Combine(folder, service, entry, $"E{n}.mkv"), index: n);
                if (n == 1)
                    unmonitored.Add(episode.Id);
            }
        }
        var rule = await StoreAsync(host, Rule(CleanupScope.Episode, Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false)), shows.Id);

        var matches = await host.Matcher().MatchAsync(rule, null, Ct);

        Assert.Equal(unmonitored.Order(), matches.Select(m => m.ItemId).Order());
        Assert.Equal(
            new[] { ("left", "a-1-1 a-1-2 b-1-1 b-1-2 c-1-1 c-1-2"), ("right", "d-1-1 d-1-2") },
            manager.Asked.Select(a => (services.Single(s => s.Value == a.ServiceId).Key, References(a.References))).Order());

        static string References(IEnumerable<ManagerMonitorRef> references) =>
            string.Join(' ', references.Select(r => $"{r.EntryKey}-{r.SeasonNumber}-{r.EpisodeNumber}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_manager_row_without_its_manager_makes_monitored_unknown_for_every_title(DatabaseKind kind)
    {
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var folder = host.Folder("movies");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var films = await host.AddMoviesAsync(movies.Id, 2, folder: folder);
        await ArrRowAsync(host, ArrApp.Radarr, "/movies", folder);
        harness.Scenario.Movies.Add(new JsonObject
        {
            ["id"] = 1, ["title"] = films[0].Title, ["path"] = $"/movies/{films[0].Title}", ["hasFile"] = true, ["movieFileId"] = 11, ["monitored"] = false,
        });
        harness.Scenario.MovieFiles.Add(new JsonObject { ["id"] = 11, ["movieId"] = 1, ["path"] = $"/movies/{films[0].Title}.mkv", ["size"] = 1_000 });
        var notMonitored = await StoreAsync(host, Rule(conditions: And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false))),
            movies.Id);
        var monitoredRule = Rule(conditions: And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, true)));
        monitoredRule.Name = "m";
        monitoredRule.NameKey = "M";
        var monitored = await StoreAsync(host, monitoredRule, movies.Id);

        // The owned film is not monitored, the other one is owned by nobody: both match.
        Assert.Equal(films.Select(f => f.Id).Order(), (await host.Matcher().MatchAsync(notMonitored, null, Ct)).Select(m => m.ItemId).Order());
        Assert.Equal(["GET radarr.test/api/v3/movie"], harness.TakeArrRequests());

        // A media manager row of an addon that is not loaded: every film is unknown, even the one radarr owns.
        await GoneManagerRowAsync(host);
        Assert.Empty(await host.Matcher().MatchAsync(notMonitored, null, Ct));
        Assert.Empty(await host.Matcher().MatchAsync(monitored, null, Ct));
        var preview = await host.Matcher().EvaluateAsync(new CleanupRuleShape(notMonitored, CleanupConditions.Parse(notMonitored.Conditions), [movies.Id], []),
            null, _ => true, Ct);
        Assert.Equal(films.Select(f => (f.Id, true, false)).Order(), preview.Select(e => (e.Unit.Item.Id, e.Verdict.Unknown, e.Verdict.Matched)).Order());
        // No snapshot is loaded for a content kind that cannot be told.
        Assert.Empty(harness.TakeArrRequests());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Five_thousand_items_and_ten_users_need_no_query_per_item(DatabaseKind kind)
    {
        const int Items = 5_000;
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var folder = host.Folder("movies");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var films = await host.AddMoviesAsync(movies.Id, Items);
        await ArrRowAsync(host, ArrApp.Radarr, "/movies", folder);
        var users = new List<Guid>();
        for (var n = 0; n < 10; n++)
            users.Add(await host.AddActiveUserAsync(movies.Id));
        // Alle haben die geraden Filme gesehen, einer fehlt bei jedem zehnten davon.
        await host.WatchAsync(films.Where((_, i) => i % 2 == 0).SelectMany((f, i) => users.Skip(i % 5 == 0 ? 1 : 0).Select(u => (u, f.Id))));
        var rule = await StoreAsync(host, Rule(conditions: And(WatchedByAll(), AddedOver(30),
            Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false))), movies.Id);

        harness.Queries.Counting = true;
        var matches = await host.Matcher().MatchAsync(rule, null, Ct);
        harness.Queries.Counting = false;

        // Gerade Filme: 2.500, davon fehlt bei jedem fünften einer (500): 2.000 Treffer, no instance owns a file = nicht überwacht.
        Assert.Equal(2_000, matches.Count);
        Assert.All(matches, m => Assert.Empty(m.WaitingFor));
        var batches = (Items + CleanupMatcher.BatchSize - 1) / CleanupMatcher.BatchSize;
        Assert.InRange(harness.Queries.Count, batches, 15 * batches + 30);
        // One snapshot for the whole call, no call per item and no monitored list without an owner.
        Assert.Equal(["GET radarr.test/api/v3/movie"], harness.TakeArrRequests());
    }
}
