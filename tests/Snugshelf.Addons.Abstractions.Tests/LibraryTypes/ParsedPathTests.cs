using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Abstractions.Tests.LibraryTypes;

/// <summary>Parse results compare by value (the golden comparison of the built-in parsers relies on it) and refuse impossible values.</summary>
public sealed class ParsedPathTests
{
    private static ParsedPath Episode(int extra = 2, string imdb = "tt1") => new(
    [
        new ParsedLevel("show", "Show", 2010, externalIds: new Dictionary<string, string> { ["imdb"] = imdb }),
        new ParsedLevel("season", "Season 1", indexNumber: 1),
        new ParsedLevel("episode", "Pilot", indexNumber: 1, indexNumberEnd: 2, parentIndexNumber: 1, extra: new Dictionary<string, int> { ["IndexNumberEnd"] = extra }),
    ], "Show (2010)", "4K", 1, "stack");

    [Fact]
    public void Two_results_built_from_the_same_values_are_equal()
    {
        Assert.Equal(Episode(), Episode());
        Assert.Equal(Episode().GetHashCode(), Episode().GetHashCode());
    }

    [Fact]
    public void A_different_extra_value_or_external_id_makes_them_differ()
    {
        Assert.NotEqual(Episode(), Episode(extra: 3));
        Assert.NotEqual(Episode(), Episode(imdb: "tt2"));
    }

    [Fact]
    public void The_levels_are_a_copy_of_the_given_list()
    {
        var levels = new List<ParsedLevel> { new("booklet", "Primer") };
        var parsed = new ParsedPath(levels, "Primer.pdf");

        levels.Add(new ParsedLevel("booklet", "Other"));

        Assert.Equal(["Primer"], parsed.Levels.Select(l => l.Title));
    }

    [Fact]
    public void An_empty_chain_a_part_number_below_1_and_an_empty_anchor_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new ParsedPath([], "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParsedPath([new ParsedLevel("booklet", "a")], "a", partNumber: 0));
        Assert.Throws<ArgumentException>(() => new ParsedPath([new ParsedLevel("booklet", "a")], ""));
    }

    [Fact]
    public void A_level_with_an_invalid_kind_is_refused() =>
        Assert.Throws<ArgumentException>(() => new ParsedLevel("Booklet", "a"));
}
