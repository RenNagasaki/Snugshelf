using System.Text.Json;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexJsonTests
{
    private static JsonElement Object(string value) => JsonSerializer.Deserialize<JsonElement>("{\"v\":" + value + "}");

    [Theory]
    [InlineData("\"a\"", "a")]
    [InlineData("12", "12")]
    [InlineData("true", null)]
    [InlineData("[1]", null)]
    [InlineData("\"a\\ud83d\"", null)]
    public void A_text_is_a_string_or_a_number(string json, string? expected) => Assert.Equal(expected, PlexJson.Str(Object(json), "v"));

    [Theory]
    [InlineData("12", 12L)]
    [InlineData("\"12\"", 12L)]
    [InlineData("12.9", 12L)]
    [InlineData("-0.5", -1L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("9223372036854775808", null)]
    [InlineData("-1e300", null)]
    [InlineData("1e999", null)]
    [InlineData("\"9223372036854775808\"", null)]
    [InlineData("\"x\"", null)]
    [InlineData("null", null)]
    public void A_whole_number_that_does_not_fit_is_absent(string json, long? expected) => Assert.Equal(expected, PlexJson.Long(Object(json), "v"));

    [Theory]
    [InlineData("2147483647", int.MaxValue, int.MaxValue)]
    [InlineData("2147483648", null, int.MaxValue)]
    [InlineData("-3", -3, 0)]
    [InlineData("-2147483649", null, 0)]
    [InlineData("\"\"", null, 0)]
    public void An_int_outside_its_range_is_absent_and_a_count_is_clamped(string json, int? number, int count) =>
        Assert.Equal((number, count), (PlexJson.Int(Object(json), "v"), PlexJson.Count(Object(json), "v")));

    [Theory]
    [InlineData("6.5", 6.5)]
    [InlineData("\"6.5\"", 6.5)]
    [InlineData("1e999", null)]
    [InlineData("\"NaN\"", null)]
    [InlineData("\"Infinity\"", null)]
    public void A_decimal_number_is_finite_or_absent(string json, double? expected) => Assert.Equal(expected, PlexJson.Double(Object(json), "v"));

    [Fact]
    public void A_time_out_of_range_is_no_time()
    {
        Assert.Equal(new DateTimeOffset(2023, 11, 14, 22, 13, 20, TimeSpan.Zero), PlexJson.Time(Object("1700000000"), "v"));
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero), PlexJson.TimeOf(253_402_300_799));
        Assert.Null(PlexJson.TimeOf(253_402_300_800));
        Assert.Equal(DateTimeOffset.MinValue, PlexJson.TimeOf(-62_135_596_800));
        Assert.Null(PlexJson.TimeOf(-62_135_596_801));
        Assert.Null(PlexJson.Time(Object("1700000000000"), "v"));
    }

    [Fact]
    public void A_missing_or_wrong_container_reads_as_nothing()
    {
        Assert.Empty(PlexJson.Array(Object("{}"), "v"));
        Assert.Empty(PlexJson.Array(default, "v"));
        Assert.Null(PlexJson.Object(Object("[]"), "v"));
        Assert.Null(PlexJson.Str(default, "v"));
        Assert.Equal("a", PlexJson.Str(PlexJson.Object(Object("{\"w\":\"a\"}"), "v")!.Value, "w"));
    }

    [Fact]
    public void A_setting_falls_back_to_its_default_only_when_asked()
    {
        using var document = JsonDocument.Parse("""[{"id":"other","value":"1"},{"id":"showOrdering","value":"","default":"tmdbAiring"}]""");
        var settings = document.RootElement.EnumerateArray().ToList();

        Assert.Equal("tmdbAiring", PlexJson.Setting(settings, "showOrdering", fallbackToDefault: true));
        Assert.Equal("", PlexJson.Setting(settings, "showOrdering", fallbackToDefault: false));
        Assert.Null(PlexJson.Setting(settings, "missing", fallbackToDefault: true));
    }
}
