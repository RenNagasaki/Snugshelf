using Snugshelf.Core.Metadata;

namespace Snugshelf.Core.Tests;

/// <summary>User language (D162): stored value before the server's metadata language base before <c>en</c>; ISO 639-1 check.</summary>
public sealed class UiLanguagesTests
{
    [Theory]
    [InlineData("de", "en-US", "de")]
    [InlineData("en", "de-DE", "en")]
    [InlineData(null, "de-DE", "de")]
    [InlineData(null, "de", "de")]
    [InlineData(null, "fr-FR", "en")]
    [InlineData(null, "en-GB", "en")]
    [InlineData("fr", "de-DE", "de")]
    [InlineData("DE", "fr-FR", "en")]
    [InlineData("", "de-DE", "de")]
    public void Stored_language_beats_the_server_base_beats_english(string? stored, string server, string expected) =>
        Assert.Equal(expected, UiLanguages.Effective(stored, server));

    [Theory]
    [InlineData("de", "de")]
    [InlineData("JA", "ja")]
    [InlineData("zu", "zu")]
    [InlineData("aa", "aa")]
    [InlineData("xx", null)]
    [InlineData("cn", null)]
    [InlineData("sh", null)]
    [InlineData("deu", null)]
    [InlineData("d", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_iso_639_1_codes_pass_in_lower_case(string? code, string? expected) =>
        Assert.Equal(expected, UiLanguages.ToIso6391(code));

    [Fact]
    public void Every_supported_language_is_an_iso_639_1_code() =>
        Assert.All(UiLanguages.Supported, l => Assert.Equal(l, UiLanguages.ToIso6391(l)));
}
