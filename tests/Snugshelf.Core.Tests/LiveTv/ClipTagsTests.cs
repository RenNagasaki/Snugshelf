using Snugshelf.Core.LiveTv;

namespace Snugshelf.Core.Tests.LiveTv;

/// <summary>The normal form of clip tags (LIVE_TV "Wave 0b additions").</summary>
public sealed class ClipTagsTests
{
    [Fact]
    public void Trims_collapses_spaces_and_lowers()
    {
        Assert.Equal("night owl", ClipTags.Normalize("  Night   Owl "));
    }

    [Fact]
    public void A_decomposed_umlaut_gives_the_composed_tag()
    {
        var decomposed = ClipTags.Normalize("Mu\u0308ller");
        var composed = ClipTags.Normalize("M\u00FCller");

        Assert.Equal("m\u00FCller", composed);
        Assert.Equal(composed, decomposed);
    }

    [Fact]
    public void Tabs_and_newlines_collapse_to_one_space()
    {
        Assert.Equal("late night ident", ClipTags.Normalize("\tLate\t\r\nNight \n Ident\n"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void Empty_or_whitespace_is_no_tag(string raw)
    {
        Assert.Null(ClipTags.Normalize(raw));
    }

    [Fact]
    public void Null_is_no_tag()
    {
        Assert.Null(ClipTags.Normalize(null));
    }

    [Fact]
    public void Exactly_max_length_is_kept_one_more_is_refused()
    {
        Assert.Equal(100, ClipTags.MaxLength);
        Assert.Equal(new string('a', 100), ClipTags.Normalize(new string('A', 100)));
        Assert.Null(ClipTags.Normalize(new string('a', 101)));
    }

    [Fact]
    public void Length_is_measured_after_trimming_and_collapsing()
    {
        Assert.Equal(new string('a', 100), ClipTags.Normalize("  " + new string('a', 100) + "  "));
    }
}
