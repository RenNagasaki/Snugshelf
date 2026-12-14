using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonLockKeyTests
{
    [Fact]
    public void Builds_the_key_with_rank_addon_id_and_name()
    {
        var key = new AddonLockKey("org.example.feeds", "fetch", 150);

        Assert.Equal(
            ("addon:150:org.example.feeds:fetch", "addon:150:org.example.feeds:fetch:3f2a"),
            (key.Key(), key.Key("3f2a")));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(199)]
    public void Accepts_the_band_limits(int rank) => Assert.Equal(rank, new AddonLockKey("org.example.feeds", "fetch", rank).Rank);

    [Theory]
    [InlineData(99)]
    [InlineData(200)]
    [InlineData(0)]
    public void Refuses_a_rank_outside_the_addon_band(int rank) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AddonLockKey("org.example.feeds", "fetch", rank));

    [Theory]
    [InlineData("Fetch")]
    [InlineData("fetch:all")]
    [InlineData("")]
    public void Refuses_an_invalid_local_name(string name) =>
        Assert.Throws<ArgumentException>(() => new AddonLockKey("org.example.feeds", name, 150));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Refuses_an_empty_suffix(string suffix) =>
        Assert.Throws<ArgumentException>(() => new AddonLockKey("org.example.feeds", "fetch", 150).Key(suffix));
}
