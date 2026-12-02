using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Fillers.FillerKit;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>Suffix rule (decision N-BLK-1): a continued group returns exactly the rest of its one-shot layout.</summary>
public class SuffixTests
{
    private readonly FillerKit _kit = new();

    [Fact]
    public void After_clip_one_of_a_three_clip_break_come_clips_two_and_three_then_the_next_segment()
    {
        var rule = Rule(FillerRole.MidRoll, [_kit.Clip("M1", Sec(10)), _kit.Clip("M2", Sec(20)), _kit.Clip("M3", Sec(30))],
            clipCount: 3, mode: MidRollMode.Chapters);
        var movie = _kit.Movie("Heat", Min(50), Min(20));
        var oneShot = _kit.Planner.Layout(Context([rule]), movie).Programs;
        Assert.Equal(
        [
            "Content Heat 08:00:00-08:20:00 0-1200",
            "MidRoll M1 08:20:00-08:20:10 0-10",
            "MidRoll M2 08:20:10-08:20:30 0-20",
            "MidRoll M3 08:20:30-08:21:00 0-30",
            "Content Heat 08:21:00-08:51:00 1200-3000",
        ], _kit.Show(oneShot));

        var rest = _kit.Planner.Layout(Context([rule], kept: [.. oneShot.Take(2)]), movie);

        Assert.Equal(
        [
            "MidRoll M2 08:20:10-08:20:30 0-20",
            "MidRoll M3 08:20:30-08:21:00 0-30",
            "Content Heat 08:21:00-08:51:00 1200-3000",
        ], _kit.Show(rest.Programs));
        Assert.Equal(Min(51), rest.LengthMs);
    }

    [Fact]
    public void After_a_kept_ident_come_the_pre_roll_and_the_content_but_no_second_ident()
    {
        var ident = Rule(FillerRole.Ident, [_kit.Clip("Ident", Sec(5))]);
        var preRoll = Rule(FillerRole.PreRoll, [_kit.Clip("Bumper", Sec(20))]);
        var movie = _kit.Movie("Heat", Min(10));
        var kept = _kit.Planner.Layout(Context([ident, preRoll], atBlockStart: true), movie).Programs.Take(1).ToList();
        Assert.Equal(["Ident Ident 08:00:00-08:00:05 0-5"], _kit.Show(kept));

        var rest = _kit.Planner.Layout(Context([ident, preRoll], atBlockStart: true, kept: kept), movie);

        Assert.Equal(["PreRoll Bumper 08:00:05-08:00:25 0-20", "Content Heat 08:00:25-08:10:25 0-600"], _kit.Show(rest.Programs));
    }

    [Fact]
    public void After_post_roll_clip_one_of_two_only_clip_two_follows_even_when_the_condition_now_fails()
    {
        var postRoll = Rule(FillerRole.PostRoll, [_kit.Clip("O1", Sec(30)), _kit.Clip("O2", Sec(15))],
            FillerCondition.SeriesChange, clipCount: 2);
        var episode = _kit.Episode("Pilot", "Lost", 1, 1, Min(10));
        var sameShow = _kit.Episode("Tabula Rasa", "Lost", 1, 3, Min(10));
        var content = new EngineProgram(At(8, 0), At(8, 10), episode.ItemId, episode.VersionId, 0, Min(10), ProgramRole.Content,
            null, 0, "Lost - S01E01 - Pilot");
        var first = _kit.Planner.PostRoll(Context([postRoll], kept: [content]), episode, null, At(8, 10))[0];
        Assert.Equal("PostRoll O1 08:10:00-08:10:30 0-30", _kit.Show(first));
        Assert.Empty(_kit.Planner.PostRoll(Context([postRoll], kept: [content]), episode, sameShow, At(8, 10)));

        var rest = _kit.Planner.PostRoll(Context([postRoll], kept: [content, first]), episode, sameShow, At(8, 10, 30));

        Assert.Equal(["PostRoll O2 08:10:30-08:10:45 0-15"], _kit.Show(rest));
    }

    [Fact]
    public void Continued_group_with_one_kept_pre_roll_picks_the_same_next_clip_as_the_one_shot_layout()
    {
        var preRoll = Rule(FillerRole.PreRoll, [.. Enumerable.Range(1, 8).Select(i => _kit.Clip($"P{i}", Sec(10 + i)))],
            clipCount: 2, order: FillerOrder.Random);
        var movie = _kit.Movie("Heat", Min(10));
        var oneShot = _kit.Planner.Layout(Context([preRoll], groupId: 11), movie).Programs;

        var rest = _kit.Planner.Layout(Context([preRoll], groupId: 11, kept: [oneShot[0]]), movie).Programs;

        Assert.Equal(_kit.Show(oneShot.Skip(1)), _kit.Show(rest));
        Assert.Equal(ProgramRole.PreRoll, rest[0].Role);
    }

    [Fact]
    public void Every_prefix_of_a_full_group_continues_into_the_rest_of_its_one_shot_layout()
    {
        var rules = new[]
        {
            Rule(FillerRole.Ident, [_kit.Clip("I1", Sec(5)), _kit.Clip("I2", Sec(6))], clipCount: 2, order: FillerOrder.Shuffle),
            Rule(FillerRole.PreRoll, [.. Enumerable.Range(1, 5).Select(i => _kit.Clip($"P{i}", Sec(10 * i)))], clipCount: 2,
                order: FillerOrder.Random),
            Rule(FillerRole.MidRoll, [.. Enumerable.Range(1, 6).Select(i => _kit.Clip($"M{i}", Sec(15 * i)))], clipCount: 3,
                order: FillerOrder.Shuffle, mode: MidRollMode.Chapters, interval: 15),
            Rule(FillerRole.PostRoll, [.. Enumerable.Range(1, 4).Select(i => _kit.Clip($"O{i}", Sec(7 * i)))], clipCount: 2,
                order: FillerOrder.Random),
        };
        var movie = _kit.Movie("Heat", Min(50), Min(20), Min(40));
        var full = _kit.Planner.Layout(Context(rules, groupId: 9, atBlockStart: true), movie);
        Assert.Equal(13, full.Programs.Count);
        var postRoll = _kit.Planner.PostRoll(Context(rules, groupId: 9, atBlockStart: true, kept: full.Programs), movie, null,
            full.Programs[^1].EndsAt);
        Assert.Equal(2, postRoll.Count);
        Assert.Equal(postRoll.Sum(p => EngineTime.LengthMs(p.StartsAt, p.EndsAt)), full.PostRollLengthMs);

        for (var k = 1; k <= full.Programs.Count; k++)
        {
            var kept = full.Programs.Take(k).ToList();
            var rest = _kit.Planner.Layout(Context(rules, groupId: 9, atBlockStart: true, previous: movie, kept: kept), movie);

            Assert.Equal(_kit.Show(full.Programs.Skip(k)), _kit.Show(rest.Programs));
            Assert.Equal(full.LengthMs, rest.LengthMs);
            Assert.Equal(full.PostRollLengthMs, rest.PostRollLengthMs);
        }

        var afterPostRoll = full.Programs.Append(postRoll[0]).ToList();
        Assert.Equal(_kit.Show(postRoll.Skip(1)),
            _kit.Show(_kit.Planner.PostRoll(Context(rules, groupId: 9, kept: afterPostRoll), movie, null, postRoll[0].EndsAt)));
    }

    [Fact]
    public void Unfinished_content_continues_from_its_out_point()
    {
        var movie = _kit.Movie("Heat", Min(50));
        var kept = new EngineProgram(At(8, 0), At(8, 10), movie.ItemId, movie.VersionId, 0, Min(10), ProgramRole.Content, null, 0, "Heat");

        var rest = _kit.Planner.Layout(Context([], kept: [kept]), movie);

        Assert.Equal(["Content Heat 08:10:00-08:50:00 600-3000"], _kit.Show(rest.Programs));
        Assert.Equal(Min(50), rest.LengthMs);
    }

    [Fact]
    public void Group_past_its_content_lays_out_nothing_more()
    {
        var tail = Rule(FillerRole.Tail, [_kit.Clip("T1", Min(3))]);
        var postRoll = Rule(FillerRole.PostRoll, [_kit.Clip("O1", Sec(30))]);
        var movie = _kit.Movie("Heat", Min(10));
        var content = new EngineProgram(At(8, 0), At(8, 10), movie.ItemId, movie.VersionId, 0, Min(10), ProgramRole.Content, null, 0, "Heat");
        var padding = new EngineProgram(At(8, 10), At(8, 13), _kit.Clip("T1", Min(3)).ItemId, null, 0, Min(3), ProgramRole.Tail, null, 0, "T1");

        Assert.Empty(_kit.Planner.Layout(Context([tail, postRoll], kept: [content]), movie).Programs);
        Assert.Empty(_kit.Planner.Layout(Context([tail, postRoll], kept: [content, padding]), movie).Programs);
        Assert.Empty(_kit.Planner.PostRoll(Context([tail, postRoll], kept: [content, padding]), movie, null, At(8, 13)));
    }

    [Fact]
    public void Post_roll_length_is_zero_without_a_post_roll_rule()
    {
        var layout = _kit.Planner.Layout(Context([]), _kit.Movie("Heat", Min(10)));

        Assert.Equal(0, layout.PostRollLengthMs);
        Assert.Empty(_kit.Planner.PostRoll(Context([]), _kit.Movie("Heat", Min(10)), null, At(8, 10)));
    }
}
