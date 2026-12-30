using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Tests.Discover;

public sealed class CatalogueContentTests
{
    [Theory]
    [InlineData("de-DE", "DE")]
    [InlineData("pt-br", "BR")]
    [InlineData("de", "US")]
    [InlineData("en-US", "US")]
    public void Region_comes_from_the_language(string language, string region) =>
        Assert.Equal(region, CatalogueContent.RegionOf(language));
}
