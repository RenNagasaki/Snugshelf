using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;
using static Snugshelf.Streaming.Tests.LiveTv.Fillers.FillerKit;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>
/// Picks as a pure function of seed, preset, role, group id and pick number: chronological clip
/// <c>(GroupId * ClipCount + pick) mod n</c>, shuffle and random by walk index <c>GroupId * 1024 + pick</c>.
/// </summary>
public class PickTests
{
    private readonly FillerKit _kit = new();

    private string[] PreRollNames(FillerRule rule, long groupId, long seed = 42) =>
        [.. _kit.Planner.Layout(Context([rule], groupId: groupId, seed: seed), _kit.Movie("Heat", Min(10))).Programs
            .Where(p => p.Role == ProgramRole.PreRoll)
            .Select(p => p.Title)];

    private string[] PreRollWalk(int clipCount, int groups, params string[] names)
    {
        var rule = Rule(FillerRole.PreRoll, [.. names.Select(n => _kit.Clip(n, Sec(10)))], clipCount: clipCount);
        return [.. Enumerable.Range(0, groups).Select(g => string.Concat(PreRollNames(rule, g)))];
    }

    [Fact]
    public void Chronological_preset_walks_the_clip_list_across_groups()
    {
        Assert.Equal(["AB", "CA", "BC"], PreRollWalk(2, 3, "A", "B", "C"));
    }

    [Theory]
    [InlineData(new[] { "A", "B" }, new[] { "A", "B", "A", "B", "A", "B" })]
    [InlineData(new[] { "A", "B", "C", "D" }, new[] { "A", "B", "C", "D", "A", "B" })]
    [InlineData(new[] { "A", "B", "C" }, new[] { "A", "B", "C", "A", "B", "C" })]
    [InlineData(new[] { "A" }, new[] { "A", "A", "A", "A", "A", "A" })]
    public void Chronological_preset_with_one_clip_per_group_advances_one_clip_per_group(string[] clips, string[] expected)
    {
        Assert.Equal(expected, PreRollWalk(1, 6, clips));
    }

    [Fact]
    public void Chronological_preset_with_several_clips_per_group_continues_where_the_previous_group_stopped()
    {
        Assert.Equal(["AB", "CD", "AB", "CD", "AB", "CD"], PreRollWalk(2, 6, "A", "B", "C", "D"));
        Assert.Equal(["AB", "CD", "EA", "BC"], PreRollWalk(2, 4, "A", "B", "C", "D", "E"));
    }

    [Fact]
    public void Chronological_extra_pick_numbers_keep_walking_the_list_and_large_group_ids_do_not_overflow()
    {
        var rule = ActiveRule.Of(Rule(FillerRole.Tail, [.. new[] { "A", "B", "C", "D" }.Select(n => _kit.Clip(n, Sec(10)))]))!;

        Assert.Equal("BCDABC", string.Concat(Enumerable.Range(0, 6).Select(i => new ClipPicker(42, 1).Pick(rule, i).Title)));
        // 2^62 mod 4 = 0 and (2^62 + 1) mod 4 = 1.
        Assert.Equal("AB", string.Concat(new ClipPicker(42, 1L << 62).Pick(rule, 0).Title, new ClipPicker(42, (1L << 62) + 1).Pick(rule, 0).Title));
    }

    [Fact]
    public void Shuffle_preset_plays_every_clip_once_per_round_of_the_walk()
    {
        var clips = new[] { _kit.Clip("A", Sec(10)), _kit.Clip("B", Sec(10)), _kit.Clip("C", Sec(10)) };
        var rule = Rule(FillerRole.MidRoll, clips, clipCount: 3, order: FillerOrder.Shuffle, mode: MidRollMode.Interval, interval: 10,
            spacing: 5);
        var layout = _kit.Planner.Layout(Context([rule], groupId: 0), _kit.Movie("Heat", Min(30)));

        var breaks = layout.Programs.Where(p => p.Role == ProgramRole.MidRoll).Select(p => p.Title).Chunk(3).ToList();

        Assert.Equal(2, breaks.Count);
        Assert.All(breaks, round => Assert.Equal(["A", "B", "C"], round.Order()));
    }

    [Fact]
    public void Shuffle_keeps_the_relative_order_of_existing_clips_when_one_is_added()
    {
        var a = _kit.Clip("A", Sec(10));
        var b = _kit.Clip("B", Sec(10));
        var c = _kit.Clip("C", Sec(10));
        var rule = Rule(FillerRole.PreRoll, [a, b, c], order: FillerOrder.Shuffle);
        var grown = rule with { Clips = [a, b, c, _kit.Clip("D", Sec(10))] };

        var before = Enumerable.Range(0, 3).Select(i => new ClipPicker(42, 0).Pick(ActiveRule.Of(rule)!, i).Title).ToList();
        var after = Enumerable.Range(0, 4).Select(i => new ClipPicker(42, 0).Pick(ActiveRule.Of(grown)!, i).Title)
            .Where(t => t != "D").ToList();

        Assert.Equal(before, after);
    }

    [Fact]
    public void Same_inputs_give_the_same_random_picks_and_another_group_or_seed_others()
    {
        var rule = Rule(FillerRole.PreRoll, [.. Enumerable.Range(1, 10).Select(i => _kit.Clip($"R{i}", Sec(10)))], clipCount: 3,
            order: FillerOrder.Random);

        var first = PreRollNames(rule, 4);

        Assert.Equal(first, new PickTests().PreRollNames(rule, 4));
        Assert.NotEqual(first, PreRollNames(rule, 5));
        Assert.NotEqual(first, PreRollNames(rule, 4, seed: 43));
        Assert.All(first, name => Assert.StartsWith("R", name, StringComparison.Ordinal));
    }

    [Fact]
    public void Another_preset_or_role_walks_its_own_random_sequence()
    {
        var clips = Enumerable.Range(1, 10).Select(i => _kit.Clip($"R{i}", Sec(10))).ToList();
        var rule = ActiveRule.Of(Rule(FillerRole.PreRoll, clips, order: FillerOrder.Random))!;
        var otherPreset = ActiveRule.Of(Rule(FillerRole.PreRoll, clips, order: FillerOrder.Random, presetId: Id("other")))!;
        var otherRole = ActiveRule.Of(Rule(FillerRole.PostRoll, clips, order: FillerOrder.Random, presetId: rule.Rule.PresetId))!;
        var picker = new ClipPicker(42, 3);

        string[] Walk(ActiveRule r) => [.. Enumerable.Range(0, 5).Select(i => picker.Pick(r, i).Title)];

        Assert.NotEqual(Walk(rule), Walk(otherPreset));
        Assert.NotEqual(Walk(rule), Walk(otherRole));
    }
}
