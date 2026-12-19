using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Tests;

/// <summary>
/// <c>PlayTargetRules.Pick</c> (D122): erste ungesehene Folge, Specials nur ohne andere Folgen, fehlende Nummern zuletzt.
/// Resume state, progress and the season a show opens.
/// </summary>
public sealed class PlayTargetRulesTests
{
    private static readonly Guid A = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = new("00000000-0000-0000-0000-00000000000c");

    private static PlayTargetView Target(bool resume, long positionTicks, long? runtimeSeconds) =>
        new(A, null, null, null, resume, positionTicks, runtimeSeconds, null);

    [Fact]
    public void Nothing_to_pick_from_gives_null() => Assert.Null(PlayTargetRules.Pick([]));

    [Fact]
    public void The_first_unwatched_episode_in_season_and_episode_order_wins()
    {
        var picked = PlayTargetRules.Pick([new(C, 2, 1, false), new(A, 1, 2, false), new(B, 1, 1, true)]);

        Assert.Equal(A, picked);
    }

    [Fact]
    public void All_watched_starts_again_at_the_first()
    {
        var picked = PlayTargetRules.Pick([new(B, 1, 2, true), new(A, 1, 1, true)]);

        Assert.Equal(A, picked);
    }

    [Fact]
    public void Specials_are_skipped_while_other_episodes_exist()
    {
        var picked = PlayTargetRules.Pick([new(A, 0, 1, false), new(B, 1, 1, true), new(C, 1, 2, true)]);

        Assert.Equal(B, picked);
    }

    [Fact]
    public void Only_specials_pick_the_first_unwatched_special()
    {
        var picked = PlayTargetRules.Pick([new(A, 0, 1, true), new(B, 0, 2, false)]);

        Assert.Equal(B, picked);
    }

    [Fact]
    public void Missing_numbers_come_last_and_ties_go_by_id()
    {
        Assert.Equal(B, PlayTargetRules.Pick([new(A, 1, null, false), new(B, 1, 5, false)]));
        Assert.Equal(B, PlayTargetRules.Pick([new(A, null, 1, false), new(B, 3, 1, false)]));
        Assert.Equal(A, PlayTargetRules.Pick([new(B, 1, 1, false), new(A, 1, 1, false)]));
    }

    [Theory]
    [InlineData(1L, false, true)]
    [InlineData(0L, false, false)]
    [InlineData(6_000_000_000L, true, false)]
    public void Resume_needs_a_position_and_not_watched(long positionTicks, bool watched, bool expected) =>
        Assert.Equal(expected, PlayTargetRules.Resumable(positionTicks, watched));

    [Theory]
    [InlineData(6_000_000_000L, 1200L, 0.5)]
    [InlineData(18_000_000_000L, 1200L, 1.0)]
    [InlineData(1L, 1200L, 1.0 / 12_000_000_000)]
    public void Progress_is_position_over_runtime_clamped_to_one(long positionTicks, long runtimeSeconds, double expected) =>
        Assert.Equal(expected, PlayTargetRules.Progress(Target(true, positionTicks, runtimeSeconds)));

    [Fact]
    public void There_is_no_progress_without_resume_or_runtime()
    {
        Assert.Null(PlayTargetRules.Progress(Target(false, 6_000_000_000, 1200)));
        Assert.Null(PlayTargetRules.Progress(Target(true, 6_000_000_000, null)));
        Assert.Null(PlayTargetRules.Progress(Target(true, 6_000_000_000, 0)));
    }

    [Fact]
    public void The_last_played_season_opens_before_the_target_season()
    {
        var seasons = new SeasonCandidate[] { new(A, 1), new(B, 2), new(C, 3) };

        Assert.Equal(B, PlayTargetRules.OpenSeason(seasons, lastPlayedSeasonId: B, targetSeasonId: C));
        Assert.Equal(C, PlayTargetRules.OpenSeason(seasons, lastPlayedSeasonId: null, targetSeasonId: C));
    }

    [Fact]
    public void A_season_outside_the_list_does_not_count()
    {
        var seasons = new SeasonCandidate[] { new(A, 1), new(B, 2) };

        Assert.Equal(B, PlayTargetRules.OpenSeason(seasons, lastPlayedSeasonId: C, targetSeasonId: B));
        Assert.Equal(A, PlayTargetRules.OpenSeason(seasons, lastPlayedSeasonId: C, targetSeasonId: C));
    }

    [Fact]
    public void Without_history_and_target_the_first_regular_season_opens_and_specials_only_alone()
    {
        Assert.Equal(B, PlayTargetRules.OpenSeason([new(A, 0), new(B, 1), new(C, 2)], null, null));
        Assert.Equal(A, PlayTargetRules.OpenSeason([new(A, 0)], null, null));
        Assert.Equal(B, PlayTargetRules.OpenSeason([new(B, null), new(A, 0)], null, null));
        Assert.Null(PlayTargetRules.OpenSeason([], A, B));
    }
}
