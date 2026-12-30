using System.Globalization;
using System.Net;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrDateAddedTests
{
    private const string One = ManagerFixture.One;
    private const string Two = ManagerFixture.Two;

    private static readonly DateTimeOffset Early = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Late = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(14);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Series(params (int Id, string Path)[] series) =>
        "[" + string.Join(',', series.Select(s => $$$"""{"id":{{{s.Id}}},"path":"{{{s.Path}}}","statistics":{"episodeFileCount":1}}""")) + "]";

    private static string File(string path, DateTimeOffset added) => $$"""[{"id":1,"path":"{{path}}","size":1,"dateAdded":"{{added:O}}"}]""";

    private static string Files(string name, int series) => $"{name} GET /api/v3/episodefile?seriesId={series}";

    private static List<ServiceRecord> Sonarrs(params string[] names) => [.. names.Select(n => ManagerFixture.Service("sonarr", n))];

    /// <summary>Series <paramref name="ids"/> below <paramref name="folder"/> with one file each, every call taking <paramref name="delay"/>.</summary>
    private static void AddShows(ManagerFixture arr, string folder, IEnumerable<int> ids, TimeSpan delay)
    {
        foreach (var id in ids)
            arr.Arr.On(Files(One, id), File($"{folder}/S{id}/e.mkv", Early), delay);
    }

    private static (int, string)[] Shows(string folder, IEnumerable<int> ids) => [.. ids.Select(id => (id, $"{folder}/S{id}"))];

    private static IEnumerable<int> IdsOf(IEnumerable<string> lines) =>
        lines.Where(l => l.Contains("seriesId=", StringComparison.Ordinal)).Select(l => int.Parse(l.Split('=')[1], CultureInfo.InvariantCulture));

    [Fact]
    public async Task Sonarr_dates_come_per_series_with_files_under_a_folder_and_the_earliest_of_every_instance_counts()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/series", """
                [{"id":1,"path":"/tv/A","statistics":{"episodeFileCount":2}},{"id":2,"path":"/tv/Empty","statistics":{"episodeFileCount":0}},
                 {"id":3,"path":"/anime/C","statistics":{"episodeFileCount":1}},{"id":4,"statistics":{"episodeFileCount":1}}]
                """)
            .On(Files(One, 1), $$"""
                [{"id":1,"path":"/tv/A/1.mkv","dateAdded":"{{Late:O}}"},{"id":2,"path":"/tv/A/2.mkv","dateAdded":"{{Late:O}}"},
                 {"id":3,"path":"/tv/A/3.mkv"},{"id":4,"path":"/elsewhere/4.mkv","dateAdded":"{{Late:O}}"}]
                """)
            .On($"{Two} GET /api/v3/series", Series((9, "/media/tv/A")))
            .On(Files(Two, 9), File("/media/tv/A/1.mkv", Early));
        var mapped = new ArrServiceSettings { PathMappings = [new PathMapping("/tv", "/media/tv")] };

        var dates = await arr.Dates.GetByPathAsync([ManagerFixture.Service("sonarr", Two), ManagerFixture.Service("sonarr", One, mapped)], ["/media/tv/"], Ct);

        Assert.Equal(new Dictionary<string, DateTimeOffset> { ["/media/tv/A/1.mkv"] = Early, ["/media/tv/A/2.mkv"] = Late }, dates);
        Assert.Equal([$"{One} GET /api/v3/episodefile?seriesId=1", $"{One} GET /api/v3/series", $"{Two} GET /api/v3/episodefile?seriesId=9",
            $"{Two} GET /api/v3/series"], arr.Arr.Requests.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Radarr_dates_come_from_the_one_movie_list()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/movie", $$$"""
            [{"id":1,"path":"/media/movies/A","movieFile":{"id":10,"path":"/media/movies/A/a.mkv","dateAdded":"{{{Early:O}}}"}},
             {"id":2,"path":"/other/B","movieFile":{"id":20,"path":"/other/B/b.mkv","dateAdded":"{{{Early:O}}}"}},{"id":3,"path":"/media/movies/C"}]
            """);

        var dates = await arr.Radarr.GetDateAddedAsync([ManagerFixture.Service("radarr")], "movie", ["/media/movies"], Ct);

        Assert.Equal(new Dictionary<string, DateTimeOffset> { ["/media/movies/A/a.mkv"] = Early }, dates);
        Assert.Equal([$"{One} GET /api/v3/movie"], arr.Arr.Requests);
    }

    [Fact]
    public async Task Without_a_usable_folder_or_a_service_nothing_is_asked()
    {
        var arr = new ManagerFixture();

        Assert.Empty(await arr.Dates.GetByPathAsync(Sonarrs(One), ["relative"], Ct));
        Assert.Empty(await arr.Dates.GetByPathAsync([], ["/media/tv"], Ct));

        Assert.Empty(arr.Arr.Requests);
        Assert.Equal(0, arr.Services.KeyReads);
    }

    [Fact]
    public async Task Four_series_are_asked_at_once()
    {
        var arr = new ManagerFixture();
        var ids = Enumerable.Range(1, 6).ToList();
        arr.Arr.On($"{One} GET /api/v3/series", Series(Shows("/media/tv", ids)));
        AddShows(arr, "/media/tv", ids, TimeSpan.FromSeconds(10));

        var lookup = arr.Dates.GetByPathAsync(Sonarrs(One), ["/media/tv"], Ct);
        await arr.Arr.WaitForPendingAsync(4);
        Assert.Equal([1, 2, 3, 4], IdsOf(arr.Arr.Requests).Order());
        arr.Clock.Advance(TimeSpan.FromSeconds(10));
        await arr.AdvanceAsync(2, TimeSpan.FromSeconds(10));

        Assert.Equal(6, (await lookup).Count);
    }

    [Fact]
    public async Task A_thousand_series_at_five_seconds_keep_the_dates_loaded_so_far_and_the_next_lookup_adds_the_rest()
    {
        var arr = new ManagerFixture();
        var ids = Enumerable.Range(1, 1000).ToList();
        var call = TimeSpan.FromSeconds(5);
        var list = TimeSpan.FromSeconds(3);
        arr.Arr.On($"{One} GET /api/v3/series", Series(Shows("/media/tv", ids)), list);
        AddShows(arr, "/media/tv", ids, call);

        var first = await RunToTheEndAsync();
        var second = await RunToTheEndAsync();

        Assert.Equal(Enumerable.Range(1, 668).Select(PathOf), first.OrderBy(NumberOf));
        Assert.Equal([.. Enumerable.Range(1, 336).Select(PathOf), .. Enumerable.Range(669, 332).Select(PathOf)], second.OrderBy(NumberOf));

        static string PathOf(int id) => $"/media/tv/S{id}/e.mkv";
        static int NumberOf(string path) => int.Parse(path.Split('/')[3][1..], CultureInfo.InvariantCulture);

        async Task<IEnumerable<string>> RunToTheEndAsync()
        {
            var lookup = arr.Dates.GetByPathAsync(Sonarrs(One), ["/media/tv"], Ct);
            await arr.AdvanceAsync(1, list);
            for (var round = 0; round < 167; round++)
                await arr.AdvanceAsync(4, call);
            await arr.AdvanceAsync(4, Budget - list - (167 * call));
            return (await lookup).Keys;
        }
    }

    [Fact]
    public async Task Two_libraries_on_one_sonarr_each_go_on_where_their_own_lookup_ended()
    {
        var arr = new ManagerFixture();
        var a = Enumerable.Range(1, 40).ToList();
        var b = Enumerable.Range(101, 40).ToList();
        var call = TimeSpan.FromSeconds(90);
        arr.Arr.On($"{One} GET /api/v3/series", Series([.. Shows("/media/a", a), .. Shows("/media/b", b)]));
        AddShows(arr, "/media/a", a, call);
        AddShows(arr, "/media/b", b, call);

        Assert.Equal(36, (await RunToTheEndAsync("/media/a")).Dates);
        Assert.Equal([101, 102, 103, 104], (await RunToTheEndAsync("/media/b")).Start);
        Assert.Equal([37, 38, 39, 40], (await RunToTheEndAsync("/media/a")).Start);
        Assert.Equal([137, 138, 139, 140], (await RunToTheEndAsync("/media/b")).Start);

        async Task<(int Dates, IEnumerable<int> Start)> RunToTheEndAsync(string folder)
        {
            var before = arr.Arr.Requests.Count;
            var lookup = arr.Dates.GetByPathAsync(Sonarrs(One), [folder], Ct);
            await arr.Arr.WaitForPendingAsync(4);
            var start = IdsOf(arr.Arr.Requests.Skip(before)).Order().ToList();
            for (var round = 0; round < 9; round++)
                await arr.AdvanceAsync(4, call);
            await arr.AdvanceAsync(4, Budget - (9 * call));
            return ((await lookup).Count, start);
        }
    }

    [Fact]
    public async Task A_failed_lookup_leaves_the_start_and_a_finished_one_goes_back_to_the_first_series()
    {
        var arr = new ManagerFixture();
        var ids = Enumerable.Range(1, 40).ToList();
        var call = TimeSpan.FromSeconds(90);
        arr.Arr.On($"{One} GET /api/v3/series", Series(Shows("/media/tv", ids)));
        AddShows(arr, "/media/tv", ids, call);
        var partial = arr.Dates.GetByPathAsync(Sonarrs(One), ["/media/tv"], Ct);
        for (var round = 0; round < 9; round++)
            await arr.AdvanceAsync(4, call);
        await arr.AdvanceAsync(4, Budget - (9 * call));
        Assert.Equal(36, (await partial).Count);

        var quick = TimeSpan.FromSeconds(1);
        AddShows(arr, "/media/tv", ids, quick);
        arr.Arr.On(Files(One, 37), status: HttpStatusCode.InternalServerError, delay: quick);
        Assert.Equal((37, 0), await LookupAsync(1));
        AddShows(arr, "/media/tv", ids, quick);
        Assert.Equal((37, 40), await LookupAsync(10));
        Assert.Equal((1, 40), await LookupAsync(10));

        async Task<(int First, int Dates)> LookupAsync(int rounds)
        {
            var before = arr.Arr.Requests.Count;
            var lookup = arr.Dates.GetByPathAsync(Sonarrs(One), ["/media/tv"], Ct);
            await arr.Arr.WaitForPendingAsync(4);
            var first = IdsOf(arr.Arr.Requests.Skip(before)).Min();
            for (var round = 0; round < rounds; round++)
                await arr.AdvanceAsync(4, quick);
            return (first, (await lookup).Count);
        }
    }

    [Fact]
    public async Task A_path_of_a_series_a_second_instance_did_not_finish_waits_for_a_later_lookup()
    {
        var arr = new ManagerFixture();
        var call = TimeSpan.FromSeconds(90);
        var filler = Enumerable.Range(1, 36).ToList();
        // One finishes 1 to 36 and is still asking for "Dark" when its time ends.
        arr.Arr.On($"{One} GET /api/v3/series", Series([.. Shows("/media/tv", filler), (50, "/media/tv/Dark")]));
        AddShows(arr, "/media/tv", filler, call);
        arr.Arr.On(Files(One, 50), File("/media/tv/Dark/1.mkv", Early), call)
            .On($"{Two} GET /api/v3/series", Series((1, "/media/tv/Dark"), (2, "/media/tv/Dark Matter"), (3, "/media/tv/S1")))
            .On(Files(Two, 1), File("/media/tv/Dark/1.mkv", Late))
            .On(Files(Two, 2), File("/media/tv/Dark Matter/1.mkv", Late))
            .On(Files(Two, 3), File("/media/tv/S1/e.mkv", Late));

        var first = arr.Dates.GetByPathAsync(Sonarrs(One, Two), ["/media/tv"], Ct);
        await arr.Arr.WaitForReadAsync(Files(Two, 1), Files(Two, 2), Files(Two, 3));
        for (var round = 0; round < 9; round++)
            await arr.AdvanceAsync(4, call);
        await arr.Arr.WaitForReadAsync([.. filler.Select(id => Files(One, id))]);
        await arr.AdvanceAsync(1, Budget - (9 * call));
        var partial = await first;

        Assert.Equal([.. filler.Select(id => $"/media/tv/S{id}/e.mkv"), "/media/tv/Dark Matter/1.mkv"], partial.Keys);
        Assert.Equal((Early, Late), (partial["/media/tv/S1/e.mkv"], partial["/media/tv/Dark Matter/1.mkv"]));

        arr.Arr.ForgetRead();
        var second = arr.Dates.GetByPathAsync(Sonarrs(One, Two), ["/media/tv"], Ct);
        await arr.Arr.WaitForReadAsync(Files(Two, 1), Files(Two, 2), Files(Two, 3));
        await arr.AdvanceAsync(4, call);
        await arr.Arr.WaitForReadAsync(Files(One, 50));
        arr.Clock.Advance(Budget - call);

        Assert.Equal(Early, (await second)["/media/tv/Dark/1.mkv"]);
    }

    [Fact]
    public async Task An_instance_that_never_answers_adds_nothing_and_holds_nothing_back()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/series", delay: TimedArr.Never)
            .On($"{Two} GET /api/v3/series", Series((1, "/media/tv/A")))
            .On(Files(Two, 1), File("/media/tv/A/1.mkv", Late));

        var lookup = arr.Dates.GetByPathAsync(Sonarrs(One, Two), ["/media/tv"], Ct);
        await arr.Arr.WaitForReadAsync(Files(Two, 1));
        await arr.AdvanceAsync(1, ArrApi.CallLimit - Tick);
        Assert.False(lookup.IsCompleted);
        arr.Clock.Advance(Tick);

        Assert.Equal(new Dictionary<string, DateTimeOffset> { ["/media/tv/A/1.mkv"] = Late }, await lookup);
    }

    [Fact]
    public async Task An_instance_that_fails_for_one_series_adds_nothing_and_holds_nothing_back()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/series", Series((1, "/media/tv/A"), (2, "/media/tv/B")))
            .On(Files(One, 1), File("/media/tv/A/1.mkv", Early))
            .On(Files(One, 2), status: HttpStatusCode.InternalServerError)
            .On($"{Two} GET /api/v3/series", Series((1, "/media/tv/A"), (2, "/media/tv/B")))
            .On(Files(Two, 1), File("/media/tv/A/1.mkv", Late))
            .On(Files(Two, 2), File("/media/tv/B/1.mkv", Late));

        var dates = await arr.Dates.GetByPathAsync(Sonarrs(One, Two), ["/media/tv"], Ct);

        Assert.Equal(new Dictionary<string, DateTimeOffset> { ["/media/tv/A/1.mkv"] = Late, ["/media/tv/B/1.mkv"] = Late }, dates);
    }

    [Fact]
    public async Task A_deleted_service_and_an_unreadable_key_add_nothing_without_a_request()
    {
        var arr = new ManagerFixture();
        arr.Services.Deleted.Add(ManagerFixture.IdOf(One));
        arr.Services.Keys[ManagerFixture.IdOf(Two)] = null;

        Assert.Empty(await arr.Dates.GetByPathAsync(Sonarrs(One, Two), ["/media/tv"], Ct));

        Assert.Empty(arr.Arr.Requests);
    }

    [Fact]
    public async Task A_cancelled_scan_stays_a_cancellation()
    {
        var arr = new ManagerFixture();
        arr.Arr.On($"{One} GET /api/v3/series", Series((1, "/media/tv/A"))).On(Files(One, 1), delay: TimedArr.Never);
        using var host = new CancellationTokenSource();

        var lookup = arr.Dates.GetByPathAsync(Sonarrs(One), ["/media/tv"], host.Token);
        await arr.Arr.WaitForPendingAsync(1);
        await host.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }
}
