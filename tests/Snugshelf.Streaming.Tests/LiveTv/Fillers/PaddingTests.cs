using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Fillers.FillerKit;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>Pad: <c>Tail</c> clips with further attempts, then a looped <c>Fallback</c> clip, then item-less programs on the grid.</summary>
public class PaddingTests
{
    private readonly FillerKit _kit = new();

    private FillerRule TailOf(params long[] minutes) =>
        Rule(FillerRole.Tail, [.. minutes.Select((m, i) => _kit.Clip($"T{i + 1}", Min(m)))]);

    [Fact]
    public void Tail_fills_while_clips_fit_and_one_further_attempt_then_falls_back_to_dead_air()
    {
        var context = Context([TailOf(3, 3, 2)]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 7));

        Assert.Equal(
        [
            "Tail T1 08:00:00-08:03:00 0-180",
            "Tail T2 08:03:00-08:06:00 0-180",
            "Fallback - 08:06:00-08:07:00 0-0",
        ], _kit.Show(programs));
    }

    [Fact]
    public void Tail_takes_a_later_pick_that_fits_within_clip_count_attempts()
    {
        // Picks walk T1 T2 T3 T1 ...: T2 (5 min) misses the 4 minutes left after T1, the next attempt T3 fits.
        var context = Context([Rule(FillerRole.Tail, [_kit.Clip("T1", Min(3)), _kit.Clip("T2", Min(5)), _kit.Clip("T3", Min(4))])]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 7));

        Assert.Equal(["Tail T1 08:00:00-08:03:00 0-180", "Tail T3 08:03:00-08:07:00 0-240"], _kit.Show(programs));
    }

    [Fact]
    public void Fallback_clip_loops_after_the_tail_with_the_last_loop_cut()
    {
        var context = Context([TailOf(3, 3, 2), Rule(FillerRole.Fallback, [_kit.Clip("Loop", Sec(25))])]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 7));

        Assert.Equal(
        [
            "Tail T1 08:00:00-08:03:00 0-180",
            "Tail T2 08:03:00-08:06:00 0-180",
            "Fallback Loop 08:06:00-08:06:25 0-25",
            "Fallback Loop 08:06:25-08:06:50 0-25",
            "Fallback Loop 08:06:50-08:07:00 0-10",
        ], _kit.Show(programs));
    }

    [Fact]
    public void Gap_shorter_than_every_clip_becomes_one_cut_fallback()
    {
        var context = Context(
        [
            Rule(FillerRole.Tail, [_kit.Clip("Tail", Sec(60))]),
            Rule(FillerRole.Fallback, [_kit.Clip("Long", Sec(60))]),
        ]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 0, 50));

        Assert.Equal(["Fallback Long 08:00:00-08:00:50 0-50"], _kit.Show(programs));
    }

    [Fact]
    public void Two_second_fallback_over_thirty_minutes_gives_900_programs_without_holes()
    {
        var context = Context([Rule(FillerRole.Fallback, [_kit.Clip("Blip", Sec(2))])]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 30));

        Assert.Equal(900, programs.Count);
        Assert.All(programs, p => Assert.Equal((ProgramRole.Fallback, 0L, 2000L, Sec(2)),
            (p.Role, p.InMs, p.OutMs, EngineTime.LengthMs(p.StartsAt, p.EndsAt))));
        Assert.Equal(At(8, 0), programs[0].StartsAt);
        Assert.Equal(At(8, 30), programs[^1].EndsAt);
        Assert.All(programs.Zip(programs.Skip(1)), pair => Assert.Equal(pair.First.EndsAt, pair.Second.StartsAt));
    }

    [Fact]
    public void Clips_under_one_second_are_never_used()
    {
        var context = Context(
        [
            Rule(FillerRole.Tail, [_kit.Clip("Zero", 0), _kit.Clip("Half", 500)]),
            Rule(FillerRole.Fallback, [_kit.Clip("Zero", 0), _kit.Clip("Half", 500), _kit.Clip("Ten", Sec(10))]),
        ]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 0, 25));

        Assert.Equal(
        [
            "Fallback Ten 08:00:00-08:00:10 0-10",
            "Fallback Ten 08:00:10-08:00:20 0-10",
            "Fallback Ten 08:00:20-08:00:25 0-5",
        ], _kit.Show(programs));
    }

    [Fact]
    public void Only_short_clips_give_item_less_dead_air()
    {
        var context = Context(
        [
            Rule(FillerRole.Tail, [_kit.Clip("Zero", 0)]),
            Rule(FillerRole.Fallback, [_kit.Clip("Half", 500)]),
        ]);

        var programs = _kit.Planner.Pad(context, At(8, 0), At(8, 10));

        Assert.Equal(["Fallback - 08:00:00-08:10:00 0-0"], _kit.Show(programs));
    }

    [Fact]
    public void Dead_air_without_presets_ends_on_local_half_hours()
    {
        // 10:10 to 11:25 local (Berlin summer time) is 08:10 to 09:25 UTC.
        var programs = _kit.Planner.Pad(Context([]), At(8, 10), At(9, 25));

        Assert.Equal(
        [
            "Fallback - 08:10:00-08:30:00 0-0",
            "Fallback - 08:30:00-09:00:00 0-0",
            "Fallback - 09:00:00-09:25:00 0-0",
        ], _kit.Show(programs));
    }

    [Fact]
    public void Dead_air_with_round_starts_ends_at_each_round_start()
    {
        var programs = _kit.Planner.Pad(Context([], roundStartMinutes: 20), At(8, 10), At(9, 25));

        Assert.Equal(
        [
            "Fallback - 08:10:00-08:20:00 0-0",
            "Fallback - 08:20:00-08:40:00 0-0",
            "Fallback - 08:40:00-09:00:00 0-0",
            "Fallback - 09:00:00-09:20:00 0-0",
            "Fallback - 09:20:00-09:25:00 0-0",
        ], _kit.Show(programs));
    }

    [Fact]
    public void Empty_or_reversed_span_gives_nothing()
    {
        var context = Context([TailOf(3)]);

        Assert.Empty(_kit.Planner.Pad(context, At(8, 0), At(8, 0)));
        Assert.Empty(_kit.Planner.Pad(context, At(8, 5), At(8, 0)));
    }

    [Fact]
    public void Padding_resumed_after_any_kept_program_equals_the_one_shot_padding()
    {
        var tail = Rule(FillerRole.Tail,
            [_kit.Clip("T1", Min(3)), _kit.Clip("T2", Min(4)), _kit.Clip("T3", Min(5)), _kit.Clip("T4", Min(7))],
            clipCount: 1, order: FillerOrder.Random);
        var fallback = Rule(FillerRole.Fallback, [_kit.Clip("Loop", Sec(40)), _kit.Clip("Loop2", Sec(35))], order: FillerOrder.Random);
        var movie = _kit.Movie("Heat", Min(30));
        var content = new EngineProgram(At(7, 30), At(8, 0), movie.ItemId, movie.VersionId, 0, Min(30), ProgramRole.Content,
            null, 5, "Heat");
        var oneShot = _kit.Planner.Pad(Context([tail, fallback], groupId: 5, kept: [content]), At(8, 0), At(8, 30));
        Assert.Contains(oneShot, p => p.Role == ProgramRole.Tail);
        Assert.Contains(oneShot, p => p.Role == ProgramRole.Fallback);

        for (var k = 1; k < oneShot.Count; k++)
        {
            var kept = oneShot.Take(k).Prepend(content).ToList();
            var rest = _kit.Planner.Pad(Context([tail, fallback], groupId: 5, kept: kept), kept[^1].EndsAt, At(8, 30));

            Assert.Equal(_kit.Show(oneShot.Skip(k)), _kit.Show(rest));
        }
    }

    [Fact]
    public void Dead_air_cut_off_a_grid_point_continues_on_the_grid_from_the_cut()
    {
        var cut = new EngineProgram(At(8, 0), At(8, 10), null, null, 0, 0, ProgramRole.Fallback, null, 3, string.Empty);

        var programs = _kit.Planner.Pad(Context([], groupId: 3, kept: [cut]), At(8, 10), At(9, 0));

        Assert.Equal(["Fallback - 08:10:00-08:30:00 0-0", "Fallback - 08:30:00-09:00:00 0-0"], _kit.Show(programs));
    }

    [Fact]
    public void Every_padding_program_carries_the_group_id()
    {
        var programs = _kit.Planner.Pad(Context([TailOf(3)], groupId: 77), At(8, 0), At(8, 40));

        Assert.Equal(Enumerable.Repeat(77L, programs.Count), programs.Select(p => p.GroupId));
        Assert.Equal(At(8, 40), programs[^1].EndsAt);
    }
}
