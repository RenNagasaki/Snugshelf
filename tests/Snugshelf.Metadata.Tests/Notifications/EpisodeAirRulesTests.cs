using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Notifications;

namespace Snugshelf.Metadata.Tests.Notifications;

/// <summary>The window, season choice and watchlist-date rule of <c>episode-aired</c> (D155 (e)).</summary>
public sealed class EpisodeAirRulesTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DiscoverSeason Season(int number, string? airDate) =>
        new(number, null, 10, airDate is null ? null : DateOnly.Parse(airDate, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void The_first_run_and_an_already_checked_day_have_no_window()
    {
        var today = new DateOnly(2026, 12, 12);

        Assert.Null(EpisodeAirRules.Window(null, today));
        Assert.Null(EpisodeAirRules.Window(today, today));
        Assert.Null(EpisodeAirRules.Window(today.AddDays(1), today));
    }

    [Fact]
    public void The_window_excludes_the_checked_day_and_includes_today()
    {
        var window = EpisodeAirRules.Window(new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 12))!.Value;

        Assert.Equal((new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 12)), (window.Start, window.End));
        Assert.False(window.Contains(new DateOnly(2026, 12, 9)));
        Assert.True(window.Contains(new DateOnly(2026, 12, 10)));
        Assert.True(window.Contains(new DateOnly(2026, 12, 12)));
        Assert.False(window.Contains(new DateOnly(2026, 12, 13)));
    }

    [Fact]
    public void Only_running_regular_seasons_are_fetched()
    {
        var window = new AirWindow(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11));
        DiscoverSeason[] seasons =
        [
            Season(0, "2010-01-01"),
            Season(1, "2024-01-01"),
            Season(2, "2026-09-01"),
            Season(3, "2026-12-11"),
            Season(4, "2027-05-01"),
            Season(5, null),
        ];

        // Season 1 was replaced before the window by season 2; season 3 starts inside it; 4 and 5 have not started.
        Assert.Equal([2, 3], EpisodeAirRules.CandidateSeasons(seasons, window));
    }

    [Fact]
    public void A_season_followed_only_by_an_unannounced_one_stays_a_candidate()
    {
        var window = new AirWindow(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11));

        Assert.Equal([1], EpisodeAirRules.CandidateSeasons([Season(1, "2026-10-01"), Season(2, null)], window));
        Assert.Equal([], EpisodeAirRules.CandidateSeasons([Season(1, null)], window));
    }

    [Fact]
    public void The_watchlist_date_is_taken_in_the_server_zone()
    {
        // 23:30 UTC on the 10th is already the 11th in Berlin.
        var added = new DateTimeOffset(2026, 3, 10, 23, 30, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2026, 3, 11), EpisodeAirRules.DateIn(added, Berlin));
        Assert.False(EpisodeAirRules.Notifies(new DateOnly(2026, 3, 10), added, Berlin));
        Assert.True(EpisodeAirRules.Notifies(new DateOnly(2026, 3, 11), added, Berlin));
        Assert.True(EpisodeAirRules.Notifies(new DateOnly(2026, 3, 10), added, TimeZoneInfo.Utc));
    }
}
