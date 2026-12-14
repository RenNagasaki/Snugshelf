using Snugshelf.Addons.Abstractions;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonNamesTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("feeds")]
    [InlineData("anime-mapping")]
    [InlineData("a-")]
    [InlineData("9lives")]
    public void Accepts_names_of_the_pattern(string name) => Assert.True(AddonNames.IsValidLocalName(name));

    [Fact]
    public void Accepts_64_characters_and_refuses_65()
    {
        Assert.Equal(
            (true, false),
            (AddonNames.IsValidLocalName(new string('a', 64)), AddonNames.IsValidLocalName(new string('a', 65))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-feeds")]
    [InlineData("Feeds")]
    [InlineData("feeds_old")]
    [InlineData("org.example")]
    [InlineData("a:b")]
    [InlineData("feeds\n")]
    [InlineData("feeds ")]
    [InlineData("\u00E4")]
    public void Refuses_names_outside_the_pattern(string? name) => Assert.False(AddonNames.IsValidLocalName(name));
}
