using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary><see cref="FontNames"/>: names libass looks fonts up by, from built sfnt files (D134).</summary>
public sealed class FontNamesTests
{
    [Fact]
    public void A_truetype_font_gives_family_full_and_postscript_name()
    {
        var font = TestFonts.Ttf("Comic Neue", "Comic Neue Bold", "ComicNeue-Bold");

        Assert.Equal(["Comic Neue", "Comic Neue Bold", "ComicNeue-Bold"], FontNames.Read(font));
        Assert.True(FontNames.HasFontSignature(font));
    }

    [Fact]
    public void Other_name_ids_are_ignored_and_mac_roman_records_are_decoded()
    {
        var font = TestFonts.Sfnt(
        [
            new(3, 0, "Copyright nobody"),
            new(3, 2, "Bold"),
            new(1, 1, "Café Sans"),
            new(3, 1, "Café Sans"),
            new(3, 6, "CafeSans-Bold"),
        ]);

        Assert.Equal(["Café Sans", "CafeSans-Bold"], FontNames.Read(font));
    }

    [Fact]
    public void A_collection_gives_the_names_of_every_face()
    {
        var font = TestFonts.Collection(
            [new(3, 1, "Noto Sans CJK JP"), new(3, 4, "Noto Sans CJK JP Regular")],
            [new(3, 1, "Noto Sans CJK KR"), new(3, 6, "NotoSansCJKkr-Regular")]);

        Assert.Equal(["Noto Sans CJK JP", "Noto Sans CJK KR", "Noto Sans CJK JP Regular", "NotoSansCJKkr-Regular"], FontNames.Read(font));
    }

    [Fact]
    public void A_truncated_name_table_gives_no_names_and_no_exception()
    {
        var font = TestFonts.Ttf("Comic Neue", "Comic Neue Bold", "ComicNeue-Bold");

        Assert.Empty(FontNames.Read(font.AsSpan(0, font.Length - 5)));
        Assert.Empty(FontNames.Read(font.AsSpan(0, 30)));
        Assert.Empty(FontNames.Read(font.AsSpan(0, 3)));
    }

    [Fact]
    public void Woff2_has_a_signature_but_no_names_and_garbage_has_neither()
    {
        Assert.True(FontNames.HasFontSignature(TestFonts.Woff2("x")));
        Assert.Empty(FontNames.Read(TestFonts.Woff2("x")));
        Assert.False(FontNames.HasFontSignature("junk"u8));
        Assert.Empty(FontNames.Read("junk"u8));
    }
}
