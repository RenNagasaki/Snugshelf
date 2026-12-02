using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Sequencer.ScheduleHarness;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Play modes, the worst-case fit rule, the candidate start and overruns (work package Scope "Engine" > Play modes,
/// Overrun; decision Q2). A main block starts daily at 18:00 (UTC); a second block of 30-minute movies follows.
/// </summary>
public class PlayModeTests
{
    private static readonly DateTimeOffset Start = Monday.AddHours(18);

    private static ScheduleHarness Channel(int restHour, int restMinute, out EngineBlock main, int? roundStartMinutes = null)
    {
        var harness = new ScheduleHarness(Start, roundStartMinutes: roundStartMinutes);
        main = harness.Block(EveryDay, 18);
        var rest = harness.Block(EveryDay, restHour, restMinute);
        harness.Entry(rest, [Movie("Rest", 30)]);
        return harness;
    }

    [Fact]
    public void Count_two_plays_two_units_before_the_next_entry()
    {
        var harness = Channel(19, 30, out var main);
        var show = NewId();
        var count = harness.Entry(main, [Episode(show, 1, 1, "E1", 30), Episode(show, 1, 2, "E2", 30), Episode(show, 1, 3, "E3", 30)],
            mode: SchedulePlayMode.Count, count: 2);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddDays(1).AddHours(2));

        Assert.Equal(["18:00-18:30 Content E1", "18:30-19:00 Content E2", "19:00-19:30 Content M"],
            harness.Summary(Start, Start.AddMinutes(90)));
        Assert.Equal(["18:00-18:30 Content E3", "18:30-19:00 Content E1", "19:00-19:30 Content M"],
            harness.Summary(Start.AddDays(1), Start.AddDays(1).AddMinutes(90)));
        Assert.Equal((1, 1), (harness.Positions[count.Id].Round, harness.Positions[count.Id].Index));
        harness.AssertTimeline();
    }

    [Fact]
    public void Duration_60_with_25_and_40_minute_items_plays_one_and_pads_35_minutes_with_tail()
    {
        var harness = Channel(19, 30, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var duration = harness.Entry(main, [Movie("X", 25), Movie("Y", 40)], mode: SchedulePlayMode.Duration, durationMinutes: 60);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddMinutes(100));

        Assert.Equal(["18:00-18:25 Content X", "18:25-19:00 Tail x35", "19:00-19:30 Content M"],
            harness.Summary(Start, Start.AddMinutes(90)));
        Assert.Equal((0, 1), (harness.Positions[duration.Id].Round, harness.Positions[duration.Id].Index));
        harness.AssertTimeline();
    }

    [Fact]
    public void Duration_60_with_a_two_part_unit_of_2_x_35_minutes_places_nothing_and_does_not_advance()
    {
        var harness = Channel(19, 30, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var show = NewId();
        var duration = harness.Entry(main, [Episode(show, 1, 1, "Pilot (1)", 35), Episode(show, 1, 2, "Pilot (2)", 35)],
            mode: SchedulePlayMode.Duration, durationMinutes: 60, keepTogether: true, kind: ScheduleSourceKind.Season);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddMinutes(100));

        Assert.Equal(["18:00-19:00 Tail x60", "19:00-19:30 Content M"], harness.Summary(Start, Start.AddMinutes(90)));
        Assert.False(harness.Positions.ContainsKey(duration.Id));
        Assert.All(harness.Programs.Where(p => p.Role == ProgramRole.Tail && p.StartsAt < Start.AddHours(1)), p => Assert.Null(p.EntryId));
        harness.AssertTimeline();
    }

    [Fact]
    public void Worst_case_fit_counts_the_post_roll_even_when_the_next_item_is_of_the_same_show()
    {
        var harness = Channel(19, 30, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 120, condition: FillerCondition.SeriesChange));
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var show = NewId();
        harness.Entry(main, [Episode(show, 1, 1, "E1", 2), Episode(show, 1, 2, "E2", 56)],
            mode: SchedulePlayMode.Duration, durationMinutes: 60);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddMinutes(100));

        // E2 would end at 18:58 plus its post-roll at 19:00 if E1's post-roll is skipped, but the fit assumes it plays.
        Assert.Equal(["18:00-18:02 Content E1", "18:02-18:04 PostRoll PostRoll B", "18:04-19:00 Tail x56", "19:00-19:30 Content M"],
            harness.Summary(Start, Start.AddMinutes(90)));
    }

    [Fact]
    public void A_unit_that_fits_in_the_worst_case_starts_where_the_skipped_post_roll_would_have_started()
    {
        var harness = Channel(19, 30, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 120, condition: FillerCondition.SeriesChange));
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var show = NewId();
        harness.Entry(main, [Episode(show, 1, 1, "E1", 2), Episode(show, 1, 2, "E2", 54)],
            mode: SchedulePlayMode.Duration, durationMinutes: 60);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddMinutes(100));

        Assert.Equal(
        [
            "18:00-18:02 Content E1", "18:02-18:56 Content E2", "18:56-18:58 PostRoll PostRoll A", "18:58-19:00 Tail x2",
            "19:00-19:30 Content M",
        ], harness.Summary(Start, Start.AddMinutes(90)));
    }

    [Fact]
    public void The_fit_uses_the_post_roll_picks_of_the_group_id_the_unit_will_get()
    {
        var harness = Channel(19, 30, out var main);
        var postRoll = new FillerRule(FillerRole.PostRoll, NewId(), FillerCondition.Always, null, null, 8, 1, FillerOrder.Chronological,
            [Clip("Post 1 min", 60), Clip("Post 3 min", 180)]);
        harness.ChannelFillers.Add(postRoll);
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var show = NewId();
        harness.Entry(main, [Episode(show, 1, 1, "E1", 2), Episode(show, 1, 2, "E2", 54)],
            mode: SchedulePlayMode.Duration, durationMinutes: 60);
        harness.Entry(main, [Movie("M", 30)]);

        harness.Extend(Start.AddMinutes(100));

        // Group 1 (E1) picks the 3-minute clip, group 2 (E2) the 1-minute one: 18:05 + 54 + 1 ends exactly at 19:00.
        Assert.Equal(
        [
            "18:00-18:02 Content E1", "18:02-18:05 PostRoll Post 3 min", "18:05-18:59 Content E2", "18:59-19:00 PostRoll Post 1 min",
            "19:00-19:30 Content M",
        ], harness.Summary(Start, Start.AddMinutes(90)));
    }

    [Fact]
    public void Candidate_start_is_the_content_end_without_round_starts_and_the_next_round_start_with_them()
    {
        foreach (var (rounds, expected) in new (int?, string[])[]
        {
            (null, ["18:00-18:25 Content E1", "18:25-18:50 Content E2"]),
            (30, ["18:00-18:25 Content E1", "18:25-18:30 Tail x5", "18:30-18:55 Content E2"]),
        })
        {
            var harness = Channel(20, 0, out var main, rounds);
            harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 60, condition: FillerCondition.SeriesChange));
            harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
            var show = NewId();
            harness.Entry(main, [Episode(show, 1, 1, "E1", 25), Episode(show, 1, 2, "E2", 25)], mode: SchedulePlayMode.Count, count: 2);

            harness.Extend(Start.AddMinutes(60));

            Assert.Equal(expected, harness.Summary(Start, Start.AddMinutes(rounds is null ? 50 : 55)));
        }
    }

    [Fact]
    public void Flood_stops_before_a_group_that_would_cross_the_fixed_start()
    {
        var harness = Channel(21, 0, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        var flood = harness.Entry(main, [Movie("F1", 50), Movie("F2", 50), Movie("F3", 50)], mode: SchedulePlayMode.Flood);
        harness.Entry(main, [Movie("Z", 30)], fixedStart: new TimeOnly(20, 0));

        harness.Extend(Start.AddHours(3).AddMinutes(10));

        Assert.Equal(
        [
            "18:00-18:50 Content F1", "18:50-19:40 Content F2", "19:40-20:00 Tail x20", "20:00-20:30 Content Z",
            "20:30-21:00 Tail x30", "21:00-21:30 Content Rest",
        ], harness.Summary(Start, Start.AddHours(3).AddMinutes(30)));
        Assert.Equal(2, harness.Positions[flood.Id].Index);
        harness.AssertTimeline();
    }

    [Fact]
    public void An_overrun_of_7_minutes_slips_the_fixed_start_and_the_next_round_start_absorbs_it()
    {
        var harness = Channel(21, 0, out var main, roundStartMinutes: 30);
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 60));
        harness.Entry(main, [Movie("X", 67)]);
        harness.Entry(main, [Movie("Y", 30)], fixedStart: new TimeOnly(19, 0));

        harness.Extend(Start.AddHours(3).AddMinutes(30));

        Assert.Equal(["18:00-19:07 Content X", "19:07-19:37 Content Y", "19:37-20:00 Tail x23", "20:00-21:07 Content X"],
            harness.Summary(Start, Start.AddHours(2).AddMinutes(30)));
        Assert.Equal(Start.AddHours(3).AddMinutes(7), harness.Programs.First(p => p.Title == "Rest").StartsAt);
        harness.AssertTimeline();
    }

    [Fact]
    public void Multi_part_episodes_form_one_unit_only_with_a_part_marker()
    {
        var harness = Channel(23, 0, out var main);
        var show = NewId();
        harness.Entry(main,
        [
            Episode(show, 1, 1, "Pilot (1)", 10), Episode(show, 1, 2, "Pilot (2)", 10), Episode(show, 1, 3, "Episode I", 10),
            Episode(show, 1, 4, "Episode II", 10), Episode(show, 1, 5, "Finale - Part 1", 10), Episode(show, 1, 6, "Finale - Pt. II", 10),
        ], mode: SchedulePlayMode.Count, count: 1, keepTogether: true, kind: ScheduleSourceKind.Season);
        harness.Entry(main, [Movie("M", 10)]);

        harness.Extend(Start.AddMinutes(100));

        Assert.Equal(
        [
            "18:00-18:10 Content Pilot (1)", "18:10-18:20 Content Pilot (2)", "18:20-18:30 Content M",
            "18:30-18:40 Content Episode I", "18:40-18:50 Content M", "18:50-19:00 Content Episode II", "19:00-19:10 Content M",
            "19:10-19:20 Content Finale - Part 1", "19:20-19:30 Content Finale - Pt. II", "19:30-19:40 Content M",
        ], harness.Summary(Start, Start.AddMinutes(100)));
    }

    [Fact]
    public void Multi_part_marker_is_ignored_without_keep_together_and_on_a_show_of_other_seasons()
    {
        var harness = Channel(23, 0, out var main);
        var show = NewId();
        harness.Entry(main, [Episode(show, 1, 9, "Pilot (1)", 10), Episode(show, 2, 1, "Pilot (2)", 10)],
            mode: SchedulePlayMode.Count, count: 1, keepTogether: true, kind: ScheduleSourceKind.Show);
        harness.Entry(main, [Movie("M", 10)]);

        harness.Extend(Start.AddMinutes(40));

        Assert.Equal(["18:00-18:10 Content Pilot (1)", "18:10-18:20 Content M", "18:20-18:30 Content Pilot (2)", "18:30-18:40 Content M"],
            harness.Summary(Start, Start.AddMinutes(40)));
    }

    [Fact]
    public void Custom_title_replaces_the_content_title_and_every_program_of_a_group_carries_its_ids()
    {
        var harness = Channel(23, 0, out var main);
        harness.ChannelFillers.Add(Rule(FillerRole.PreRoll, 30));
        harness.ChannelFillers.Add(Rule(FillerRole.MidRoll, 30, intervalMinutes: 20));
        var entry = harness.Entry(main, [Movie("Original", 50)], customTitle: "Movie Night");

        harness.Extend(Start.AddMinutes(30));

        var group = harness.Programs.Where(p => p.GroupId == harness.Programs[0].GroupId).ToList();
        Assert.Equal([ProgramRole.PreRoll, ProgramRole.Content, ProgramRole.MidRoll, ProgramRole.Content, ProgramRole.MidRoll, ProgramRole.Content],
            group.Select(p => p.Role));
        Assert.All(group, p => Assert.Equal(entry.Id, p.EntryId));
        Assert.All(group.Where(p => p.Role == ProgramRole.Content), p => Assert.Equal("Movie Night", p.Title));
        Assert.Equal("PreRoll B", group[0].Title);
    }

    [Fact]
    public void Items_shorter_than_one_second_never_play_and_are_counted_as_skipped()
    {
        var harness = Channel(23, 0, out var main);
        var zero = Movie("Zero", 0);
        var half = Movie("Half", 0.5 / 60);
        harness.Entry(main, [zero, half, Movie("Long", 30)]);

        var output = harness.Extend(Start.AddMinutes(90));

        Assert.All(harness.Programs, p => Assert.NotEqual(zero.ItemId, p.ItemId));
        Assert.All(harness.Programs, p => Assert.NotEqual(half.ItemId, p.ItemId));
        Assert.Equal(2, output.Counters["livetv.skipped"]);
        Assert.Equal(0, output.Counters["livetv.capped"]);
    }
}
