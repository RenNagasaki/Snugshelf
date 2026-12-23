using Snugshelf.Metadata.Surprise;

namespace Snugshelf.Metadata.Tests.Surprise;

/// <summary>Filter checks and the runtime rule of "Ueberrasch mich" (D155).</summary>
public sealed class SurpriseRulesTests
{
    private static TimeSpan Min(int minutes) => TimeSpan.FromMinutes(minutes);

    private static (string Message, string Key, string Arguments) Refusal(SurpriseFilter filter)
    {
        var error = filter.Validate();
        Assert.NotNull(error);
        return (error.Message, error.Text.Key, string.Join(";", (error.Text.Arguments ?? new Dictionary<string, object?>()).Select(a => $"{a.Key}={a.Value}")));
    }

    [Fact]
    public void Lower_median_of_episode_runtimes()
    {
        Assert.Null(SurpriseRuntimes.EpisodeRuntime([]));
        Assert.Equal(Min(42), SurpriseRuntimes.EpisodeRuntime([Min(42)]));
        Assert.Equal(Min(22), SurpriseRuntimes.EpisodeRuntime([Min(90), Min(22), Min(23), Min(21)]));
        Assert.Equal(Min(45), SurpriseRuntimes.EpisodeRuntime([Min(45), Min(120), Min(44), Min(46), Min(45)]));
    }

    [Fact]
    public void Own_runtime_wins_over_versions_and_otherwise_the_longest_version()
    {
        Assert.Equal(Min(100), SurpriseRuntimes.Effective(Min(100), [Min(130)]));
        Assert.Equal(Min(130), SurpriseRuntimes.Effective(null, [Min(95), Min(130), Min(120)]));
        Assert.Null(SurpriseRuntimes.Effective(null, []));
    }

    [Fact]
    public void Fits_includes_the_limit_and_never_an_unknown_runtime()
    {
        Assert.True(SurpriseRuntimes.Fits(Min(90), Min(90)));
        Assert.False(SurpriseRuntimes.Fits(Min(90) + TimeSpan.FromSeconds(1), Min(90)));
        Assert.False(SurpriseRuntimes.Fits(null, Min(1440)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(7, 70)]
    [InlineData(7.5, 75)]
    [InlineData(7.25, 73)]
    [InlineData(10, 100)]
    public void Min_rating_maps_onto_the_item_rating(double rating, int expected) =>
        Assert.Equal(expected, new SurpriseFilter(MinRating: rating).MinItemRating);

    [Fact]
    public void Floating_point_noise_does_not_raise_the_threshold() =>
        Assert.Equal(7, new SurpriseFilter(MinRating: 0.7).MinItemRating);

    [Fact]
    public void Valid_filters_pass()
    {
        Assert.Null(new SurpriseFilter().Validate());
        Assert.Null(new SurpriseFilter(Guid.NewGuid(), "Drama", 1, 0, true, 0).Validate());
        Assert.Null(new SurpriseFilter(MaxRuntimeMinutes: 1440, MaxAgeRating: 18, MinRating: 10).Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1441)]
    public void Runtime_out_of_range_is_invalid(int minutes) =>
        Assert.Equal(("maxRuntime must be 1 to 1440 minutes.", "problems.item.field_invalid.surprise_max_runtime", "max=1440"),
            Refusal(new SurpriseFilter(MaxRuntimeMinutes: minutes)));

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(21)]
    public void Age_rating_must_be_a_stage(int age) =>
        Assert.Equal(("maxAgeRating must be one of 0, 6, 12, 16, 18.", "problems.item.field_invalid.surprise_max_age_rating", "allowed=0, 6, 12, 16, 18"),
            Refusal(new SurpriseFilter(MaxAgeRating: age)));

    [Theory]
    [InlineData(-0.1)]
    [InlineData(10.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rating_out_of_range_is_invalid(double rating) =>
        Assert.Equal(("minRating must be 0 to 10.", "problems.item.field_invalid.surprise_min_rating", "max=10"),
            Refusal(new SurpriseFilter(MinRating: rating)));
}
