namespace Snugshelf.Addons.Video.Tests;

public sealed class VideoTranslationTests
{
    [Theory]
    [InlineData("en", "Movies", "Shows", "Filler")]
    [InlineData("de", "Filme", "Serien", "F\u00fcllmaterial")]
    public void The_library_types_keep_their_labels(string language, string movies, string shows, string clips)
    {
        var texts = ShippedTexts.Read(language);

        Assert.Equal((movies, shows, clips), (texts["libraryTypes.movies"], texts["libraryTypes.shows"], texts["libraryTypes.clips"]));
    }

    [Fact]
    public void German_and_English_are_shipped_with_the_same_keys()
    {
        Assert.Equal(["de", "en"], new ShippedTexts().Languages);
        Assert.Equal(ShippedTexts.Read("en").Keys.Order(StringComparer.Ordinal), ShippedTexts.Read("de").Keys.Order(StringComparer.Ordinal));
    }
}
