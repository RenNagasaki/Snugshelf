using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Paths;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.Integrations.Tests;

/// <summary>
/// The built-in *arr media manager over today's *arr code (plan <c>m8-ext-requests-managers</c> T6a): ownership changes
/// as parsed settings, *arr ids as decimal text keys, the unmonitor duty per scope, the unmonitor and entry removal rules
/// and the coverage restricted to the given services.
/// </summary>
public sealed class ArrMediaManagerTests
{
    private static readonly Guid Service = Guid.Parse("0193a000-0000-7000-8000-000000000001");

    private static readonly Guid Other = Guid.Parse("0193a000-0000-7000-8000-000000000002");

    private static readonly FakeArrClient.Episode[] Show41 =
    [
        new(401, 1, 1, 411, false),
        new(402, 1, 2, 412, true),
        new(403, 1, 3, 412, false),
        new(404, 2, 1, null, true),
    ];

    private static readonly ArrFile[] Show41Files =
    [
        new(411, 41, "/tv/s1e1.mkv", "/srv/tv/s1e1.mkv", 100, 1),
        new(412, 41, "/tv/s1e2-3.mkv", "/srv/tv/s1e2-3.mkv", 200, 1),
        new(421, 41, "/tv/s2e9.mkv", "/srv/tv/s2e9.mkv", 300, 2),
    ];

    private static ServiceRecord Record(string kind, string settings = "{}", Guid? id = null) =>
        new(id ?? Service, kind, "Main", "http://arr.example.org", settings, [ServiceRules.RequestBackend, ServiceRules.MediaManager], true, false, 1);

    private static ArrMediaManager Manager(ArrKind kind, FakeArrClient arr, FakeOwnership? ownership = null) =>
        new(kind, ownership ?? new FakeOwnership(), arr, new FakeDates());

    [Fact]
    public void A_changed_path_mapping_or_entry_removal_changes_ownership()
    {
        var manager = Manager(ArrKind.Radarr, new FakeArrClient());
        var before = new ArrServiceSettings { PathMappings = [new PathMapping("/movies", "/srv/movies")] }.Write();
        var mapping = new ArrServiceSettings { PathMappings = [new PathMapping("/movies", "/srv/films")] }.Write();
        var removal = new ArrServiceSettings { PathMappings = [new PathMapping("/movies", "/srv/movies")], RemoveEntryAfterDelete = true }.Write();

        Assert.True(manager.IsOwnershipChange(before, mapping));
        Assert.True(manager.IsOwnershipChange(before, removal));
    }

    [Fact]
    public void Reordered_keys_with_equal_values_and_unknown_keys_are_no_ownership_change()
    {
        var manager = Manager(ArrKind.Sonarr, new FakeArrClient());
        const string before = """{"pathMappings":[{"from":"/tv","to":"/srv/tv"}],"removeEntryAfterDelete":true}""";
        const string reordered = """{ "removeEntryAfterDelete" : true, "pathMappings" : [ { "to" : "/srv/tv", "from" : "/tv" } ], "note" : "x" }""";

        Assert.False(manager.IsOwnershipChange(before, reordered));
    }

    [Fact]
    public void Each_kind_names_its_service_kind_content_kind_and_the_four_unmonitor_actions()
    {
        var radarr = Manager(ArrKind.Radarr, new FakeArrClient());
        var sonarr = Manager(ArrKind.Sonarr, new FakeArrClient());

        Assert.Equal(("snugshelf.arr", "radarr", "movie"), (radarr.AddonId, radarr.Kind, Assert.Single(radarr.ContentKinds)));
        Assert.Equal(("snugshelf.arr", "sonarr", "series"), (sonarr.AddonId, sonarr.Kind, Assert.Single(sonarr.ContentKinds)));
        Assert.Equal(
            [("unmonitor-movie", "Movie"), ("unmonitor-episode", "Episode"), ("unmonitor-season", "Season"), ("unmonitor-series", "Series")],
            sonarr.ActionKinds.Select(a => (a.Kind, a.AuditDetailName)));
        Assert.All(sonarr.ActionKinds, a => Assert.True(ServiceRules.IsValidActionKind(a.Kind) && ServiceRules.IsValidAuditDetailName(a.AuditDetailName)));
    }

    [Fact]
    public void AddArrMediaManager_registers_sonarr_then_radarr()
    {
        var services = new ServiceCollection()
            .AddSingleton<IArrOwnership>(new FakeOwnership())
            .AddSingleton<IArrClient>(new FakeArrClient())
            .AddSingleton<IArrDateAdded>(new FakeDates())
            .AddArrMediaManager();
        using var provider = services.BuildServiceProvider();

        Assert.Equal(["sonarr", "radarr"], provider.GetServices<IBuiltInMediaManager>().Select(m => m.Kind));
    }

    [Fact]
    public async Task Owned_results_carry_the_ids_as_decimal_text_and_keys_parse_back()
    {
        var inner = new FakeSnapshot
        {
            Results = [ArrOwnership.Owned(Service, 2147483647, 7), ArrOwnership.Owned(Service, 31), ArrOwnership.None, ArrOwnership.Ambiguous, ArrOwnership.Unknown],
            Monitored = { [(Service, 31)] = true },
        };
        var snapshot = new ArrMediaManagerSnapshot(inner, new FakeArrClient());

        var results = await snapshot.ResolveAsync([new OwnershipQuery("/srv/a.mkv", new Dictionary<string, string> { ["tmdb"] = "603" })],
            CancellationToken.None);

        Assert.Equal(
            [(OwnershipStatus.Owned, "2147483647", "7"), (OwnershipStatus.Owned, "31", null), (OwnershipStatus.None, null, null),
                (OwnershipStatus.Ambiguous, null, null), (OwnershipStatus.Unknown, null, null)],
            results.Select(r => (r.Status, r.EntryKey, r.FileKey)));
        Assert.Equal(("/srv/a.mkv", "603"), (inner.Queries.Single().LocalPath, inner.Queries.Single().ExternalIds["tmdb"]));
        Assert.Equal(ArrKeys.Format(31), results[1].EntryKey);
        Assert.True(snapshot.IsMonitored(Service, results[1].EntryKey!));
        Assert.Null(snapshot.IsMonitored(Service, "abc"));
    }

    [Fact]
    public void Snapshot_services_report_why_an_instance_did_not_answer()
    {
        var inner = new FakeSnapshot
        {
            Instances =
            [
                new ArrOwnershipInstanceInfo(Service, "A", ArrInstanceState.Ok),
                new ArrOwnershipInstanceInfo(Other, "B", ArrInstanceState.KeyUnreadable),
            ],
        };

        var snapshot = new ArrMediaManagerSnapshot(inner, new FakeArrClient());

        Assert.Equal([new ManagerServiceState(Service, true), new ManagerServiceState(Other, false, "arr.api_key_unreadable")], snapshot.Services);
    }

    [Fact]
    public async Task A_file_key_is_deleted_as_its_arr_file_id_and_a_non_numeric_key_is_not_found()
    {
        var arr = new FakeArrClient();
        var radarr = Manager(ArrKind.Radarr, arr);
        var sonarr = Manager(ArrKind.Sonarr, arr);

        var movie = await radarr.DeleteFileAsync(Record("radarr"), "31", "311", CancellationToken.None);
        var episode = await sonarr.DeleteFileAsync(Record("sonarr"), "41", "412", CancellationToken.None);
        var invalid = await sonarr.DeleteFileAsync(Record("sonarr"), "41", "x", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Ok, true), (movie.Status, movie.Value));
        Assert.Equal(ManagerCallStatus.Ok, episode.Status);
        Assert.Equal((ManagerCallStatus.EntryNotFound, "arr.entry_not_found"), (invalid.Status, invalid.Code));
        Assert.Equal(["DeleteMovieFile 311", "DeleteEpisodeFile 412"], arr.Calls);
    }

    [Fact]
    public async Task A_delete_of_a_file_arr_no_longer_knows_is_not_found_and_an_outage_is_unavailable()
    {
        var arr = new FakeArrClient { Delete = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound) };
        var gone = await Manager(ArrKind.Radarr, arr).DeleteFileAsync(Record("radarr"), "31", "311", CancellationToken.None);
        arr.Delete = ArrCallResult<bool>.Fail(ArrCallStatus.Unreachable, "arr.unreachable");
        var down = await Manager(ArrKind.Radarr, arr).DeleteFileAsync(Record("radarr"), "31", "311", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.EntryNotFound, "arr.entry_not_found"), (gone.Status, gone.Code));
        Assert.Equal((ManagerCallStatus.Unavailable, "arr.unreachable"), (down.Status, down.Code));
    }

    [Fact]
    public void The_unmonitor_level_follows_the_scope_and_the_kind()
    {
        Assert.Equal(ArrUnmonitorKind.Movie, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Entry));
        Assert.Equal(ArrUnmonitorKind.Series, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Entry));
        Assert.Equal(ArrUnmonitorKind.Season, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Season(1)));
        Assert.Equal(ArrUnmonitorKind.Episode, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Episode(1, 2)));
        Assert.Null(ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Season(1)));
        Assert.Null(ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Episode(1, 2)));
    }

    [Fact]
    public async Task A_movie_entry_lists_its_files_with_the_movie_unmonitor()
    {
        var arr = new FakeArrClient { MovieFiles = [new ArrFile(311, 31, "/movies/a.mkv", "/srv/movies/a.mkv", 1234, null), new ArrFile(312, 31, "/x/b.mkv", null, 5, null)] };

        var result = await Manager(ArrKind.Radarr, arr).GetEntryFilesAsync(Record("radarr"), "31", ManagerScope.Entry, CancellationToken.None);

        Assert.Equal([new ManagerFile("311", "/srv/movies/a.mkv", 1234, null), new ManagerFile("312", null, 5, null)], result.Value!.Files);
        Assert.Equal(new ManagerPendingAction("unmonitor-movie", """{"movieId":31}"""), result.Value.PendingAction);
        Assert.Equal(["GetMovieFiles 31"], arr.Calls);
    }

    [Fact]
    public async Task A_series_entry_lists_every_file_without_reading_episodes()
    {
        var arr = new FakeArrClient { EpisodeFiles = Show41Files, Episodes = Show41 };

        var result = await Manager(ArrKind.Sonarr, arr).GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Entry, CancellationToken.None);

        Assert.Equal(["411", "412", "421"], result.Value!.Files.Select(f => f.FileKey));
        Assert.Equal(new ManagerPendingAction("unmonitor-series", """{"seriesId":41}"""), result.Value.PendingAction);
        Assert.Equal(["GetEpisodeFiles 41"], arr.Calls);
    }

    [Fact]
    public async Task A_season_keeps_its_files_and_unmonitors_its_episodes_and_flag()
    {
        var arr = new FakeArrClient { EpisodeFiles = Show41Files, Episodes = Show41 };

        var result = await Manager(ArrKind.Sonarr, arr).GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Season(1), CancellationToken.None);

        Assert.Equal([new ManagerFile("411", "/srv/tv/s1e1.mkv", 100, 1), new ManagerFile("412", "/srv/tv/s1e2-3.mkv", 200, 1)], result.Value!.Files);
        Assert.Equal(new ManagerPendingAction("unmonitor-season", """{"seriesId":41,"seasonNumber":1,"episodeIds":[401,402,403]}"""),
            result.Value.PendingAction);
    }

    [Fact]
    public async Task An_episode_in_a_multi_episode_file_unmonitors_every_episode_of_that_file()
    {
        var arr = new FakeArrClient { EpisodeFiles = Show41Files, Episodes = Show41 };

        var result = await Manager(ArrKind.Sonarr, arr).GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Episode(1, 2), CancellationToken.None);

        Assert.Equal(["412"], result.Value!.Files.Select(f => f.FileKey));
        Assert.Equal(new ManagerPendingAction("unmonitor-episode", """{"seriesId":41,"episodeIds":[402,403]}"""), result.Value.PendingAction);
    }

    [Fact]
    public async Task An_unknown_episode_a_scope_that_does_not_fit_or_a_gone_entry_is_not_found_and_an_outage_unavailable()
    {
        var arr = new FakeArrClient { EpisodeFiles = Show41Files, Episodes = Show41 };
        var sonarr = Manager(ArrKind.Sonarr, arr);

        var episode = await sonarr.GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Episode(3, 1), CancellationToken.None);
        var scope = await Manager(ArrKind.Radarr, arr).GetEntryFilesAsync(Record("radarr"), "31", ManagerScope.Season(1), CancellationToken.None);
        arr.Fail = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound);
        var gone = await sonarr.GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Season(1), CancellationToken.None);
        arr.Fail = ArrCallResult<bool>.Fail(ArrCallStatus.Unauthorized, "arr.unauthorized");
        var down = await sonarr.GetEntryFilesAsync(Record("sonarr"), "41", ManagerScope.Season(1), CancellationToken.None);

        Assert.Equal(ManagerCallStatus.EntryNotFound, episode.Status);
        Assert.Equal(ManagerCallStatus.EntryNotFound, scope.Status);
        Assert.Equal((ManagerCallStatus.EntryNotFound, "arr.entry_not_found"), (gone.Status, gone.Code));
        Assert.Equal((ManagerCallStatus.Unavailable, "arr.unauthorized"), (down.Status, down.Code));
    }

    [Fact]
    public async Task A_season_unmonitor_sets_its_episodes_then_the_season_flag()
    {
        var arr = new FakeArrClient();

        var result = await Manager(ArrKind.Sonarr, arr).RunActionAsync(Record("sonarr"), "unmonitor-season",
            """{"seriesId":41,"seasonNumber":1,"episodeIds":[401,402]}""", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Ok, true), (result.Status, result.Value));
        Assert.Equal(["SetEpisodesMonitored 401,402 False", "SetSeasonMonitored 41/1 False"], arr.Calls);
    }

    [Fact]
    public async Task An_unmonitor_of_an_entry_arr_no_longer_knows_is_done()
    {
        var arr = new FakeArrClient { Write = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound) };

        var result = await Manager(ArrKind.Radarr, arr).RunActionAsync(Record("radarr"), "unmonitor-movie", """{"movieId":31}""", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Ok, true), (result.Status, result.Value));
        Assert.Equal(["SetMovieMonitored 31 False"], arr.Calls);
    }

    [Theory]
    [InlineData("unmonitor-trailer", """{"movieId":31}""")]
    [InlineData("unmonitor-movie", "not json")]
    [InlineData("unmonitor-movie", """{"seriesId":41}""")]
    public async Task An_unknown_action_or_unusable_ids_fail_as_a_mismatch_without_a_call(string actionKind, string payload)
    {
        var arr = new FakeArrClient();

        var result = await Manager(ArrKind.Radarr, arr).RunActionAsync(Record("radarr"), actionKind, payload, CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Unavailable, CleanupErrors.ArrMismatch), (result.Status, result.Code));
        Assert.Empty(arr.Calls);
    }

    [Fact]
    public async Task Without_RemoveEntryAfterDelete_the_entry_is_kept_without_a_call()
    {
        var arr = new FakeArrClient();

        var result = await Manager(ArrKind.Radarr, arr).RemoveEntryAfterDeleteAsync(Record("radarr", "{}"), "31", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Ok, ManagerEntryRemoval.Kept), (result.Status, result.Value));
        Assert.Empty(arr.Calls);
    }

    [Fact]
    public async Task An_entry_with_files_left_is_kept_and_one_without_is_removed()
    {
        var settings = new ArrServiceSettings { RemoveEntryAfterDelete = true }.Write();
        var withFiles = new FakeArrClient { MonitoredEntry = true, MovieFiles = [new ArrFile(311, 31, "/m/a.mkv", "/srv/m/a.mkv", 1, null)] };
        var empty = new FakeArrClient { MonitoredEntry = false, EpisodeFiles = [] };

        var kept = await Manager(ArrKind.Radarr, withFiles).RemoveEntryAfterDeleteAsync(Record("radarr", settings), "31", CancellationToken.None);
        var removed = await Manager(ArrKind.Sonarr, empty).RemoveEntryAfterDeleteAsync(Record("sonarr", settings), "41", CancellationToken.None);

        Assert.Equal(ManagerEntryRemoval.Kept, kept.Value);
        Assert.Equal(["GetMonitored Movie 31", "GetMovieFiles 31"], withFiles.Calls);
        Assert.Equal(ManagerEntryRemoval.Removed, removed.Value);
        Assert.Equal(["GetMonitored Series 41", "GetEpisodeFiles 41", "RemoveSeries 41"], empty.Calls);
    }

    [Fact]
    public async Task A_removal_answered_with_404_counts_as_removed_and_an_entry_already_gone_is_kept()
    {
        var settings = new ArrServiceSettings { RemoveEntryAfterDelete = true }.Write();
        var notFound = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound);
        var raced = new FakeArrClient { MonitoredEntry = true, MovieFiles = [], Remove = notFound };
        var gone = new FakeArrClient { MonitoredEntry = null };

        var removed = await Manager(ArrKind.Radarr, raced).RemoveEntryAfterDeleteAsync(Record("radarr", settings), "31", CancellationToken.None);
        var kept = await Manager(ArrKind.Radarr, gone).RemoveEntryAfterDeleteAsync(Record("radarr", settings), "31", CancellationToken.None);

        Assert.Equal(ManagerEntryRemoval.Removed, removed.Value);
        Assert.Equal(ManagerEntryRemoval.Kept, kept.Value);
        Assert.Equal(["GetMonitored Movie 31"], gone.Calls);
    }

    [Fact]
    public async Task A_removal_whose_check_fails_is_unavailable()
    {
        var settings = new ArrServiceSettings { RemoveEntryAfterDelete = true }.Write();
        var arr = new FakeArrClient { Fail = ArrCallResult<bool>.Fail(ArrCallStatus.Unreachable, "arr.unreachable") };

        var result = await Manager(ArrKind.Radarr, arr).RemoveEntryAfterDeleteAsync(Record("radarr", settings), "31", CancellationToken.None);

        Assert.Equal((ManagerCallStatus.Unavailable, "arr.unreachable"), (result.Status, result.Code));
    }

    [Fact]
    public async Task Coverage_keeps_only_the_given_services_and_libraries_of_the_kind()
    {
        var movies = Guid.Parse("0193a000-0000-7000-8000-0000000000a1");
        var shows = Guid.Parse("0193a000-0000-7000-8000-0000000000a2");
        var unknown = Guid.Parse("0193a000-0000-7000-8000-0000000000a3");
        var ownership = new FakeOwnership
        {
            Coverage =
            [
                new ArrLibraryCoverage(movies, ContentKind.Movie, [Service, Other], false),
                new ArrLibraryCoverage(shows, ContentKind.Series, [Service], true),
            ],
        };

        var coverage = await Manager(ArrKind.Radarr, new FakeArrClient(), ownership).GetCoverageAsync([Record("radarr", id: Other)], "movie",
            [new ManagerLibrary(movies, ["/srv/movies"]), new ManagerLibrary(shows, ["/srv/tv"]), new ManagerLibrary(unknown, [])], CancellationToken.None);

        Assert.Equal(
            [(movies, new[] { Other }, false), (shows, Array.Empty<Guid>(), true), (unknown, Array.Empty<Guid>(), true)],
            coverage.Select(c => (c.LibraryId, c.ServiceIds.ToArray(), c.Complete)));
    }

    [Fact]
    public async Task A_content_kind_the_manager_does_not_serve_is_refused()
    {
        var radarr = Manager(ArrKind.Radarr, new FakeArrClient());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => radarr.LoadSnapshotAsync([], "series", CancellationToken.None));
    }

    [Fact]
    public async Task Date_added_comes_from_the_arr_dates_of_the_content_kind()
    {
        var dates = new FakeDates { Dates = { ["/srv/tv/a.mkv"] = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) } };
        var manager = new ArrMediaManager(ArrKind.Sonarr, new FakeOwnership(), new FakeArrClient(), dates);

        var result = await manager.GetDateAddedAsync([Record("sonarr")], "series", ["/srv/tv"], CancellationToken.None);

        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), result!["/srv/tv/a.mkv"]);
        Assert.Equal((ContentKind.Series, "/srv/tv"), (dates.AskedContent, Assert.Single(dates.AskedFolders!)));
    }

    [Fact]
    public async Task Season_and_episode_flags_come_from_one_season_call_and_one_episode_list_per_series()
    {
        var arr = new FakeArrClient { Episodes = Show41, SeasonStates = [(41, 1, true), (41, 2, null)] };
        var snapshot = new ArrMediaManagerSnapshot(new FakeSnapshot(), arr);

        var first = await snapshot.GetMonitoredAsync(Service,
            [new ManagerMonitorRef("41", 1), new ManagerMonitorRef("41", 2), new ManagerMonitorRef("41", 1, 2), new ManagerMonitorRef("41", 1, 1),
                new ManagerMonitorRef("41", 5, 5), new ManagerMonitorRef("x", 1)], CancellationToken.None);
        var second = await snapshot.GetMonitoredAsync(Service, [new ManagerMonitorRef("41", 2, 1)], CancellationToken.None);

        Assert.Equal([true, false, true, false, false, null], first.Value!.Select(s => s.Monitored));
        Assert.True(Assert.Single(second.Value!).Monitored);
        Assert.Equal(["GetMonitored Season 41/1,Season 41/2", "GetEpisodes 41"], arr.Calls);
    }

    [Fact]
    public async Task Flags_of_a_service_that_fails_are_unknown_and_of_an_unknown_series_not_monitored()
    {
        var down = new FakeArrClient { Fail = ArrCallResult<bool>.Fail(ArrCallStatus.Unreachable, "arr.unreachable") };
        var gone = new FakeArrClient { Fail = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound) };
        ManagerMonitorRef[] refs = [new("41", 1), new("41", 1, 1)];

        var unknown = await new ArrMediaManagerSnapshot(new FakeSnapshot(), down).GetMonitoredAsync(Service, refs, CancellationToken.None);
        var none = await new ArrMediaManagerSnapshot(new FakeSnapshot(), gone).GetMonitoredAsync(Service, refs, CancellationToken.None);

        Assert.Equal([null, null], unknown.Value!.Select(s => s.Monitored));
        Assert.Equal([false, false], none.Value!.Select(s => s.Monitored));
    }

    private sealed class FakeOwnership : IArrOwnership
    {
        public IReadOnlyList<ArrLibraryCoverage> Coverage { get; init; } = [];

        public Task<IArrOwnershipSnapshot> LoadAsync(ContentKind content, CancellationToken cancellationToken) =>
            Task.FromResult<IArrOwnershipSnapshot>(new FakeSnapshot());

        public Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(CancellationToken cancellationToken) => Task.FromResult(Coverage);
    }

    private sealed class FakeSnapshot : IArrOwnershipSnapshot
    {
        public IReadOnlyList<ArrOwnership> Results { get; init; } = [];

        public Dictionary<(Guid, int), bool> Monitored { get; } = [];

        public List<ArrOwnershipQuery> Queries { get; } = [];

        public ContentKind Content => ContentKind.Movie;

        public bool Complete => true;

        public IReadOnlyList<ArrOwnershipInstanceInfo> Instances { get; init; } = [];

        public bool? IsMonitored(Guid instanceId, int entryId) => Monitored.TryGetValue((instanceId, entryId), out var flag) ? flag : null;

        public Task<IReadOnlyList<ArrOwnership>> ResolveAsync(IReadOnlyList<ArrOwnershipQuery> queries, CancellationToken cancellationToken)
        {
            Queries.AddRange(queries);
            return Task.FromResult(Results);
        }
    }

    private sealed class FakeDates : IArrDateAdded
    {
        public Dictionary<string, DateTimeOffset> Dates { get; } = [];

        public ContentKind? AskedContent { get; private set; }

        public IReadOnlyList<string>? AskedFolders { get; private set; }

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(ContentKind content, IReadOnlyList<string> libraryFolders,
            CancellationToken cancellationToken)
        {
            (AskedContent, AskedFolders) = (content, libraryFolders);
            return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(Dates);
        }
    }

    /// <summary>Records every call as text; <see cref="Fail"/> makes every read fail with its status and code.</summary>
    private sealed class FakeArrClient : IArrClient
    {
        public sealed record Episode(int Id, int Season, int Number, int? FileId, bool Monitored);

        public List<string> Calls { get; } = [];

        public ArrCallResult<bool>? Fail { get; set; }

        public ArrCallResult<bool> Delete { get; set; } = ArrCallResult<bool>.Ok(true);

        public ArrCallResult<bool> Write { get; init; } = ArrCallResult<bool>.Ok(true);

        public ArrCallResult<bool> Remove { get; init; } = ArrCallResult<bool>.Ok(true);

        public IReadOnlyList<ArrFile> MovieFiles { get; init; } = [];

        public IReadOnlyList<ArrFile> EpisodeFiles { get; init; } = [];

        public IReadOnlyList<Episode> Episodes { get; init; } = [];

        public IReadOnlyList<(int Series, int Season, bool? Monitored)> SeasonStates { get; init; } = [];

        public bool? MonitoredEntry { get; init; }

        private Task<ArrCallResult<T>> Read<T>(string call, T value)
        {
            Calls.Add(call);
            return Task.FromResult(Fail is { } fail ? ArrCallResult<T>.Fail(fail.Status, fail.Code!) : ArrCallResult<T>.Ok(value));
        }

        private Task<ArrCallResult<bool>> Send(string call, ArrCallResult<bool> result)
        {
            Calls.Add(call);
            return Task.FromResult(result);
        }

        public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetMovieFilesAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) =>
            Read($"GetMovieFiles {movieId}", MovieFiles);

        public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetEpisodeFilesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
            Read($"GetEpisodeFiles {seriesId}", EpisodeFiles);

        public Task<ArrCallResult<IReadOnlyList<ArrMonitorState>>> GetMonitoredAsync(Guid instanceId, IReadOnlyList<ArrEntryRef> entries,
            CancellationToken cancellationToken)
        {
            var call = "GetMonitored " + string.Join(',', entries.Select(e => e.SeasonNumber is { } s ? $"{e.Kind} {e.Id}/{s}" : $"{e.Kind} {e.Id}"));
            IReadOnlyList<ArrMonitorState> states = [.. entries.Select(e => new ArrMonitorState(e, e.SeasonNumber is { } season
                ? SeasonStates.FirstOrDefault(s => s.Series == e.Id && s.Season == season).Monitored
                : MonitoredEntry))];
            return Read(call, states);
        }

        public Task<ArrCallResult<ArrEntry>> FindAsync(Guid instanceId, IReadOnlyDictionary<string, string> externalIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
            Read<IReadOnlyList<ArrEpisodeInfo>>($"GetEpisodes {seriesId}", [.. Episodes.Select(e => new ArrEpisodeInfo(e.Id, e.Season, e.Number, e.FileId, e.Monitored))]);

        public Task<ArrCallResult<IReadOnlyList<ArrEntryIds>>> ListEntriesAsync(Guid instanceId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ArrCallResult<bool>> DeleteMovieFileAsync(Guid instanceId, int movieFileId, CancellationToken cancellationToken) =>
            Send($"DeleteMovieFile {movieFileId}", Delete);

        public Task<ArrCallResult<bool>> DeleteEpisodeFileAsync(Guid instanceId, int episodeFileId, CancellationToken cancellationToken) =>
            Send($"DeleteEpisodeFile {episodeFileId}", Delete);

        public Task<ArrCallResult<bool>> SetMovieMonitoredAsync(Guid instanceId, int movieId, bool monitored, CancellationToken cancellationToken) =>
            Send($"SetMovieMonitored {movieId} {monitored}", Write);

        public Task<ArrCallResult<bool>> SetEpisodesMonitoredAsync(Guid instanceId, IReadOnlyList<int> episodeIds, bool monitored,
            CancellationToken cancellationToken) =>
            Send($"SetEpisodesMonitored {string.Join(',', episodeIds)} {monitored}", Write);

        public Task<ArrCallResult<bool>> SetSeasonMonitoredAsync(Guid instanceId, int seriesId, int seasonNumber, bool monitored,
            CancellationToken cancellationToken) =>
            Send($"SetSeasonMonitored {seriesId}/{seasonNumber} {monitored}", Write);

        public Task<ArrCallResult<bool>> SetSeriesMonitoredAsync(Guid instanceId, int seriesId, bool monitored, CancellationToken cancellationToken) =>
            Send($"SetSeriesMonitored {seriesId} {monitored}", Write);

        public Task<ArrCallResult<bool>> RemoveMovieAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) =>
            Send($"RemoveMovie {movieId}", Remove);

        public Task<ArrCallResult<bool>> RemoveSeriesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
            Send($"RemoveSeries {seriesId}", Remove);
    }
}
