using Snugshelf.Metadata.AgeRatings;

namespace Snugshelf.Metadata.Tests;

/// <summary>Tabellen <c>ContentRating</c> → <c>AgeRating</c> gegen die Fixture <c>tests/fixtures/age-ratings/cases.tsv</c> (Plan m1-age).</summary>
public sealed class AgeRatingTablesTests
{
    private static readonly AgeRatingTables Tables = new();

    private static List<(string Country, string Raw, string Expected, string Source)> ReadCases() =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "fixtures", "age-ratings.tsv"))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split('\t'))
            .Select(c => (c[0], c[1], c[2], c[3]))];

    public static TheoryData<string, string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (country, raw, expected, source) in ReadCases())
            data.Add(country, raw, expected, source);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Raw_value_maps_to_the_stage_of_the_fixture(string libraryCountry, string raw, string expected, string source)
    {
        var result = Tables.Evaluate(raw, libraryCountry);

        switch (expected)
        {
            case "?":
                Assert.True(result.Unmapped, source);
                Assert.Null(result.Age);
                break;
            case "-":
                Assert.False(result.Unmapped, source);
                Assert.Null(result.Age);
                break;
            default:
                Assert.False(result.Unmapped, source);
                Assert.Equal(int.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.Age);
                break;
        }
    }

    [Fact]
    public void Fixture_covers_every_country_and_both_sources()
    {
        var cases = ReadCases();
        foreach (var country in Tables.Countries)
        {
            Assert.Contains(cases, c => c.Country == country && c.Source.StartsWith("tmdb", StringComparison.Ordinal));
            Assert.Contains(cases, c => c.Country == country && c.Source.StartsWith("nfo", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Countries_are_sorted_and_include_the_default()
    {
        Assert.Equal(["DE", "GB", "US"], Tables.Countries);
        Assert.True(Tables.HasTable("US"));
        Assert.False(Tables.HasTable("FR"));
    }

    [Fact]
    public void Empty_value_is_neither_a_stage_nor_unmapped()
    {
        Assert.Equal(new AgeRatingResult(null, false), Tables.Evaluate(null, "DE"));
        Assert.Equal(new AgeRatingResult(null, false), Tables.Evaluate("  ", "DE"));
    }

    [Theory]
    [InlineData("US:PG-13", "US", "PG-13")]
    [InlineData("uk:15", "GB", "15")]
    [InlineData("Germany:FSK 12", "DE", "FSK 12")]
    [InlineData("Rated PG", null, "Rated PG")]
    [InlineData("Rated: PG", null, "Rated: PG")]
    public void Prefix_is_split_off(string raw, string? country, string value)
    {
        Assert.Equal((country, value), AgeRatingTables.Split(raw));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(12, 16, 12)]
    [InlineData(null, 16, 16)]
    [InlineData(0, null, 0)]
    public void Own_stage_wins_over_the_inherited_one(int? own, int? parent, int? expected)
    {
        Assert.Equal(expected, AgeRatingInheritance.Effective(own, parent));
    }
}
