using Snugshelf.Core.Metadata;

namespace Snugshelf.Core.Tests;

/// <summary>Sprache der Metadaten (D120): Bibliothek vor Server vor <c>en-US</c>, ungültige Werte zählen nicht.</summary>
public sealed class MetadataLanguagesTests
{
    [Theory]
    [InlineData("fr-FR", "de-DE", "fr-FR")]
    [InlineData(null, "de-DE", "de-DE")]
    [InlineData("", "de", "de")]
    [InlineData("deutsch", "de-DE", "de-DE")]
    [InlineData(null, null, "en-US")]
    [InlineData(null, "DE-de", "en-US")]
    public void Library_beats_server_beats_english(string? library, string? server, string expected) =>
        Assert.Equal(expected, MetadataLanguages.Resolve(library, server));

    [Theory]
    [InlineData("de", true)]
    [InlineData("de-DE", true)]
    [InlineData("de_DE", false)]
    [InlineData("deu", false)]
    [InlineData("de-de", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_tags_like_de_or_de_DE_are_valid(string? language, bool valid) =>
        Assert.Equal(valid, MetadataLanguages.IsValid(language));

    [Theory]
    [InlineData("en-US", true)]
    [InlineData("en", true)]
    [InlineData("en-GB", true)]
    [InlineData("de-DE", false)]
    public void English_is_any_region_of_en(string language, bool english) =>
        Assert.Equal(english, MetadataLanguages.IsEnglish(language));
}
