using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Tests;

public sealed class ArrLibraryRulesTests
{
    private static readonly ArrTargetProfile Standard = new(false, 1, null);
    private static readonly ArrTargetProfile Uhd = new(true, 5, 6);

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void Movie_is_held_when_monitored_or_with_a_file(bool monitored, bool hasFile, bool held) =>
        Assert.Equal(held, ArrHeldRules.MovieHeld(monitored, hasFile));

    [Fact]
    public void Seasons_are_held_when_monitored_in_a_monitored_series_or_complete()
    {
        ArrSeasonState[] seasons =
        [
            new(1, Monitored: false, EpisodeFileCount: 8, TotalEpisodeCount: 8),
            new(2, Monitored: true, EpisodeFileCount: 0, TotalEpisodeCount: 10),
            new(3, Monitored: false, EpisodeFileCount: 0, TotalEpisodeCount: 10),
            new(4, Monitored: false, EpisodeFileCount: 1, TotalEpisodeCount: 10),
            new(5, Monitored: false, EpisodeFileCount: 0, TotalEpisodeCount: 0),
        ];

        Assert.Equal([1, 2], ArrHeldRules.HeldSeasons(seriesMonitored: true, seasons));
    }

    [Fact]
    public void An_unmonitored_series_holds_only_complete_seasons()
    {
        ArrSeasonState[] seasons = [new(1, true, 8, 8), new(2, true, 0, 10)];

        Assert.Equal([1], ArrHeldRules.HeldSeasons(seriesMonitored: false, seasons));
        Assert.Empty(ArrHeldRules.HeldSeasons(seriesMonitored: false, [new ArrSeasonState(2, true, 0, 10)]));
    }

    [Fact]
    public void Quality_follows_the_targets_of_the_instance()
    {
        Assert.Null(ArrLibraryQuality.Of([], [], 1));
        Assert.False(ArrLibraryQuality.Of([Standard], [], 5));
        Assert.True(ArrLibraryQuality.Of([Uhd], [], 1));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(1, false)]
    [InlineData(9, false)]
    public void Shared_instance_is_4K_for_the_profiles_of_its_4K_target(int profile, bool is4K) =>
        Assert.Equal(is4K, ArrLibraryQuality.Of([Standard, Uhd], [], profile));

    [Fact]
    public void Shared_instance_is_4K_for_the_profile_of_a_sent_4K_request()
    {
        Assert.True(ArrLibraryQuality.Of([Standard, Uhd], [9], 9));
        Assert.False(ArrLibraryQuality.Of([Standard, Uhd], [9], 1));
    }

    [Fact]
    public void A_profile_of_both_qualities_counts_as_4K() =>
        Assert.True(ArrLibraryQuality.Of([new ArrTargetProfile(false, 3, null), new ArrTargetProfile(true, 3, null)], [], 3));
}
