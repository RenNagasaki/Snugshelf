using Snugshelf.Core.Catalogue;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Tests;

/// <summary>Rules of the request sync (D146): *arr completeness, aired episodes, local presence, queue progress, timing.</summary>
public sealed class RequestSyncRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static MediaRequest Show(List<int> seasons, Dictionary<int, List<int>>? aired = null, DateTimeOffset? airedAt = null) => new()
    {
        Kind = DiscoverKind.Show,
        CatalogueProvider = TransitionalCatalogue.TmdbProviderId,
        CatalogueKey = "1399",
        Title = "Show",
        Seasons = seasons,
        AiredEpisodes = aired,
        AiredEpisodesAt = airedAt,
    };

    private static MediaRequest Movie() => new() { Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", Title = "Movie" };

    private static ArrSeries Series(params (int Number, int Count, int Files)[] seasons) => new(41, "Show", "/tv/Show", null)
    {
        Seasons = [.. seasons.Select(s => new ArrSeason(s.Number, true) { Statistics = new ArrSeasonStatistics(s.Count, s.Files) })],
    };

    [Fact]
    public void A_movie_is_complete_in_arr_only_with_a_file()
    {
        Assert.True(ArrRequestSyncRules.ArrComplete(Movie(), new ArrMovie(31, "M", "/movies/M", true, null), null));
        Assert.False(ArrRequestSyncRules.ArrComplete(Movie(), new ArrMovie(31, "M", "/movies/M", false, null), null));
        Assert.False(ArrRequestSyncRules.ArrComplete(Movie(), null, null));
    }

    [Theory]
    [InlineData(10, 10, true)]
    [InlineData(10, 11, true)]
    [InlineData(10, 9, false)]
    [InlineData(0, 0, false)]
    public void A_series_season_is_complete_when_every_counted_episode_has_a_file(int count, int files, bool complete)
    {
        var request = Show([1, 2]);
        Assert.Equal(complete, ArrRequestSyncRules.ArrComplete(request, null, Series((1, 8, 8), (2, count, files), (3, 5, 0))));
    }

    [Fact]
    public void A_season_arr_does_not_list_or_a_request_without_seasons_is_not_complete()
    {
        Assert.False(ArrRequestSyncRules.ArrComplete(Show([1, 4]), null, Series((1, 8, 8))));
        Assert.False(ArrRequestSyncRules.ArrComplete(Show([]), null, Series((1, 8, 8))));
        Assert.False(ArrRequestSyncRules.ArrComplete(Show([1]), null, new ArrSeries(41, "Show", null, null)));
    }

    [Fact]
    public void Aired_episodes_are_null_when_a_requested_season_has_none()
    {
        var aired = RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [1], [3] = [1] }));
        Assert.Equal([(1, new[] { 1, 2 }), (2, new[] { 1 })], aired!.OrderBy(a => a.Key).Select(a => (a.Key, a.Value.ToArray())));

        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [] })));
        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1] })));
        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1])));
    }

    [Fact]
    public void Local_presence_needs_every_requested_season_in_full()
    {
        var both = new TitlePresence(LocalPresence.Partial, new Dictionary<int, LocalPresence> { [1] = LocalPresence.Full, [2] = LocalPresence.Full }, null);
        var partial = new TitlePresence(LocalPresence.Partial, new Dictionary<int, LocalPresence> { [1] = LocalPresence.Full, [2] = LocalPresence.Partial }, null);
        Assert.True(RequestSyncRules.LocallyPresent(Show([1, 2]), both));
        Assert.False(RequestSyncRules.LocallyPresent(Show([1, 2]), partial));
        Assert.False(RequestSyncRules.LocallyPresent(Show([1, 3]), both));
        Assert.True(RequestSyncRules.LocallyPresent(Movie(), new TitlePresence(LocalPresence.Full, new Dictionary<int, LocalPresence>(), null)));
        Assert.False(RequestSyncRules.LocallyPresent(Movie(), TitlePresence.None));
    }

    [Fact]
    public void Aired_episodes_are_refreshed_at_most_daily_and_only_for_a_season_without_any()
    {
        var day = TimeSpan.FromDays(1);
        var withEmpty = new Dictionary<int, List<int>> { [1] = [1], [2] = [] };
        Assert.True(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, null), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, Start.AddHours(-23)), Start, day));
        Assert.True(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, Start.AddDays(-1)), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Show([1], withEmpty, null), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Movie(), Start, day));
    }

    [Fact]
    public void Downloads_sum_the_records_of_an_entry_and_skip_foreign_entries()
    {
        var instance = Guid.CreateVersion7();
        var eta = Start.AddMinutes(30);
        var records = new[]
        {
            new ArrQueueRecord(600, 300, Start.AddMinutes(10)) { SeriesId = 41, SeasonNumber = 1 },
            new ArrQueueRecord(400, 100, eta) { SeriesId = 41, SeasonNumber = 1 },
            new ArrQueueRecord(100, 100, null) { SeriesId = 42 },
            new ArrQueueRecord(0, 0, null) { SeriesId = 43 },
            new ArrQueueRecord(100, 10, null) { SeriesId = 99 },
            new ArrQueueRecord(100, 10, null),
        };
        var downloads = ArrRequestSyncRules.Downloads(instance, ArrKind.Sonarr, records, new HashSet<int> { 41, 42, 43 });
        Assert.Equal(
            [new RequestDownload(instance, "41", 0.6, eta), new RequestDownload(instance, "42", 0, null), new RequestDownload(instance, "43", 0, null)],
            downloads);

        var movie = ArrRequestSyncRules.Downloads(instance, ArrKind.Radarr, [new ArrQueueRecord(1000, 580, null) { MovieId = 31, SeriesId = 41 }], new HashSet<int> { 31, 41 });
        Assert.Equal([new RequestDownload(instance, "31", 0.42, null)], movie);
    }

    [Fact]
    public void Schedule_runs_at_once_then_every_interval_and_early_after_a_quiet_trigger()
    {
        var time = new FakeTimeProvider(Start);
        var schedule = new RequestSyncSchedule(time, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1));
        Assert.True(schedule.IsDue());
        schedule.Started();
        Assert.False(schedule.IsDue());

        time.Advance(TimeSpan.FromSeconds(10));
        schedule.Trigger();
        time.Advance(TimeSpan.FromSeconds(14));
        Assert.False(schedule.IsDue());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(schedule.IsDue());
        schedule.Started();
        Assert.False(schedule.Triggered);

        // Triggers every 10 s never fall quiet: the first one decides after one minute.
        for (var i = 0; i < 5; i++)
        {
            schedule.Trigger();
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.False(schedule.IsDue());
        }
        schedule.Trigger();
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(schedule.IsDue());
        schedule.Started();

        time.Advance(TimeSpan.FromSeconds(119));
        Assert.False(schedule.IsDue());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(schedule.IsDue());
    }

    [Fact]
    public void Download_snapshots_stay_ten_minutes_and_go_with_their_instance()
    {
        var time = new FakeTimeProvider(Start);
        var store = new RequestDownloadStore(time, Options.Create(new RequestSyncOptions()));
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        store.Set(a, [new RequestDownload(a, "31", 0.5, null)]);
        store.Set(b, [new RequestDownload(b, "41", 0.25, null)]);
        Assert.Equal(["31", "41"], store.Current.Select(d => d.EntryKey).Order());

        time.Advance(TimeSpan.FromMinutes(5));
        store.Set(b, [new RequestDownload(b, "41", 0.75, null)]);
        store.Retain(new HashSet<Guid> { a, b });
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal([0.5, 0.75], store.Current.OrderBy(d => d.EntryKey).Select(d => d.Progress));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["41"], store.Current.Select(d => d.EntryKey));

        store.Retain(new HashSet<Guid> { a });
        Assert.Empty(store.Current);
    }
}
