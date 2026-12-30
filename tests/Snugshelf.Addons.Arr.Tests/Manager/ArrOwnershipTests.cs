using System.Net;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>Snapshot and coverage over HTTP: instances in parallel, lazy ties, budgets, monitored flags.</summary>
public sealed class ArrOwnershipTests
{
    private const string One = ManagerFixture.One;
    private const string Two = ManagerFixture.Two;
    private const string Episode = "/media/tv/Show/1.mkv";

    private static readonly Guid FirstId = ManagerFixture.IdOf(One);
    private static readonly Guid SecondId = ManagerFixture.IdOf(Two);
    private static readonly TimeSpan Work = TimeSpan.FromSeconds(105);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);
    private static readonly Dictionary<string, string> NoIds = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OwnershipQuery Query(string path) => new(path, NoIds);

    private static List<ServiceRecord> Both(string kind) => [ManagerFixture.Service(kind, Two), ManagerFixture.Service(kind, One)];

    private static string Files(string name, int series) => $"{name} GET /api/v3/episodefile?seriesId={series}";

    private static ManagerFixture Movies()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{Two} GET /api/v3/movie", """
            [{"id":7,"path":"/media/movies/A","monitored":true,"movieFile":{"id":70,"path":"/media/movies/A/a.mkv","size":1}},
             {"id":8,"path":"/media/tv/Wrong","monitored":false}]
            """);
        return arr;
    }

    [Fact]
    public async Task Instances_are_asked_at_once_and_a_dead_one_leaves_the_snapshot_incomplete()
    {
        var arr = Movies();
        arr.Arr.On($"{One} GET /api/v3/movie", delay: TimedArr.Never);

        var load = arr.Radarr.LoadSnapshotAsync(Both("radarr"), "movie", Ct);
        await arr.Arr.WaitForReadAsync($"{Two} GET /api/v3/movie");
        await arr.AdvanceAsync(1, ArrApi.CallLimit);
        var snapshot = await load;
        var results = await snapshot.ResolveAsync([Query("/media/movies/A/a.mkv"), Query("/media/movies/A/other.mkv")], Ct);

        Assert.False(snapshot.Complete);
        Assert.Equal([new ManagerServiceState(FirstId, false, "arr.unreachable"), new ManagerServiceState(SecondId, true)], snapshot.Services);
        Assert.Equal([OwnershipResult.Owned(SecondId, "7", "70"), OwnershipResult.Unknown], results);
        Assert.Equal(1, arr.Services.LibraryReads);
        Assert.Equal((true, false, null, null), (snapshot.IsMonitored(SecondId, "7"), snapshot.IsMonitored(SecondId, "8"), snapshot.IsMonitored(SecondId, "9"),
            snapshot.IsMonitored(FirstId, "7")));
        Assert.Null(snapshot.IsMonitored(SecondId, "x"));
    }

    [Fact]
    public async Task Every_instance_answering_is_complete_and_only_folders_of_the_kind_place_an_entry()
    {
        var arr = Movies();

        var snapshot = await arr.Radarr.LoadSnapshotAsync([ManagerFixture.Service("radarr", Two)], "movie", Ct);
        var results = await snapshot.ResolveAsync([Query("/media/movies/A/other.mkv"), new OwnershipQuery("/media/movies/B/b.mkv", new Dictionary<string, string>
        {
            ["tmdb"] = "1",
        }), Query("/media/movies/B/b.mkv")], Ct);

        Assert.True(snapshot.Complete);
        // Entry 8 lies in a series library, so it is unmapped and may be an item without ids.
        Assert.Equal([OwnershipResult.Owned(SecondId, "7"), OwnershipResult.None, OwnershipResult.Unknown], results);
    }

    [Fact]
    public async Task The_end_of_the_time_during_the_load_is_a_service_that_did_not_answer()
    {
        var arr = Movies();
        arr.Services.KeyDelay = TimeSpan.FromSeconds(10);
        arr.Arr.On($"{One} GET /api/v3/movie", "[]", TimeSpan.FromSeconds(99));

        var load = arr.Radarr.LoadSnapshotAsync(Both("radarr"), "movie", Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(10));
        await arr.Arr.WaitForReadAsync($"{Two} GET /api/v3/movie");
        await arr.AdvanceAsync(1, Work - TimeSpan.FromSeconds(10) - Tick);
        Assert.False(load.IsCompleted);
        arr.Clock.Advance(Tick);

        Assert.Equal([new ManagerServiceState(FirstId, false, "arr.unreachable"), new ManagerServiceState(SecondId, true)], (await load).Services);
    }

    [Fact]
    public async Task A_deleted_service_and_an_unreadable_key_did_not_answer()
    {
        var arr = new ManagerFixture();
        arr.Services.Deleted.Add(FirstId);
        arr.Services.Keys[SecondId] = null;

        var snapshot = await arr.Radarr.LoadSnapshotAsync(Both("radarr"), "movie", Ct);

        Assert.False(snapshot.Complete);
        Assert.Equal([new ManagerServiceState(FirstId, false, "arr.unreachable"), new ManagerServiceState(SecondId, false, "arr.api_key_unreadable")],
            snapshot.Services);
        Assert.Empty(arr.Arr.Requests);
    }

    private static ManagerFixture Tie(params (string Name, int Id)[] series)
    {
        var arr = new ManagerFixture();
        foreach (var name in new[] { One, Two })
        {
            var own = series.Where(s => s.Name == name).Select(s => $$"""{"id":{{s.Id}},"path":"/media/tv/Show"}""");
            arr.Arr.On($"{name} GET /api/v3/series", $"[{string.Join(',', own)}]");
        }
        return arr;
    }

    [Fact]
    public async Task Files_of_a_tie_are_loaded_once_per_series_and_only_for_a_tie()
    {
        var arr = Tie((One, 1), (Two, 2));
        arr.Arr.On(Files(One, 1), "[]").On(Files(Two, 2), $$"""[{"id":20,"path":"{{Episode}}","size":1}]""");
        var snapshot = await arr.Sonarr.LoadSnapshotAsync(Both("sonarr"), "series", Ct);
        Assert.Equal([OwnershipResult.Unknown], await snapshot.ResolveAsync([Query("relative")], Ct));
        Assert.Equal(2, arr.Arr.Requests.Count);

        var first = await snapshot.ResolveAsync([Query(Episode), Query("/media/tv/Show/2.mkv")], Ct);
        var second = await snapshot.ResolveAsync([Query(Episode), Query("/media/tv/Show/2.mkv")], Ct);

        Assert.Equal([OwnershipResult.Owned(SecondId, "2", "20"), OwnershipResult.Ambiguous], first);
        Assert.Equal(first, second);
        Assert.Equal([Files(One, 1), Files(Two, 2)], arr.Arr.Requests.Skip(2).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(60)]
    public async Task The_end_of_the_time_in_the_tie_loads_stays_unknown_also_on_a_second_resolve(int firstSeconds)
    {
        var arr = Tie((One, 1), (One, 2), (One, 3));
        var firstEnds = firstSeconds < 0 ? ArrApi.CallLimit : TimeSpan.FromSeconds(firstSeconds);
        arr.Arr.On(Files(One, 1), "[]", firstSeconds < 0 ? TimedArr.Never : firstEnds)
            .On(Files(One, 2), delay: TimedArr.Never)
            .On(Files(One, 3), "[]");
        var snapshot = await arr.Sonarr.LoadSnapshotAsync([ManagerFixture.Service("sonarr")], "series", Ct);

        var resolve = snapshot.ResolveAsync([Query(Episode)], Ct);
        await arr.AdvanceAsync(1, firstEnds);
        await WaitForRequestAsync(arr, Files(One, 2));
        arr.Clock.Advance(Work - firstEnds);

        Assert.Equal([OwnershipResult.Unknown], await resolve);
        Assert.Equal([OwnershipResult.Unknown], await snapshot.ResolveAsync([Query(Episode)], Ct));
        Assert.Equal([$"{One} GET /api/v3/series", Files(One, 1), Files(One, 2)], arr.Arr.Requests);
    }

    [Fact]
    public async Task A_dead_instance_in_a_tie_does_not_use_up_the_time_of_the_other()
    {
        var arr = Tie((One, 1), (Two, 2));
        arr.Arr.On(Files(One, 1), delay: TimedArr.Never)
            .On(Files(Two, 2), $$"""[{"id":20,"path":"{{Episode}}","size":1}]""", TimeSpan.FromSeconds(90));
        var snapshot = await arr.Sonarr.LoadSnapshotAsync(Both("sonarr"), "series", Ct);

        var resolve = snapshot.ResolveAsync([Query(Episode), Query("/media/tv/Show/2.mkv")], Ct);
        await arr.AdvanceAsync(2, TimeSpan.FromSeconds(90));
        await arr.Arr.WaitForReadAsync(Files(Two, 2));
        arr.Clock.Advance(ArrApi.CallLimit - TimeSpan.FromSeconds(90));

        Assert.Equal([OwnershipResult.Owned(SecondId, "2", "20"), OwnershipResult.Unknown], await resolve);
    }

    private static async Task<(ManagerFixture Arr, IOwnershipSnapshot Snapshot)> ShowsAsync()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/series", "[]")
            .On($"{One} GET /api/v3/series/41", """{"id":41,"seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false}]}""")
            .On($"{One} GET /api/v3/episode?seriesId=41", """
                [{"id":1,"seasonNumber":1,"episodeNumber":1,"monitored":false},{"id":2,"seasonNumber":1,"episodeNumber":2,"monitored":true},
                 {"id":3,"seasonNumber":2,"episodeNumber":1,"monitored":true}]
                """);
        return (arr, await arr.Sonarr.LoadSnapshotAsync([ManagerFixture.Service("sonarr")], "series", Ct));
    }

    [Fact]
    public async Task Season_and_episode_flags_come_from_one_series_call_and_one_episode_list_per_series()
    {
        var (arr, snapshot) = await ShowsAsync();

        var first = await snapshot.GetMonitoredAsync(FirstId,
            [new("41", 1), new("41", 2), new("41", 7), new("41", 1, 2), new("41", 1, 1), new("41", 5, 5), new("x", 1)], Ct);
        var second = await snapshot.GetMonitoredAsync(FirstId, [new("41", 2, 1)], Ct);

        Assert.Equal([true, false, false, true, false, false, null], first.Value!.Select(s => s.Monitored));
        Assert.True(Assert.Single(second.Value!).Monitored);
        Assert.Equal([$"{One} GET /api/v3/series", $"{One} GET /api/v3/series/41", $"{One} GET /api/v3/episode?seriesId=41"], arr.Arr.Requests);
        Assert.Equal(1, arr.Services.KeyReads);
    }

    [Fact]
    public async Task Flags_of_an_unknown_series_are_not_monitored_and_of_a_service_that_fails_or_is_not_in_the_snapshot_unknown()
    {
        var (arr, snapshot) = await ShowsAsync();
        ManagerMonitorRef[] refs = [new("41", 1), new("41", 1, 2)];

        var unknownSeries = await snapshot.GetMonitoredAsync(FirstId, [new("99", 1), new("99", 1, 1)], Ct);
        var otherService = await snapshot.GetMonitoredAsync(SecondId, refs, Ct);
        arr.Arr.On($"{One} GET /api/v3/series/41", status: HttpStatusCode.Unauthorized)
            .On($"{One} GET /api/v3/episode?seriesId=41", status: HttpStatusCode.InternalServerError);
        var failed = await snapshot.GetMonitoredAsync(FirstId, refs, Ct);

        Assert.Equal([false, false], unknownSeries.Value!.Select(s => s.Monitored));
        Assert.Equal([null, null], otherService.Value!.Select(s => s.Monitored));
        Assert.Equal([null, null], failed.Value!.Select(s => s.Monitored));
    }

    [Fact]
    public async Task The_end_of_the_time_leaves_only_the_series_not_reached_unknown_and_the_next_call_asks_again()
    {
        var (arr, snapshot) = await ShowsAsync();
        arr.Arr.On($"{One} GET /api/v3/series/41", """{"id":41,"seasons":[{"seasonNumber":1,"monitored":true}]}""", TimeSpan.FromSeconds(60))
            .On($"{One} GET /api/v3/series/42", delay: TimedArr.Never);

        var call = snapshot.GetMonitoredAsync(FirstId, [new("41", 1), new("42", 1), new("41", 1, 2)], Ct);
        await arr.AdvanceAsync(1, TimeSpan.FromSeconds(60));
        await WaitForRequestAsync(arr, $"{One} GET /api/v3/series/42");
        arr.Clock.Advance(Work - TimeSpan.FromSeconds(60));

        Assert.Equal([true, null, null], (await call).Value!.Select(s => s.Monitored));
        Assert.Equal([true], (await snapshot.GetMonitoredAsync(FirstId, [new("41", 1, 2)], Ct)).Value!.Select(s => s.Monitored));
    }

    [Fact]
    public async Task Coverage_names_the_services_whose_root_folder_touches_a_folder_and_is_incomplete_while_one_is_dead()
    {
        var arr = new ManagerFixture();
        var inside = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");
        var around = Guid.Parse("0193a000-0000-7000-8000-0000000000b2");
        var sibling = Guid.Parse("0193a000-0000-7000-8000-0000000000b3");
        arr.Arr.On($"{One} GET /api/v3/rootfolder", delay: TimedArr.Never)
            .On($"{Two} GET /api/v3/rootfolder", """[{"id":1,"path":"/movies/new"}]""");
        var mapped = new ArrServiceSettings { PathMappings = [new PathMapping("/movies", "/media/movies")] };
        ManagerLibrary[] libraries = [new(inside, ["/media/movies/new/kids"]), new(around, ["/media/movies"]), new(sibling, ["/media/movies/newer"])];

        var call = arr.Radarr.GetCoverageAsync([ManagerFixture.Service("radarr", Two, mapped), ManagerFixture.Service("radarr", One)], "movie", libraries, Ct);
        await arr.Arr.WaitForReadAsync($"{Two} GET /api/v3/rootfolder");
        await arr.AdvanceAsync(1, TimeSpan.FromSeconds(14) - Tick);
        Assert.False(call.IsCompleted);
        arr.Clock.Advance(Tick);

        Assert.Equal([(inside, new[] { SecondId }, false), (around, [SecondId], false), (sibling, [], false)],
            (await call).Select(c => (c.LibraryId, c.ServiceIds.ToArray(), c.Complete)));
    }

    [Fact]
    public async Task The_coverage_of_the_operation_has_no_budget_and_asks_only_kinds_with_a_library()
    {
        var arr = new ManagerFixture();
        var movies = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");
        var clips = Guid.Parse("0193a000-0000-7000-8000-0000000000b2");
        arr.Arr.On($"{One} GET /api/v3/rootfolder", """[{"id":1,"path":"/media/movies"}]""", TimeSpan.FromSeconds(60));

        var call = arr.Ownership.GetLibraryCoverageAsync([ManagerFixture.Service("radarr"), ManagerFixture.Service("sonarr", Two)],
            [ArrKindLibrary.Of(movies, "movie", ["/media/movies"]), ArrKindLibrary.Of(clips, null, ["/media/clips"])], Ct);
        await arr.AdvanceAsync(1, TimeSpan.FromSeconds(60));

        Assert.Equal([(movies, (ArrKind?)ArrKind.Radarr, new[] { FirstId }, true), (clips, null, [], true)],
            (await call).Select(c => (c.LibraryId, c.Kind, c.InstanceIds.ToArray(), c.Complete)));
        Assert.Equal([$"{One} GET /api/v3/rootfolder"], arr.Arr.Requests);
    }

    /// <summary>A request that never answers stays pending, so it is the one to wait for.</summary>
    private static async Task WaitForRequestAsync(ManagerFixture arr, string line)
    {
        await arr.Arr.WaitForPendingAsync(1);
        Assert.Equal(line, arr.Arr.Requests[^1]);
    }
}
