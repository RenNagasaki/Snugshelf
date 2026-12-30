namespace Snugshelf.Addons.Arr.Tests;

/// <summary>
/// The *arr mapping of the stored values: content kind and *arr kind, the kind strings, entry and quality keys as invariant decimal text, and the pending action kinds.
/// </summary>
public sealed class ArrKindsTests
{
    [Fact]
    public void Movie_is_radarr_and_series_is_sonarr_in_both_directions()
    {
        Assert.Equal((ArrKind.Radarr, ArrKind.Sonarr), (ArrKinds.ForContent("movie"), ArrKinds.ForContent("series")));
        Assert.Equal(("movie", "series"), (ArrKinds.ContentOf(ArrKind.Radarr), ArrKinds.ContentOf(ArrKind.Sonarr)));
        Assert.Equal((null, null), (ArrKinds.ForContent(null), ArrKinds.ForContent("show")));
    }

    [Fact]
    public void Service_kinds_are_stored_lowercase_and_only_sonarr_and_radarr_parse()
    {
        Assert.Equal(("sonarr", "radarr"), (ArrKinds.ToKey(ArrKind.Sonarr), ArrKinds.ToKey(ArrKind.Radarr)));
        Assert.True(ArrKinds.TryParse("radarr", out var radarr));
        Assert.Equal(ArrKind.Radarr, radarr);
        foreach (var other in new[] { "Radarr", "lidarr", "", null })
            Assert.False(ArrKinds.TryParse(other, out _));
        Assert.Throws<InvalidOperationException>(() => ArrKinds.Parse("Sonarr"));
    }

    [Theory]
    [InlineData("9", 9)]
    [InlineData("10", 10)]
    [InlineData("0042", 42)]
    public void Decimal_keys_parse_as_numbers(string key, int expected)
    {
        Assert.True(ArrKeys.TryParse(key, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 7")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData("tt0133093")]
    [InlineData("99999999999")]
    public void Keys_the_arr_code_did_not_write_do_not_parse(string? key) => Assert.False(ArrKeys.TryParse(key, out _));

    [Fact]
    public void Keys_are_written_without_culture_and_sort_as_numbers_after_parsing()
    {
        Assert.Equal("1234567", ArrKeys.Format(1234567));
        var keys = new[] { "10", "9", "x", "100" };

        var sorted = keys.Select(k => ArrKeys.TryParse(k, out var id) ? id : (int?)null).OfType<int>().Order();

        Assert.Equal([9, 10, 100], sorted);
    }

    [Fact]
    public void Pending_action_kinds_round_trip_and_keep_the_old_audit_names()
    {
        Assert.Equal(
            [
                ("unmonitor-movie", "Movie"), ("unmonitor-episode", "Episode"), ("unmonitor-season", "Season"), ("unmonitor-series", "Series"),
            ],
            Enum.GetValues<ArrUnmonitorKind>().Select(k => (ArrActionKinds.Of(k), ArrActionKinds.DetailName(ArrActionKinds.Of(k)))));
        Assert.Equal(ArrActionKinds.All, Enum.GetValues<ArrUnmonitorKind>().Select(ArrActionKinds.Of));
        Assert.All(ArrActionKinds.All, a => Assert.True(ArrActionKinds.TryParse(a, out _)));
        Assert.False(ArrActionKinds.TryParse("x.y-thing", out _));
        Assert.Equal("x.y-thing", ArrActionKinds.DetailName("x.y-thing"));
    }

    [Fact]
    public void A_title_gives_radarr_its_tmdb_key_and_sonarr_its_trimmed_tvdb_id()
    {
        Assert.Equal(("603", null), (ArrTitleIds.TmdbKey("tmdb", "603"), ArrTitleIds.TmdbKey("bookdb", "603")));
        Assert.Equal("121361", ArrTitleIds.TvdbOf(new Dictionary<string, string> { ["tvdb"] = " 121361 " }));
        Assert.Null(ArrTitleIds.TvdbOf(new Dictionary<string, string> { ["tvdb"] = " ", ["imdb"] = "tt1" }));
        Assert.Null(ArrTitleIds.TvdbOf(null));
    }
}
