using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.Tests.LiveTv.Engine;

/// <summary>
/// LIVE_TV "Time zone and daylight-saving rules": 7-day windows over each change in Europe/Berlin and America/New_York
/// plus Asia/Kolkata (no daylight saving, :30 offset). Expectations are literal UTC instants (computed independently).
/// </summary>
public class CalendarTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private static readonly TimeZoneInfo Kolkata = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    private static readonly WeekDays Daily = WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday
        | WeekDays.Friday | WeekDays.Saturday | WeekDays.Sunday;

    private readonly ScheduleCalendar _calendar = new();

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0, int year = 2026) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static EngineBlock Block(int index, WeekDays days, int hour, int minute = 0) =>
        new(Guid.CreateVersion7(), index, days, new TimeOnly(hour, minute));

    private string[] Week(TimeZoneInfo zone, DateTimeOffset from, params (string Name, EngineBlock Block)[] blocks)
    {
        var names = blocks.ToDictionary(b => b.Block.Id, b => b.Name);
        var occurrences = _calendar.Occurrences(zone, [.. blocks.Select(b => b.Block)], from, from.AddDays(7));
        Assert.All(occurrences, o => Assert.Equal(TimeSpan.Zero, o.Start.Offset));
        return [.. occurrences.Select(o => string.Create(CultureInfo.InvariantCulture,
            $"{names[o.Block.Id]} {o.Start:MM-ddTHH:mm}-{o.End:MM-ddTHH:mm}"))];
    }

    [Fact]
    public void Berlin_spring_forward_week_starts_a_gap_block_at_the_end_of_the_gap()
    {
        var week = Week(Berlin, Utc(3, 26, 0), ("Night", Block(0, Daily, 2, 30)), ("Day", Block(1, Daily, 18)));

        Assert.Equal(
        [
            "Day 03-25T17:00-03-26T01:30", "Night 03-26T01:30-03-26T17:00", "Day 03-26T17:00-03-27T01:30",
            "Night 03-27T01:30-03-27T17:00", "Day 03-27T17:00-03-28T01:30", "Night 03-28T01:30-03-28T17:00",
            "Day 03-28T17:00-03-29T01:00", "Night 03-29T01:00-03-29T16:00", "Day 03-29T16:00-03-30T00:30",
            "Night 03-30T00:30-03-30T16:00", "Day 03-30T16:00-03-31T00:30", "Night 03-31T00:30-03-31T16:00",
            "Day 03-31T16:00-04-01T00:30", "Night 04-01T00:30-04-01T16:00", "Day 04-01T16:00-04-02T00:30",
        ], week);
    }

    [Fact]
    public void Berlin_fall_back_week_starts_a_block_in_the_repeated_hour_once()
    {
        var week = Week(Berlin, Utc(10, 22, 0), ("Night", Block(0, Daily, 2, 30)), ("Day", Block(1, Daily, 18)));

        Assert.Equal(
        [
            "Day 10-21T16:00-10-22T00:30", "Night 10-22T00:30-10-22T16:00", "Day 10-22T16:00-10-23T00:30",
            "Night 10-23T00:30-10-23T16:00", "Day 10-23T16:00-10-24T00:30", "Night 10-24T00:30-10-24T16:00",
            "Day 10-24T16:00-10-25T00:30", "Night 10-25T00:30-10-25T17:00", "Day 10-25T17:00-10-26T01:30",
            "Night 10-26T01:30-10-26T17:00", "Day 10-26T17:00-10-27T01:30", "Night 10-27T01:30-10-27T17:00",
            "Day 10-27T17:00-10-28T01:30", "Night 10-28T01:30-10-28T17:00", "Day 10-28T17:00-10-29T01:30",
        ], week);
    }

    [Fact]
    public void New_York_spring_forward_week()
    {
        var week = Week(NewYork, Utc(3, 5, 0), ("Night", Block(0, Daily, 2, 30)), ("Day", Block(1, Daily, 18)));

        Assert.Equal(
        [
            "Day 03-04T23:00-03-05T07:30", "Night 03-05T07:30-03-05T23:00", "Day 03-05T23:00-03-06T07:30",
            "Night 03-06T07:30-03-06T23:00", "Day 03-06T23:00-03-07T07:30", "Night 03-07T07:30-03-07T23:00",
            "Day 03-07T23:00-03-08T07:00", "Night 03-08T07:00-03-08T22:00", "Day 03-08T22:00-03-09T06:30",
            "Night 03-09T06:30-03-09T22:00", "Day 03-09T22:00-03-10T06:30", "Night 03-10T06:30-03-10T22:00",
            "Day 03-10T22:00-03-11T06:30", "Night 03-11T06:30-03-11T22:00", "Day 03-11T22:00-03-12T06:30",
        ], week);
    }

    [Fact]
    public void New_York_fall_back_week_uses_the_first_pass_of_the_repeated_hour()
    {
        var week = Week(NewYork, Utc(10, 29, 0), ("Night", Block(0, Daily, 1, 30)), ("Day", Block(1, Daily, 18)));

        Assert.Equal(
        [
            "Day 10-28T22:00-10-29T05:30", "Night 10-29T05:30-10-29T22:00", "Day 10-29T22:00-10-30T05:30",
            "Night 10-30T05:30-10-30T22:00", "Day 10-30T22:00-10-31T05:30", "Night 10-31T05:30-10-31T22:00",
            "Day 10-31T22:00-11-01T05:30", "Night 11-01T05:30-11-01T23:00", "Day 11-01T23:00-11-02T06:30",
            "Night 11-02T06:30-11-02T23:00", "Day 11-02T23:00-11-03T06:30", "Night 11-03T06:30-11-03T23:00",
            "Day 11-03T23:00-11-04T06:30", "Night 11-04T06:30-11-04T23:00", "Day 11-04T23:00-11-05T06:30",
        ], week);
    }

    [Fact]
    public void Kolkata_week_without_daylight_saving_keeps_the_half_hour_offset()
    {
        var week = Week(Kolkata, Utc(3, 26, 0), ("Night", Block(0, Daily, 2, 30)), ("Day", Block(1, Daily, 18)));

        Assert.Equal(
        [
            "Night 03-25T21:00-03-26T12:30", "Day 03-26T12:30-03-26T21:00", "Night 03-26T21:00-03-27T12:30",
            "Day 03-27T12:30-03-27T21:00", "Night 03-27T21:00-03-28T12:30", "Day 03-28T12:30-03-28T21:00",
            "Night 03-28T21:00-03-29T12:30", "Day 03-29T12:30-03-29T21:00", "Night 03-29T21:00-03-30T12:30",
            "Day 03-30T12:30-03-30T21:00", "Night 03-30T21:00-03-31T12:30", "Day 03-31T12:30-03-31T21:00",
            "Night 03-31T21:00-04-01T12:30", "Day 04-01T12:30-04-01T21:00", "Night 04-01T21:00-04-02T12:30",
        ], week);
    }

    [Fact]
    public void A_gap_block_resolving_onto_a_later_block_is_skipped_that_day()
    {
        var early = Block(0, Daily, 2, 30);
        var late = Block(1, Daily, 3);

        var occurrences = _calendar.Occurrences(Berlin, [early, late], Utc(3, 28, 0), Utc(3, 30, 2));

        Assert.Equal(
        [
            (late.Id, Utc(3, 27, 2), Utc(3, 28, 1, 30)),
            (early.Id, Utc(3, 28, 1, 30), Utc(3, 28, 2)),
            (late.Id, Utc(3, 28, 2), Utc(3, 29, 1)),
            (late.Id, Utc(3, 29, 1), Utc(3, 30, 0, 30)),
            (early.Id, Utc(3, 30, 0, 30), Utc(3, 30, 1)),
            (late.Id, Utc(3, 30, 1), Utc(3, 31, 0, 30)),
        ], occurrences.Select(o => (o.Block.Id, o.Start, o.End)));
    }

    [Fact]
    public void A_weekly_block_runs_until_the_next_block_start_and_contains_the_window_start()
    {
        var saturday = Block(0, WeekDays.Saturday, 22);
        var sunday = Block(1, WeekDays.Sunday, 8);

        var occurrences = _calendar.Occurrences(Berlin, [saturday, sunday], Utc(3, 28, 12), Utc(3, 29, 12));

        Assert.Equal(
        [
            (sunday.Id, Utc(3, 22, 7), Utc(3, 28, 21)),
            (saturday.Id, Utc(3, 28, 21), Utc(3, 29, 6)),
            (sunday.Id, Utc(3, 29, 6), Utc(4, 4, 20)),
        ], occurrences.Select(o => (o.Block.Id, o.Start, o.End)));
    }

    [Fact]
    public void No_blocks_or_an_empty_window_give_no_occurrences()
    {
        Assert.Empty(_calendar.Occurrences(Berlin, [], Utc(3, 28, 0), Utc(3, 29, 0)));
        Assert.Empty(_calendar.Occurrences(Berlin, [Block(0, WeekDays.None, 6)], Utc(3, 28, 0), Utc(3, 29, 0)));
        Assert.Empty(_calendar.Occurrences(Berlin, [Block(0, Daily, 6)], Utc(3, 28, 0), Utc(3, 28, 0)));
    }

    [Fact]
    public void A_single_daily_block_runs_from_day_to_day()
    {
        var block = Block(0, Daily, 6);

        var occurrences = _calendar.Occurrences(Kolkata, [block], Utc(6, 1, 1), Utc(6, 1, 2));

        Assert.Equal([(Utc(6, 1, 0, 30), Utc(6, 2, 0, 30))], occurrences.Select(o => (o.Start, o.End)));
    }

    [Fact]
    public void A_fixed_start_past_midnight_lies_on_the_next_date_even_inside_the_gap()
    {
        var saturday = Block(0, WeekDays.Saturday, 22);
        var sunday = Block(1, WeekDays.Sunday, 8);
        var night = _calendar.Occurrences(Berlin, [saturday, sunday], Utc(3, 28, 21), Utc(3, 28, 22)).Single();

        Assert.Equal([Utc(3, 29, 1)], _calendar.FixedStarts(Berlin, night, new TimeOnly(2, 30)));
        Assert.Equal([Utc(3, 28, 23, 30)], _calendar.FixedStarts(Berlin, night, new TimeOnly(0, 30)));
        Assert.Equal(Utc(3, 29, 1), _calendar.NextFixedStart(Berlin, night, new TimeOnly(2, 30), Utc(3, 28, 21)));
        Assert.Equal(Utc(3, 29, 1), _calendar.NextFixedStart(Berlin, night, new TimeOnly(2, 30), Utc(3, 29, 1)));
        Assert.Null(_calendar.NextFixedStart(Berlin, night, new TimeOnly(2, 30), Utc(3, 29, 1).AddMilliseconds(1)));
    }

    [Fact]
    public void A_fixed_start_outside_the_occurrence_is_skipped()
    {
        var morning = Block(0, Daily, 6);
        var evening = Block(1, Daily, 18);
        var day = _calendar.Occurrences(Berlin, [morning, evening], Utc(6, 1, 5), Utc(6, 1, 6)).Single();

        Assert.Empty(_calendar.FixedStarts(Berlin, day, new TimeOnly(19, 0)));
        Assert.Equal([Utc(6, 1, 4)], _calendar.FixedStarts(Berlin, day, new TimeOnly(6, 0)));
        Assert.Empty(_calendar.FixedStarts(Berlin, day, new TimeOnly(18, 0)));
    }

    [Fact]
    public void A_fixed_start_in_the_repeated_hour_starts_once_at_its_first_pass()
    {
        var evening = Block(0, Daily, 20);
        var night = _calendar.Occurrences(Berlin, [evening], Utc(10, 24, 19), Utc(10, 24, 20)).Single();

        Assert.Equal([Utc(10, 25, 0, 30)], _calendar.FixedStarts(Berlin, night, new TimeOnly(2, 30)));
    }

    [Fact]
    public void Thirty_minute_round_starts_across_the_spring_gap()
    {
        Assert.Equal([Utc(3, 29, 0), Utc(3, 29, 0, 30), Utc(3, 29, 1), Utc(3, 29, 1, 30)],
            _calendar.RoundStarts(Berlin, 30, Utc(3, 29, 0), Utc(3, 29, 2)));
    }

    [Fact]
    public void Sixty_minute_round_starts_include_both_passes_of_the_repeated_hour()
    {
        Assert.Equal([Utc(10, 24, 23), Utc(10, 25, 0), Utc(10, 25, 1), Utc(10, 25, 2)],
            _calendar.RoundStarts(Berlin, 60, Utc(10, 24, 23), Utc(10, 25, 2, 30)));
    }

    [Fact]
    public void Sixty_minute_round_starts_stay_on_local_full_hours_in_kolkata()
    {
        Assert.Equal([Utc(6, 1, 10, 30), Utc(6, 1, 11, 30)], _calendar.RoundStarts(Kolkata, 60, Utc(6, 1, 10, 10), Utc(6, 1, 12)));
        Assert.Equal(Utc(6, 1, 10, 30), _calendar.NextRoundStart(Kolkata, 30, Utc(6, 1, 10, 10)));
    }

    [Fact]
    public void Next_round_start_is_inclusive_and_never_inside_a_minute()
    {
        Assert.Equal(Utc(6, 1, 8), _calendar.NextRoundStart(Berlin, 30, Utc(6, 1, 8)));
        Assert.Equal(Utc(6, 1, 8, 30), _calendar.NextRoundStart(Berlin, 30, Utc(6, 1, 8).AddMilliseconds(1)));
        Assert.Equal(Utc(6, 1, 8, 15), _calendar.NextRoundStart(Berlin, 15, Utc(6, 1, 8, 7).AddSeconds(30)));
    }

    [Fact]
    public void Dead_air_grid_ends_at_the_next_half_hour_or_round_start()
    {
        Assert.Equal(Utc(6, 1, 8, 30), _calendar.NextGridPoint(Berlin, null, Utc(6, 1, 8, 10)));
        Assert.Equal(Utc(6, 1, 9), _calendar.NextGridPoint(Berlin, null, Utc(6, 1, 8, 30)));
        Assert.Equal(Utc(6, 1, 9), _calendar.NextGridPoint(Berlin, 60, Utc(6, 1, 8, 10)));
        Assert.Equal(Utc(6, 1, 8, 20), _calendar.NextGridPoint(Berlin, 10, Utc(6, 1, 8, 10)));
        Assert.Equal(Utc(3, 29, 1), _calendar.NextGridPoint(Berlin, null, Utc(3, 29, 0, 50)));
        Assert.Equal(Utc(6, 1, 10, 30), _calendar.NextGridPoint(Kolkata, null, Utc(6, 1, 10, 10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void Round_minutes_outside_one_to_sixty_are_refused(int minutes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _calendar.NextRoundStart(Berlin, minutes, Utc(6, 1, 8)));
    }

    [Fact]
    public void Resolve_rounds_to_whole_milliseconds_and_handles_gap_and_ambiguity()
    {
        Assert.Equal(Utc(3, 29, 1), ScheduleCalendar.Resolve(Berlin, new DateTime(2026, 3, 29, 2, 0, 0)));
        Assert.Equal(Utc(3, 29, 1), ScheduleCalendar.Resolve(Berlin, new DateTime(2026, 3, 29, 2, 59, 59, 999)));
        Assert.Equal(Utc(3, 29, 1), ScheduleCalendar.Resolve(Berlin, new DateTime(2026, 3, 29, 3, 0, 0)));
        Assert.Equal(Utc(10, 25, 0), ScheduleCalendar.Resolve(Berlin, new DateTime(2026, 10, 25, 2, 0, 0)));
        Assert.Equal(Utc(3, 8, 7), ScheduleCalendar.Resolve(NewYork, new DateTime(2026, 3, 8, 2, 15, 0)));
        Assert.Equal(Utc(6, 1, 0, 30), ScheduleCalendar.Resolve(Kolkata, new DateTime(2026, 6, 1, 6, 0, 0)));
        Assert.Equal(0, ScheduleCalendar.Resolve(Berlin, new DateTime(2026, 6, 1, 6, 0, 0).AddTicks(5)).UtcTicks % TimeSpan.TicksPerMillisecond);
    }
}
