using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Tests;

/// <summary>
/// The held rule over the bulk call (D148), from <c>tests/fixtures/arr/library</c> (shape of <c>MovieResource</c> and
/// <c>SeriesResource</c> with <c>SeasonStatisticsResource.totalEpisodeCount</c>, develop; values invented).
/// </summary>
public sealed class ArrLibraryRowsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Guid Instance = Guid.Parse("0193a000-0000-7000-8000-000000000001");

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static List<T> Fixture<T>(string name) =>
        JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "arr", "library", name)), Json)!;

    private static List<(int Entry, DiscoverKind Kind, string? Tmdb, string? Tvdb, int Profile, string? Seasons)> Rows(ArrBulkEntries bulk) =>
        [.. ArrLibraryRows.From(Instance, bulk, Now).Select(r =>
        {
            Assert.Equal((Instance, Now), (r.ArrInstanceId, r.SyncedAt));
            return (r.EntryId, r.Kind, r.TmdbId, r.TvdbId, r.QualityProfileId, r.HeldSeasons is null ? null : string.Join(',', r.HeldSeasons));
        })];

    [Fact]
    public void Movies_monitored_or_with_a_file_are_held_and_neither_gives_no_row()
    {
        var rows = Rows(new ArrBulkEntries(Fixture<ArrMovie>("radarr-movie.json"), []));

        // 101 monitored without file, 102 unmonitored with file, 103 neither.
        Assert.Equal(
        [
            (101, DiscoverKind.Movie, "810101", null, 6, null),
            (102, DiscoverKind.Movie, "810102", null, 7, null),
        ], rows);
    }

    [Fact]
    public void Series_hold_complete_and_monitored_seasons_only()
    {
        var rows = Rows(new ArrBulkEntries([], Fixture<ArrSeries>("sonarr-series.json")));

        // 201: season 1 complete, season 2 monitored; specials, season 3 (neither), season 4 (1 of 10 files) and season 5
        // (no episodes) are not held. 202: unmonitored series with only a monitored season and no files. 203: TVDB id only.
        Assert.Equal(
        [
            (201, DiscoverKind.Show, "920201", "370201", 4, "1,2"),
            (203, DiscoverKind.Show, null, "370203", 5, "1"),
        ], rows);
    }

    [Fact]
    public void Without_statistics_a_season_is_held_only_when_monitored_and_entries_without_ids_or_repeated_ids_count_once()
    {
        var series = new List<ArrSeries>
        {
            new(1, "A", "/tv/a", null) { TvdbId = 11, Monitored = true, Seasons = [new ArrSeason(1, true), new ArrSeason(2, false)] },
            new(1, "A again", "/tv/a", null) { TvdbId = 99, Monitored = true, Seasons = [new ArrSeason(3, true)] },
            new(2, "No ids", "/tv/b", null) { Monitored = true, Seasons = [new ArrSeason(1, true)] },
            new(3, "No seasons", "/tv/c", null) { TvdbId = 13, Monitored = true },
        };
        var movies = new List<ArrMovie> { new(4, "No tmdb", "/movies/d", true, null) { Monitored = true, TmdbId = 0 } };

        Assert.Equal([(1, DiscoverKind.Show, null, "11", 0, "1")], Rows(new ArrBulkEntries(movies, series)));
    }

    [Fact]
    public void Same_content_compares_everything_but_id_and_time()
    {
        var stored = ArrLibraryRows.From(Instance, new ArrBulkEntries([], Fixture<ArrSeries>("sonarr-series.json")), Now)[0];
        var fresh = ArrLibraryRows.From(Instance, new ArrBulkEntries([], Fixture<ArrSeries>("sonarr-series.json")), Now.AddHours(1))[0];

        Assert.True(ArrLibraryRows.SameContent(stored, fresh));
        fresh.HeldSeasons = [1];
        Assert.False(ArrLibraryRows.SameContent(stored, fresh));
        fresh.HeldSeasons = [1, 2];
        fresh.QualityProfileId = 9;
        Assert.False(ArrLibraryRows.SameContent(stored, fresh));
        fresh.QualityProfileId = 4;
        fresh.TmdbId = null;
        Assert.False(ArrLibraryRows.SameContent(stored, fresh));
    }
}
