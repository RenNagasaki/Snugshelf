using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>Request language (VIEWS.md 9.1): user locale, then <c>Accept-Language</c> by quality, then the server default.</summary>
public sealed class RequestLanguageTests
{
    [Theory]
    [InlineData("de", "en-US,en;q=0.9", "en-US", "de")]
    [InlineData("en", "de-DE", "de-DE", "en")]
    public void The_user_locale_beats_the_header_and_the_server(string locale, string header, string server, string expected) =>
        Assert.Equal(expected, RequestLanguages.Resolve(locale, header, server));

    [Theory]
    [InlineData("fr-FR,de;q=0.8,en;q=0.9", "en")]
    [InlineData("fr-FR,de;q=0.9,en;q=0.8", "de")]
    [InlineData("en;q=0,de;q=0.1", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("EN-gb", "en")]
    public void The_header_picks_the_supported_language_of_highest_quality(string header, string expected) =>
        Assert.Equal(expected, RequestLanguages.Resolve(null, header, "de-DE"));

    [Theory]
    [InlineData("fr-FR,it;q=0.5", "de-DE", "de")]
    [InlineData("fr-FR", "en-US", "en")]
    [InlineData("", "de-DE", "de")]
    [InlineData(null, "de-DE", "de")]
    [InlineData("en;q=0", "de-DE", "de")]
    [InlineData("fr-FR", "fr-FR", "en")]
    public void Without_a_supported_header_language_the_server_default_applies(string? header, string server, string expected) =>
        Assert.Equal(expected, RequestLanguages.Resolve(null, header, server));

    [Fact]
    public void An_unsupported_stored_locale_falls_through_to_the_header() =>
        Assert.Equal("de", RequestLanguages.Resolve("fr", "de", "en-US"));

    [Fact]
    public void English_in_the_header_wins_over_a_german_server() =>
        Assert.Equal("en", RequestLanguages.Resolve(null, "en-US", "de-DE"));
}
