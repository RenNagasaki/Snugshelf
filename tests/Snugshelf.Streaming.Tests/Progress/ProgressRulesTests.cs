using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Streaming.Progress;

namespace Snugshelf.Streaming.Tests.Progress;

/// <summary>Schwelle, Fortsetzen-Punkt, „Nächste Folge“ und Cursor der Historie ohne DB (Plan <c>m3-progress</c>).</summary>
public sealed class ProgressRulesTests
{
    private static readonly PlaybackSettings Settings = new();
    private static readonly TimeSpan Runtime = TimeSpan.FromMinutes(100);

    private static long Minutes(double minutes) => TimeSpan.FromMinutes(minutes).Ticks;

    [Fact]
    public void Threshold_is_watched_percent_of_the_runtime_and_missing_without_one()
    {
        Assert.Equal(Minutes(90), ProgressRules.ThresholdTicks(Settings, Runtime));
        Assert.Null(ProgressRules.ThresholdTicks(Settings, null));
        Assert.Null(ProgressRules.ThresholdTicks(Settings, TimeSpan.Zero));
        Assert.True(ProgressRules.Reached(Minutes(90), Minutes(90)));
        Assert.False(ProgressRules.Reached(Minutes(90), Minutes(90) - 1));
        Assert.False(ProgressRules.Reached(null, long.MaxValue));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1.99, 0)]
    [InlineData(2, 2)]
    [InlineData(50, 50)]
    [InlineData(89.9, 89.9)]
    [InlineData(90, 0)]
    [InlineData(99, 0)]
    public void Stored_position_is_zero_below_resume_seconds_and_from_the_threshold(double minutes, double expected) =>
        Assert.Equal(Minutes(expected), ProgressRules.StoredPosition(Settings, ProgressRules.ThresholdTicks(Settings, Runtime), Minutes(minutes)));

    [Fact]
    public void Without_runtime_every_resume_position_is_stored()
    {
        Assert.Equal(Minutes(99), ProgressRules.StoredPosition(Settings, null, Minutes(99)));
        Assert.True(ProgressRules.IsResume(Settings, Minutes(2)));
        Assert.False(ProgressRules.IsResume(Settings, Minutes(2) - 1));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 3, true)]
    [InlineData(10, 15, true)]
    [InlineData(10, 10, false)]
    [InlineData(10, 5, false)]
    [InlineData(10, 0, false)]
    public void A_channel_session_moves_a_stored_resume_point_only_forward(double storedMinutes, double minutes, bool expected) =>
        Assert.Equal(expected, ProgressRules.ChannelMovesPosition(Minutes(storedMinutes), Minutes(minutes)));

    private static readonly Guid Show = Guid.CreateVersion7();

    private static NextUpEpisode Episode(int? season, int? number, bool watched = false, bool hasFile = true) =>
        new(Guid.CreateVersion7(), Show, season, number, hasFile, watched);

    [Fact]
    public void Next_up_crosses_seasons_and_skips_specials_missing_files_and_watched()
    {
        var special = Episode(0, 1);
        var s1e1 = Episode(1, 1, watched: true);
        var s1e2 = Episode(1, 2, hasFile: false);
        var s1e3 = Episode(1, 3, watched: true);
        var s2e1 = Episode(2, 1);
        var unnumbered = Episode(2, null);
        var all = new[] { unnumbered, s2e1, s1e3, s1e2, s1e1, special };

        Assert.Equal(s2e1, NextUpRules.Next(all, s1e1));
        Assert.Equal(unnumbered, NextUpRules.Next(all, s2e1));
        Assert.Null(NextUpRules.Next(all, unnumbered));
    }

    [Fact]
    public void Last_watched_among_equal_times_is_the_highest_episode()
    {
        var a = Episode(1, 1);
        var b = Episode(1, 3);
        var c = Episode(1, 2);
        Assert.Equal(b, NextUpRules.LastWatched([a, b, c]));
        var unnumbered = Episode(1, null);
        Assert.Equal(unnumbered, NextUpRules.LastWatched([unnumbered, b]));
    }

    [Fact]
    public void History_cursor_round_trips_and_rejects_garbage()
    {
        var cursor = new HistoryCursor(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero).AddTicks(10), Guid.CreateVersion7());
        Assert.Equal(cursor, HistoryCursor.Decode(cursor.Encode()));
        Assert.Null(HistoryCursor.Decode("kaputt"));
        Assert.Null(HistoryCursor.Decode(""));
        Assert.Null(HistoryCursor.Decode("aDE6eDp5"));
    }

    [Fact]
    public void Origins_default_to_session_and_import_and_unknown_is_rejected()
    {
        Assert.Equal([PlayOrigin.Session, PlayOrigin.Import], PlayHistory.ParseOrigins(null));
        Assert.Equal([PlayOrigin.Manual, PlayOrigin.Session], PlayHistory.ParseOrigins(" Manual, session ,manual"));
        Assert.Null(PlayHistory.ParseOrigins("session,plex"));
    }
}
