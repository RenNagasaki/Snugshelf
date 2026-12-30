using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrRequestSyncRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static ArrSeries Series(params (int Number, int Count, int Files)[] seasons) => new(41, "Show", "/tv/Show", null)
    {
        Seasons = [.. seasons.Select(s => new ArrSeason(s.Number, true) { Statistics = new ArrSeasonStatistics(s.Count, s.Files) })],
    };

    private static bool Complete(IReadOnlyList<int>? seasons, ArrSeries? series) => ArrRequestSyncRules.ArrComplete(ServiceRules.Series, seasons, null, series);

    [Fact]
    public void A_movie_is_complete_in_arr_only_with_a_file()
    {
        Assert.True(ArrRequestSyncRules.ArrComplete(ServiceRules.Movie, null, new ArrMovie(31, "M", "/movies/M", true, null), null));
        Assert.False(ArrRequestSyncRules.ArrComplete(ServiceRules.Movie, null, new ArrMovie(31, "M", "/movies/M", false, null), null));
        Assert.False(ArrRequestSyncRules.ArrComplete(ServiceRules.Movie, null, null, null));
    }

    [Theory]
    [InlineData(10, 10, true)]
    [InlineData(10, 11, true)]
    [InlineData(10, 9, false)]
    [InlineData(0, 0, false)]
    public void A_series_season_is_complete_when_every_counted_episode_has_a_file(int count, int files, bool complete) =>
        Assert.Equal(complete, Complete([1, 2], Series((1, 8, 8), (2, count, files), (3, 5, 0))));

    [Fact]
    public void A_season_arr_does_not_list_or_a_request_without_seasons_is_not_complete()
    {
        Assert.False(Complete([1, 4], Series((1, 8, 8))));
        Assert.False(Complete([], Series((1, 8, 8))));
        Assert.False(Complete(null, Series((1, 8, 8))));
        Assert.False(Complete([1], new ArrSeries(41, "Show", null, null)));
    }

    [Fact]
    public void Downloads_sum_the_records_of_an_entry_and_skip_foreign_entries()
    {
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

        Assert.Equal(
            [new RequestQueueEntry("41", 0.6, eta), new RequestQueueEntry("42", 0, null), new RequestQueueEntry("43", 0, null)],
            ArrRequestSyncRules.Downloads(ArrKind.Sonarr, records, new HashSet<int> { 41, 42, 43 }));
        Assert.Equal(
            [new RequestQueueEntry("31", 0.42, null)],
            ArrRequestSyncRules.Downloads(ArrKind.Radarr, [new ArrQueueRecord(1000, 580, null) { MovieId = 31, SeriesId = 41 }], new HashSet<int> { 31, 41 }));
    }

    [Theory]
    [InlineData(100, 150, 0)]
    [InlineData(100, -5, 1)]
    [InlineData(-100, 50, 0)]
    public void Sizes_out_of_range_keep_the_progress_between_0_and_1(double size, double left, double progress) =>
        Assert.Equal([new RequestQueueEntry("31", progress, null)],
            ArrRequestSyncRules.Downloads(ArrKind.Radarr, [new ArrQueueRecord(size, left, null) { MovieId = 31 }], new HashSet<int> { 31 }));
}
