using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests;

public sealed class DisplayTextTests
{
    [Theory]
    [InlineData("TV\u0000")]
    [InlineData("TV\u0007")]
    [InlineData("Line\nbreak")]
    [InlineData("TV\u007F")]
    [InlineData("TV\u0085")]
    [InlineData("evil\u202Etxt.exe")]
    [InlineData("\u202Aleft")]
    [InlineData("a\u2066b\u2069")]
    [InlineData("a\u2068b")]
    [InlineData("rtl\u200Fmark")]
    [InlineData("ltr\u200Emark")]
    [InlineData("arabic\u061Cmark")]
    [InlineData("zero\u200Bwidth")]
    [InlineData("bom\uFEFF")]
    [InlineData("tag\U000E0041")]
    public void Control_and_format_characters_are_hidden(string value) =>
        Assert.True(DisplayText.HasHiddenCharacters(value));

    [Theory]
    [InlineData("")]
    [InlineData("Living room TV")]
    [InlineData("Wohnzimmer-Fernseher \u00C4\u00D6\u00DC \u00DF")]
    [InlineData("\u05D8\u05DC\u05D5\u05D5\u05D9\u05D6\u05D9\u05D4")]
    [InlineData("TV \U0001F4FA")]
    [InlineData("Cafe\u0301")]
    [InlineData("TV \U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645")]
    public void Ordinary_text_in_any_script_is_not_hidden(string value) =>
        Assert.False(DisplayText.HasHiddenCharacters(value));
}
