using Snugshelf.Core.Items;

namespace Snugshelf.Core.Tests;

public sealed class TextKeysTests
{
    [Theory]
    [InlineData("Amélie", "amelie")]
    [InlineData("Die fabelhafte Welt der AMÉLIE", "die fabelhafte welt der amelie")]
    [InlineData("Straße", "strasse")]
    [InlineData("Ærø  Øst", "aero ost")]
    [InlineData("  Ünïcödé\tTitel ", "unicode titel")]
    [InlineData("ﬁnal", "final")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Fold_removes_case_diacritics_and_extra_space(string? input, string expected) =>
        Assert.Equal(expected, TextKeys.Fold(input));

    [Theory]
    [InlineData("Jean-Luc Picard", " jean luc picard")]
    [InlineData("  Zoë  Saldaña ", " zoe saldana")]
    [InlineData("O'Brien (II)", " o brien ii")]
    [InlineData("---", "")]
    [InlineData(null, "")]
    public void Word_key_puts_a_space_before_every_folded_word(string? input, string expected) =>
        Assert.Equal(expected, TextKeys.WordKey(input));

    [Theory]
    [InlineData("Der Ölprinz", "DER OLPRINZ")]
    [InlineData("The Matrix", "THE MATRIX")]
    [InlineData("Ärger im Paradies", "ARGER IM PARADIES")]
    public void Sort_key_folds_umlauts_to_the_base_letter(string sortTitle, string expected) =>
        Assert.Equal(expected, TextKeys.SortKey(sortTitle));

    [Theory]
    [InlineData("Ärger", 'A')]
    [InlineData("zorro", 'Z')]
    [InlineData("2001", '#')]
    [InlineData("", '#')]
    [InlineData("¡Que viva!", '#')]
    public void Letter_maps_to_a_to_z_or_hash(string title, char expected) =>
        Assert.Equal(expected, TextKeys.Letter(TextKeys.SortKey(title)));

    [Fact]
    public void Search_text_joins_distinct_folded_titles() =>
        Assert.Equal("amelie le fabuleux destin d'amelie poulain", TextKeys.SearchText("Amélie", "Le fabuleux destin d'Amélie Poulain", "amelie"));

    [Fact]
    public void Sort_keys_order_ordinally_like_both_databases()
    {
        string[] titles = ["Zorro", "Ärger", "Alien", "2001", "Bambi"];

        var ordered = titles.OrderBy(TextKeys.SortKey, StringComparer.Ordinal).ToArray();

        Assert.Equal(["2001", "Alien", "Ärger", "Bambi", "Zorro"], ordered);
    }
}
