using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Fillers.FillerKit;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>Pre-roll and ident against the previous content, post-roll against the next content, ident per decision Q1.</summary>
public class ConditionTests
{
    private readonly FillerKit _kit = new();

    private SourceItem? Previous(string kind) => kind switch
    {
        "none" => null,
        "movie" => _kit.Movie("Other movie", Min(90)),
        "same show" => _kit.Episode("Pilot", "Lost", 1, 1, Min(40)),
        "other show" => _kit.Episode("Day 1", "24", 1, 1, Min(40)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private SourceItem Current(string kind) => kind == "movie"
        ? _kit.Movie("Heat", Min(10))
        : _kit.Episode("Tabula Rasa", "Lost", 1, 3, Min(10));

    [Theory]
    [InlineData(FillerCondition.Always, "movie", "movie", true)]
    [InlineData(FillerCondition.KindChange, "movie", "movie", false)]
    [InlineData(FillerCondition.KindChange, "same show", "movie", true)]
    [InlineData(FillerCondition.KindChange, "same show", "episode", false)]
    [InlineData(FillerCondition.KindChange, "none", "movie", true)]
    [InlineData(FillerCondition.SeriesChange, "movie", "movie", true)]
    [InlineData(FillerCondition.SeriesChange, "same show", "episode", false)]
    [InlineData(FillerCondition.SeriesChange, "other show", "episode", true)]
    [InlineData(FillerCondition.SeriesChange, "none", "episode", true)]
    public void Pre_roll_plays_when_its_condition_holds_against_the_previous_content(
        FillerCondition condition, string previous, string current, bool plays)
    {
        var bumper = _kit.Clip("Bumper", Sec(20));
        var content = Current(current);
        var context = Context([Rule(FillerRole.PreRoll, [bumper], condition)], previous: Previous(previous));

        var layout = _kit.Planner.Layout(context, content);

        var name = content.Title;
        Assert.Equal(plays
            ? ["PreRoll Bumper 08:00:00-08:00:20 0-20", $"Content {name} 08:00:20-08:10:20 0-600"]
            : [$"Content {name} 08:00:00-08:10:00 0-600"], _kit.Show(layout.Programs));
        Assert.Equal(plays ? Min(10) + Sec(20) : Min(10), layout.LengthMs);
    }

    [Theory]
    [InlineData(FillerCondition.Always, "movie", "movie", true)]
    [InlineData(FillerCondition.KindChange, "movie", "movie", false)]
    [InlineData(FillerCondition.KindChange, "episode", "movie", true)]
    [InlineData(FillerCondition.SeriesChange, "movie", "movie", true)]
    [InlineData(FillerCondition.SeriesChange, "episode", "same show", false)]
    [InlineData(FillerCondition.SeriesChange, "episode", "other show", true)]
    [InlineData(FillerCondition.SeriesChange, "episode", "none", true)]
    public void Post_roll_plays_when_its_condition_holds_against_the_next_content(
        FillerCondition condition, string current, string next, bool plays)
    {
        var outro = _kit.Clip("Outro", Sec(30));
        var content = Current(current);
        var context = Context([Rule(FillerRole.PostRoll, [outro], condition)]);

        var postRoll = _kit.Planner.PostRoll(context, content, Previous(next), At(8, 10));

        Assert.Equal(plays ? ["PostRoll Outro 08:10:00-08:10:30 0-30"] : [], _kit.Show(postRoll));
        Assert.Equal(Sec(30), _kit.Planner.Layout(context, content).PostRollLengthMs);
    }

    [Theory]
    [InlineData(true, false, null, true)]
    [InlineData(false, true, 30, true)]
    [InlineData(false, true, null, false)]
    [InlineData(false, false, 30, false)]
    public void Ident_plays_at_a_block_start_or_a_round_start_before_the_pre_roll(
        bool atBlockStart, bool atRoundStart, int? roundStartMinutes, bool plays)
    {
        var ident = _kit.Clip("Ident", Sec(5));
        var bumper = _kit.Clip("Bumper", Sec(20));
        var movie = _kit.Movie("Heat", Min(10));
        var context = Context([Rule(FillerRole.Ident, [ident]), Rule(FillerRole.PreRoll, [bumper])],
            atBlockStart: atBlockStart, atRoundStart: atRoundStart, roundStartMinutes: roundStartMinutes);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(plays
            ? ["Ident Ident 08:00:00-08:00:05 0-5", "PreRoll Bumper 08:00:05-08:00:25 0-20", "Content Heat 08:00:25-08:10:25 0-600"]
            : ["PreRoll Bumper 08:00:00-08:00:20 0-20", "Content Heat 08:00:20-08:10:20 0-600"], _kit.Show(layout.Programs));
    }

    [Theory]
    [InlineData("movie", false)]
    [InlineData("same show", true)]
    [InlineData("none", true)]
    public void Ident_follows_its_condition_against_the_previous_content(string previous, bool plays)
    {
        var ident = _kit.Clip("Ident", Sec(5));
        var movie = _kit.Movie("Heat", Min(10));
        var context = Context([Rule(FillerRole.Ident, [ident], FillerCondition.KindChange)], atBlockStart: true,
            previous: Previous(previous));

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(plays
            ? ["Ident Ident 08:00:00-08:00:05 0-5", "Content Heat 08:00:05-08:10:05 0-600"]
            : ["Content Heat 08:00:00-08:10:00 0-600"], _kit.Show(layout.Programs));
    }

    [Fact]
    public void Block_rule_overrides_the_channel_wide_rule_of_the_same_role()
    {
        var channelWide = Rule(FillerRole.PreRoll, [_kit.Clip("Channel bumper", Sec(10))]);
        var block = Rule(FillerRole.PreRoll, [_kit.Clip("Block bumper", Sec(15))], presetId: Id("block preset"));
        var movie = _kit.Movie("Heat", Min(10));
        var context = Context([]) with { Fillers = new(channelWide: [channelWide], block: [block]) };

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(["PreRoll Block bumper 08:00:00-08:00:15 0-15", "Content Heat 08:00:15-08:10:15 0-600"],
            _kit.Show(layout.Programs));
    }

    [Fact]
    public void Episode_content_carries_the_default_episode_title()
    {
        var episode = _kit.Episode("Tabula Rasa", "Lost", 1, 3, Min(10));

        var layout = _kit.Planner.Layout(Context([]), episode);

        var program = Assert.Single(layout.Programs);
        Assert.Equal("Lost - S01E03 - Tabula Rasa", program.Title);
        Assert.Null(program.EntryId);
        Assert.Equal(episode.VersionId, program.VersionId);
    }
}
