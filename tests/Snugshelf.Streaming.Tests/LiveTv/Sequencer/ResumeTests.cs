using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Sequencer.ScheduleHarness;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Stop rule, program cap, resume of a partial group, edits and purges, dead air (work package Scope "Engine" > Stop
/// rule, Resume, <c>RebuildFrom</c>, Caps, Padding; decisions BLK-1, N-BLK-1, N-MAJ-2 to N-MAJ-7).
/// </summary>
public class ResumeTests
{
    private static readonly DateTimeOffset Start = Monday.AddHours(18);

    private static ScheduleHarness MovieNight(out EngineEntry first, out EngineEntry second, out SourceItem x)
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        harness.BlockFillers[main.Id] = [Rule(FillerRole.PostRoll, 60, name: "Block post")];
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 60, name: "Channel post"));
        harness.ChannelFillers.Add(Rule(FillerRole.MidRoll, 30, clipCount: 2, intervalMinutes: 20));
        x = Movie("X", 50);
        first = harness.Entry(main, [x]);
        second = harness.Entry(main, [Movie("Y", 30)]);
        return harness;
    }

    [Fact]
    public void Stop_rule_lays_a_group_out_to_its_last_content_segment_and_leaves_its_post_roll_to_the_next_run()
    {
        var harness = MovieNight(out _, out _, out _);
        var oneShot = harness.Fresh();

        harness.Extend(Start.AddMinutes(10));
        var firstRun = harness.Programs.ToList();
        harness.Extend(Start.AddHours(3));
        oneShot.Extend(Start.AddHours(3));

        Assert.Equal(
        [
            "18:00-18:20 Content X", "18:20-18:20 MidRoll MidRoll B", "18:20-18:21 MidRoll MidRoll A", "18:21-18:41 Content X",
            "18:41-18:41 MidRoll MidRoll B", "18:41-18:42 MidRoll MidRoll A", "18:42-18:52 Content X",
        ], [.. firstRun.Select(p => $"{p.StartsAt:HH:mm}-{p.EndsAt:HH:mm} {p.Role} {p.Title}")]);
        Assert.Equal(ProgramRole.PostRoll, harness.Programs[firstRun.Count].Role);
        Assert.Equal(firstRun[0].GroupId, harness.Programs[firstRun.Count].GroupId);
        AssertSamePrograms(oneShot.Programs, harness.Programs);
    }

    [Fact]
    public void The_program_cap_writes_exactly_the_cap_and_a_second_run_equals_the_uncapped_build()
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        harness.ChannelFillers.Add(Rule(FillerRole.PreRoll, 15, clipCount: 2));
        var show = NewId();
        var entry = harness.Entry(main, [Episode(show, 1, 1, "E1", 20), Episode(show, 1, 2, "E2", 20), Episode(show, 1, 3, "E3", 20)]);
        var uncapped = harness.Fresh();
        uncapped.Extend(Start.AddHours(2));
        harness.MaxPrograms = 4;

        var capped = harness.Extend(Start.AddHours(2));

        Assert.Equal(4, capped.Programs.Count);
        Assert.Equal(1, capped.Counters[EngineCounters.Capped]);
        Assert.Equal([ProgramRole.PreRoll, ProgramRole.PreRoll, ProgramRole.Content, ProgramRole.PreRoll], capped.Programs.Select(p => p.Role));
        Assert.Equal(1, harness.Positions[entry.Id].Index);
        harness.MaxPrograms = EngineInput.ProductionMaxPrograms;
        var rest = harness.Extend(Start.AddHours(2));
        Assert.Equal(0, rest.Counters[EngineCounters.Capped]);
        AssertSamePrograms(uncapped.Programs, harness.Programs);
        Assert.Equal(uncapped.Positions, harness.Positions);
    }

    [Fact]
    public void A_run_capped_inside_a_mid_roll_break_continues_the_group_with_its_id_and_picks()
    {
        var harness = MovieNight(out _, out _, out _);
        var oneShot = harness.Fresh();
        oneShot.Extend(Start.AddHours(3));
        harness.MaxPrograms = 2;

        harness.Extend(Start.AddHours(3));
        harness.MaxPrograms = EngineInput.ProductionMaxPrograms;
        var rest = harness.Extend(Start.AddHours(3));

        Assert.Equal(ProgramRole.MidRoll, harness.Programs[1].Role);
        Assert.Equal(ProgramRole.MidRoll, rest.Programs[0].Role);
        Assert.Equal(harness.Programs[0].GroupId, rest.Programs[0].GroupId);
        Assert.Equal(("MidRoll B", "MidRoll A"), (harness.Programs[1].Title, rest.Programs[0].Title));
        AssertSamePrograms(oneShot.Programs, harness.Programs);
    }

    [Fact]
    public void Deleting_the_running_entry_finishes_its_group_with_channel_wide_fillers_and_restarts_at_entry_0()
    {
        var harness = MovieNight(out var first, out _, out _);
        harness.Extend(Start.AddHours(3));
        var runningGroup = harness.Programs[0].GroupId;

        harness.DeleteEntry(first);
        harness.RebuildFrom(Start.AddMinutes(5), Start.AddHours(3));

        Assert.Equal(
        [
            "18:00-18:20 Content X", "18:20-18:21 PostRoll Channel post B", "18:21-18:41 Content Y", "18:41-18:41 MidRoll MidRoll A",
            "18:41-18:42 MidRoll MidRoll B", "18:42-18:52 Content Y", "18:52-18:53 PostRoll Block post A",
        ], harness.Summary(Start, Start.AddMinutes(53)));
        Assert.Equal(runningGroup, harness.Programs[1].GroupId);
        Assert.Null(harness.Programs[1].EntryId);
        harness.AssertTimeline();
    }

    [Fact]
    public void A_purged_running_program_ends_its_group_without_post_roll_and_the_next_starts_at_its_end()
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 60));
        var x = Movie("X", 50);
        harness.Entry(main, [x]);
        harness.Entry(main, [Movie("Y", 30)]);
        harness.Extend(Start.AddHours(3));

        harness.Purge(x);
        harness.RebuildFrom(Start.AddMinutes(5), Start.AddHours(3));

        Assert.Equal(["18:00-18:50 Content X", "18:50-19:20 Content Y", "19:20-19:21 PostRoll PostRoll A"],
            harness.Summary(Start, Start.AddMinutes(81)));
        Assert.Null(harness.Programs[0].ItemId);
        harness.AssertTimeline();
    }

    [Fact]
    public void Conditions_after_a_resume_compare_against_LastContent_even_when_it_left_the_sources()
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 60, condition: FillerCondition.SeriesChange));
        var show = NewId();
        var e1 = Episode(show, 1, 1, "E1", 30);
        harness.Entry(main, [e1, Episode(show, 1, 2, "E2", 30)]);
        harness.Extend(Start.AddMinutes(30));

        harness.RemoveFromSources(e1);
        harness.Extend(Start.AddHours(2));

        Assert.Equal(["18:00-18:30 Content E1", "18:30-19:00 Content E2", "19:00-19:30 Content E2"],
            harness.Summary(Start, Start.AddMinutes(90)));
    }

    [Fact]
    public void A_schedule_edit_while_content_runs_keeps_the_rest_of_the_group_and_its_picks()
    {
        var harness = MovieNight(out _, out var second, out _);
        harness.Extend(Start.AddHours(3));
        var oneShotGroup = harness.Programs.TakeWhile(p => p.GroupId == harness.Programs[0].GroupId).ToList();

        harness.Sources[second.Id] = [Movie("Z", 30)];
        harness.RebuildFrom(Start.AddMinutes(25), Start.AddHours(3));

        Assert.Equal(oneShotGroup, harness.Programs.Take(oneShotGroup.Count));
        Assert.Equal("Z", harness.Programs.First(p => p.Role == ProgramRole.Content && p.GroupId != oneShotGroup[0].GroupId).Title);
        harness.AssertTimeline();
    }

    [Fact]
    public void A_two_part_unit_rebuilt_inside_part_1_equals_the_one_shot_build()
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 60, condition: FillerCondition.SeriesChange));
        var show = NewId();
        harness.Entry(main, [Episode(show, 1, 1, "Two (1)", 20), Episode(show, 1, 2, "Two (2)", 20), Episode(show, 1, 3, "Single", 20)],
            mode: SchedulePlayMode.Count, count: 1, keepTogether: true, kind: ScheduleSourceKind.Season);
        harness.Entry(main, [Movie("M", 10)]);
        var oneShot = harness.Fresh();
        oneShot.Extend(Start.AddHours(4));

        harness.Extend(Start.AddHours(4));
        harness.RebuildFrom(Start.AddMinutes(5), Start.AddHours(4));

        AssertSamePrograms(oneShot.Programs, harness.Programs);
        Assert.Equal(oneShot.Positions, harness.Positions);
        Assert.Equal(["18:00-18:20 Content Two (1)", "18:20-18:40 Content Two (2)", "18:40-18:41 PostRoll PostRoll A"],
            harness.Summary(Start, Start.AddMinutes(41)));
    }

    [Theory]
    [InlineData(null, "10:00-10:07 Fallback, 10:07-11:07 Content Movie")]
    [InlineData(30, "10:00-10:07 Fallback, 10:07-10:30 Fallback, 10:30-11:30 Content Movie")]
    public void A_schedule_put_during_dead_air_starts_content_at_the_point_or_the_next_round_start(int? rounds, string expected)
    {
        var epoch = Monday.AddHours(6);
        var harness = new ScheduleHarness(epoch, roundStartMinutes: rounds);
        harness.Extend(epoch.AddHours(6));

        var block = harness.Block(EveryDay, 6);
        harness.Entry(block, [Movie("Movie", 60)]);
        harness.RebuildFrom(Monday.AddHours(10).AddMinutes(7), epoch.AddHours(8));

        var programs = harness.Programs.Where(p => p.StartsAt >= Monday.AddHours(10)).Take(expected.Split(", ").Length);
        Assert.Equal(expected, string.Join(", ", programs.Select(p => $"{p.StartsAt:HH:mm}-{p.EndsAt:HH:mm} {p.Role}{(p.ItemId is null ? "" : " " + p.Title)}")));
        harness.AssertTimeline();
    }

    [Fact]
    public void An_edit_whose_first_decided_block_already_ended_starts_with_entry_0_of_the_block_running_now()
    {
        var epoch = Monday.AddHours(6);
        var harness = new ScheduleHarness(epoch, roundStartMinutes: 30);
        harness.Extend(epoch.AddHours(6));

        var morning = harness.Block(EveryDay, 6);
        var late = harness.Block(EveryDay, 10);
        harness.Entry(morning, [Movie("Morning", 60)]);
        harness.Entry(late, [Movie("Late", 60)]);
        harness.RebuildFrom(Monday.AddHours(10).AddMinutes(7), epoch.AddHours(8));

        Assert.Equal(["10:00-10:30 Fallback (no item) x2", "10:30-11:30 Content Late"],
            harness.Summary(Monday.AddHours(10), Monday.AddHours(11)));
        Assert.Equal(Monday.AddHours(10).AddMinutes(7), harness.Programs.Single(p => p.StartsAt == Monday.AddHours(10)).EndsAt);
        harness.AssertTimeline();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(15)]
    public void An_empty_channel_is_item_less_fallback_on_the_grid_with_one_padding_group_per_day(int? rounds)
    {
        var epoch = Monday.AddHours(10).AddMinutes(10);
        var harness = new ScheduleHarness(epoch, roundStartMinutes: rounds);

        harness.Extend(epoch.AddHours(48));

        Assert.All(harness.Programs, p => Assert.Equal((ProgramRole.Fallback, (Guid?)null, ""), (p.Role, p.ItemId, p.Title)));
        Assert.All(harness.Programs, p => Assert.Equal(0, p.EndsAt.Minute % (rounds ?? 30)));
        Assert.All(harness.Programs, p => Assert.True(p.EndsAt - p.StartsAt <= TimeSpan.FromMinutes(rounds ?? 30)));
        Assert.Equal(epoch.AddMinutes(rounds is null ? 20 : 5), harness.Programs[0].EndsAt);
        Assert.Equal(3, harness.Programs.Select(p => p.GroupId).Distinct().Count());
        Assert.Equal(Monday.AddDays(1), harness.Programs.First(p => p.GroupId != harness.Programs[0].GroupId).StartsAt);
        harness.AssertTimeline();
    }

    [Fact]
    public void An_occurrence_without_content_is_a_padding_only_group_of_its_own()
    {
        var harness = new ScheduleHarness(Start);
        var evening = harness.Block(EveryDay, 18);
        var morning = harness.Block(EveryDay, 6);
        harness.Entry(evening, [Movie("Evening", 60)]);
        harness.Entry(morning, []);

        harness.Extend(Start.AddDays(1).AddHours(1));

        var morningPrograms = harness.Programs.Where(p => p.StartsAt >= Start.AddHours(12) && p.StartsAt < Start.AddDays(1)).ToList();
        Assert.Equal(24, morningPrograms.Count);
        Assert.Single(morningPrograms.Select(p => p.GroupId).Distinct());
        Assert.All(morningPrograms, p => Assert.Equal((ProgramRole.Fallback, (Guid?)null, (Guid?)null), (p.Role, p.ItemId, p.EntryId)));
        Assert.NotEqual(harness.Programs.Last(p => p.StartsAt < Start.AddHours(12)).GroupId, morningPrograms[0].GroupId);
        Assert.Equal("Evening", harness.Programs.First(p => p.StartsAt == Start.AddDays(1)).Title);
        harness.AssertTimeline();
    }

    [Fact]
    public void A_hole_in_the_timeline_restarts_at_the_resume_start_with_the_stored_positions()
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        var show = NewId();
        var entry = harness.Entry(main, [Episode(show, 1, 1, "E1", 30), Episode(show, 1, 2, "E2", 30), Episode(show, 1, 3, "E3", 30)]);
        harness.Extend(Start.AddMinutes(30));

        var later = Start.AddDays(2).AddMinutes(10);
        var built = harness.Input(later.AddMinutes(20), harness.Positions);
        var output = harness.Engine.Build(built with { Resume = built.Resume with { Start = later } });

        Assert.Equal(later, output.Programs[0].StartsAt);
        Assert.Equal("E2", output.Programs[0].Title);
        Assert.Equal(2, output.Positions[entry.Id].Index);
    }
}
