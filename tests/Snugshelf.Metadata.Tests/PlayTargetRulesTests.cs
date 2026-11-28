using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Tests;

/// <summary><c>PlayTargetRules.Pick</c> (D122): erste ungesehene Folge, Specials nur ohne andere Folgen, fehlende Nummern zuletzt.</summary>
public sealed class PlayTargetRulesTests
{
    private static readonly Guid A = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = new("00000000-0000-0000-0000-00000000000c");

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
}
