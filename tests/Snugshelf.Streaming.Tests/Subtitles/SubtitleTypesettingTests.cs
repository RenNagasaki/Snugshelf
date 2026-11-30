using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary>Typesetting flag and coverage rule (D134) over the source codec and the converted ASS.</summary>
public sealed class SubtitleTypesettingTests
{
    /// <summary>An ASS script like ffmpeg writes it for an SRT, with one dialogue per text and an optional <c>[Fonts]</c> section.</summary>
    private static string Ass(bool fontsSection, params string[] texts)
    {
        var lines = new List<string>
        {
            "[Script Info]", "ScriptType: v4.00+", "PlayResX: 384", "PlayResY: 288", string.Empty,
            "[V4+ Styles]",
            "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding",
            "Style: Default,Arial,16,&Hffffff,&Hffffff,&H0,&H0,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1", string.Empty,
            "[Events]", "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text",
        };
        lines.AddRange(texts.Select((t, i) => $"Dialogue: 0,0:00:0{i}.00,0:00:0{i}.50,Default,,0,0,0,,{t}"));
        if (fontsSection)
            lines.AddRange([string.Empty, "[Fonts]", "fontname: a.ttf", "!!!!"]);
        return string.Join('\n', lines) + "\n";
    }

    private static bool Typeset(string codec, string ass, bool fonts = false) => SubtitleTypesetting.IsTypeset(codec, ass, fonts);

    [Theory]
    [InlineData("ass")]
    [InlineData("ssa")]
    public void An_ass_source_is_typeset_even_without_tags(string codec) => Assert.True(Typeset(codec, Ass(false, "Plain line")));

    [Theory]
    [InlineData(@"{\an8}Top")]
    [InlineData(@"{\c&HFF&}Red{\c}")]
    [InlineData(@"{\fs20}Big")]
    [InlineData(@"{\i1\pos(10,10)}Placed")]
    [InlineData(@"{\b700}Weight")]
    [InlineData(@"{\bord0}No border")]
    public void A_converted_srt_with_a_styling_tag_is_typeset(string text) => Assert.True(Typeset("subrip", Ass(false, text)));

    [Theory]
    [InlineData(@"{\i1}It{\i0} and {\b1}bold{\b0}")]
    [InlineData(@"Line one\NLine two")]
    [InlineData(@"{\i1}a\Nb{\i0}")]
    [InlineData(@"{\u1}under{\u0} {\s1}strike{\s0} {\b}{\i}")]
    [InlineData(@"{a comment without tags}text\hwith\nbreaks")]
    public void A_converted_srt_with_only_basic_tags_or_breaks_is_plain(string text) => Assert.False(Typeset("subrip", Ass(false, text)));

    [Fact]
    public void A_track_without_dialogue_is_plain()
    {
        Assert.False(Typeset("subrip", Ass(false)));
        Assert.False(Typeset("ass", Ass(false)));
        Assert.Equal(TypesettingKind.Plain, SubtitleTypesetting.Classify("ass", string.Empty));
    }

    [Fact]
    public void Japanese_dialogue_needs_fonts_from_the_version_or_the_script()
    {
        var japanese = Ass(false, @"{\pos(100,100)}こんにちは");

        Assert.Equal(TypesettingKind.TypesetWithFonts, SubtitleTypesetting.Classify("ass", japanese));
        Assert.False(Typeset("ass", japanese));
        Assert.True(Typeset("ass", japanese, fonts: true));
        Assert.True(Typeset("ass", Ass(true, @"{\pos(100,100)}こんにちは")));
        Assert.False(Typeset("subrip", Ass(false, "{\\an8}你好")));
    }

    [Fact]
    public void Cyrillic_greek_and_latin_extended_letters_need_no_fonts_when_tagged()
    {
        Assert.True(Typeset("subrip", Ass(false, @"{\an8}Привет, Γειά σου, Tiếng Việt")));
        Assert.False(Typeset("subrip", Ass(false, "Привет, Γειά σου")));
    }

    [Fact]
    public void Tags_inside_override_blocks_do_not_count_as_letters()
    {
        // Override blocks are not visible text, so their content never triggers the coverage rule.
        Assert.True(Typeset("ass", Ass(false, @"{\fnMS ゴシック}Latin only")));
    }
}
