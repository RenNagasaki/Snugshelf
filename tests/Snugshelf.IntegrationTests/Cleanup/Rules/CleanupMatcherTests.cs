using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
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

    /// <summary>*arr-Fake: Listen aus dem Test, zählt Aufrufe je Methode. Schreibende Methoden braucht der Matcher nie.</summary>
    private sealed class FakeArr : IArrClient
    {
        public List<ArrEntryIds> Entries { get; } = [];

        public Dictionary<int, List<ArrEpisodeInfo>> Episodes { get; } = [];

        public bool Down { get; set; }

        public Dictionary<string, int> Calls { get; } = [];

        private void Count(string name)
        {
            lock (Calls)
                Calls[name] = Calls.GetValueOrDefault(name) + 1;
        }

        public Task<ArrCallResult<IReadOnlyList<ArrEntryIds>>> ListEntriesAsync(Guid instanceId, CancellationToken cancellationToken)
        {
            Count(nameof(ListEntriesAsync));
            return Task.FromResult(Down ? ArrCallResult<IReadOnlyList<ArrEntryIds>>.Fail(ArrCallStatus.Unreachable, "arr.unreachable")
                : ArrCallResult<IReadOnlyList<ArrEntryIds>>.Ok(Entries));
        }

        public Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken)
        {
            Count(nameof(GetEpisodesAsync));
            return Task.FromResult(ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>.Ok(Episodes.GetValueOrDefault(seriesId, [])));
        }

        public Task<ArrCallResult<IReadOnlyList<ArrMonitorState>>> GetMonitoredAsync(Guid instanceId, IReadOnlyList<ArrEntryRef> entries, CancellationToken cancellationToken)
        {
            Count(nameof(GetMonitoredAsync));
            return Task.FromResult(ArrCallResult<IReadOnlyList<ArrMonitorState>>.Ok([.. entries.Select(e => new ArrMonitorState(e, e.SeasonNumber == 1))]));
        }

        public Task<ArrCallResult<ArrEntry>> FindAsync(Guid instanceId, IReadOnlyDictionary<string, string> externalIds, CancellationToken cancellationToken)
        {
            Count(nameof(FindAsync));
            throw new InvalidOperationException("The matcher must not look up items one by one.");
        }

        public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetMovieFilesAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetEpisodeFilesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> DeleteMovieFileAsync(Guid instanceId, int movieFileId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> DeleteEpisodeFileAsync(Guid instanceId, int episodeFileId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> SetMovieMonitoredAsync(Guid instanceId, int movieId, bool monitored, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> SetEpisodesMonitoredAsync(Guid instanceId, IReadOnlyList<int> episodeIds, bool monitored, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> SetSeasonMonitoredAsync(Guid instanceId, int seriesId, int seasonNumber, bool monitored, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> SetSeriesMonitoredAsync(Guid instanceId, int seriesId, bool monitored, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> RemoveMovieAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ArrCallResult<bool>> RemoveSeriesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>
    /// Ownership fake (system boundary, D145): files listed in <see cref="Owners"/> are owned, every other file is <c>None</c>,
    /// or everything is <c>Unknown</c> while <see cref="Unknown"/> is set. Counts the snapshots.
    /// </summary>
    private sealed class FakeOwnership : IArrOwnership
    {
        public Dictionary<string, ArrOwnership> Owners { get; } = new(StringComparer.Ordinal);

        public bool Unknown { get; set; }

        /// <summary>Monitored flag per (instance, entry) as the snapshot's bulk call reports it.</summary>
        public Dictionary<(Guid Instance, int Entry), bool> Monitored { get; } = [];

        public int Loads { get; private set; }

        public Task<IArrOwnershipSnapshot> LoadAsync(ContentKind content, CancellationToken cancellationToken)
        {
            Loads++;
            return Task.FromResult<IArrOwnershipSnapshot>(new Snapshot(this, content));
        }

        public Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        private sealed class Snapshot(FakeOwnership owner, ContentKind content) : IArrOwnershipSnapshot
        {
            public ContentKind Content => content;

            public bool Complete => !owner.Unknown;

            public IReadOnlyList<ArrOwnershipInstanceInfo> Instances =>
                [.. owner.Owners.Values.Select(o => o.InstanceId).OfType<Guid>().Distinct().Select(i => new ArrOwnershipInstanceInfo(i, "fake", ArrInstanceState.Ok))];

            public bool? IsMonitored(Guid instanceId, int entryId) =>
                owner.Monitored.TryGetValue((instanceId, entryId), out var monitored) ? monitored : null;

            public Task<IReadOnlyList<ArrOwnership>> ResolveAsync(IReadOnlyList<ArrOwnershipQuery> queries, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<ArrOwnership>>([.. queries.Select(q => owner.Unknown ? ArrOwnership.Unknown : owner.Owners.GetValueOrDefault(q.LocalPath, ArrOwnership.None))]);
        }
    }

    private sealed record Harness(ItemHost Host, QueryCounter Queries, FakeSessions Sessions, FakeArr Arr, FakeOwnership Ownership) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<Harness> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var queries = new QueryCounter();
        var sessions = new FakeSessions();
        var arr = new FakeArr();
        var ownership = new FakeOwnership();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(),
                sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), queries)));
            s.AddSingleton<IActiveSessions>(sessions);
            s.AddSingleton<IArrClient>(arr);
            s.AddSingleton<IArrOwnership>(ownership);
        });
        return new Harness(host, queries, sessions, arr, ownership);
    }

    /// <summary>A service row with the point <c>media-manager</c>; the built-in *arr manager answers for it through the fakes.</summary>
    private static async Task<Guid> ManagerRowAsync(ItemHost host, string addonId, string kind)
    {
        var row = new ExternalService
        {
            AddonId = addonId, Kind = kind, Name = kind, BaseUrl = $"http://{kind}.test/", SecretEncrypted = "x", Points = "media-manager",
            CreatedAt = DateTimeOffset.UtcNow,
        };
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
        var instance = await ManagerRowAsync(host, ArrAddon.AddonId, ArrAddon.Sonarr);
        var episodes = new List<Item>();
        foreach (var (title, tvdb, arrId) in new[] { ("A", "100", 1), ("B", "200", 2) })
        {
            var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, title);
            var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, title + " S1", show.Id, index: 1);
            for (var n = 1; n <= 3; n++)
            {
                var file = Path.Combine(folder, title, $"{title} E{n}.mkv");
                episodes.Add(await host.AddItemAsync(shows.Id, VideoKinds.Episode, $"{title} E{n}", season.Id, file, index: n));
                harness.Ownership.Owners[file] = ArrOwnership.Owned(instance, arrId);
            }
            await using var db = await host.ContextAsync();
            db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = tvdb });
            await db.SaveChangesAsync(Ct);
            harness.Arr.Entries.Add(new ArrEntryIds(ArrEntryKind.Series, arrId, true, null, int.Parse(tvdb, System.Globalization.CultureInfo.InvariantCulture), null));
            // Nur Episode 2 jeder Serie ist noch überwacht.
            harness.Arr.Episodes[arrId] = [.. Enumerable.Range(1, 3).Select(e => new ArrEpisodeInfo(arrId * 10 + e, 1, e, null, e == 2))];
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
        Assert.Equal(1, harness.Ownership.Loads);
        Assert.Equal(2, harness.Arr.Calls[nameof(IArrClient.GetEpisodesAsync)]);
        Assert.False(harness.Arr.Calls.ContainsKey(nameof(IArrClient.ListEntriesAsync)));
        Assert.False(harness.Arr.Calls.ContainsKey(nameof(IArrClient.FindAsync)));

        // Staffeln: Monitored-Stand über GetMonitoredAsync, one call for both series of the instance (Fake: Staffel 1 überwacht → kein Treffer).
        var seasons = await host.Matcher().MatchAsync(new CleanupRule { Id = rule.Id, Name = "s", NameKey = "S", Scope = CleanupScope.Season, Conditions = rule.Conditions }, null, Ct);
        Assert.Empty(seasons);
        Assert.Equal(1, harness.Arr.Calls[nameof(IArrClient.GetMonitoredAsync)]);

        // Owner cannot be told (instance not reachable): unbekannt, kein Treffer.
        harness.Ownership.Unknown = true;
        Assert.Empty(await host.Matcher().MatchAsync(rule, null, Ct));
        // No file owned at all: not monitored, every episode matches.
        harness.Ownership.Unknown = false;
        harness.Ownership.Owners.Clear();
        Assert.Equal(episodes.Select(e => e.Id).Order(), (await host.Matcher().MatchAsync(rule, null, Ct)).Select(m => m.ItemId).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_manager_row_without_its_manager_makes_monitored_unknown_for_every_title(DatabaseKind kind)
    {
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, 2);
        var radarr = await ManagerRowAsync(host, ArrAddon.AddonId, ArrAddon.Radarr);
        harness.Ownership.Owners[$"/media/{films[0].Title}.mkv"] = ArrOwnership.Owned(radarr, 1);
        harness.Ownership.Monitored[(radarr, 1)] = false;
        var notMonitored = await StoreAsync(host, Rule(conditions: And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false))),
            movies.Id);
        var monitoredRule = Rule(conditions: And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, true)));
        monitoredRule.Name = "m";
        monitoredRule.NameKey = "M";
        var monitored = await StoreAsync(host, monitoredRule, movies.Id);

        // The owned film is not monitored, the other one is owned by nobody: both match.
        Assert.Equal(films.Select(f => f.Id).Order(), (await host.Matcher().MatchAsync(notMonitored, null, Ct)).Select(m => m.ItemId).Order());
        Assert.Equal(1, harness.Ownership.Loads);

        // A media manager row of an addon that is not loaded: every film is unknown, even the one radarr owns.
        await ManagerRowAsync(host, "org.example.gone", "vault");
        Assert.Empty(await host.Matcher().MatchAsync(notMonitored, null, Ct));
        Assert.Empty(await host.Matcher().MatchAsync(monitored, null, Ct));
        var preview = await host.Matcher().EvaluateAsync(new CleanupRuleShape(notMonitored, CleanupConditions.Parse(notMonitored.Conditions), [movies.Id], []),
            null, _ => true, Ct);
        Assert.Equal(films.Select(f => (f.Id, true, false)).Order(), preview.Select(e => (e.Unit.Item.Id, e.Verdict.Unknown, e.Verdict.Matched)).Order());
        // No snapshot is loaded for a content kind that cannot be told.
        Assert.Equal(1, harness.Ownership.Loads);
        Assert.Empty(harness.Arr.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Five_thousand_items_and_ten_users_need_no_query_per_item(DatabaseKind kind)
    {
        const int Items = 5_000;
        await using var harness = await StartAsync(kind, postgres);
        var host = harness.Host;
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, Items);
        await ManagerRowAsync(host, ArrAddon.AddonId, ArrAddon.Radarr);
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
        Assert.Equal(1, harness.Ownership.Loads);
        Assert.Empty(harness.Arr.Calls);
    }
}
