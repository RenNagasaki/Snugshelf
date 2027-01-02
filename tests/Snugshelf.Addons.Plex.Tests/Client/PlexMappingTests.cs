using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexMappingTests
{
    [Theory]
    [InlineData("2", "plex://episode/5d9c", "7", "2:plex://episode/5d9c")]
    [InlineData("1", "com.plexapp.agents.imdb://tt0113277?lang=en", "7", "1:com.plexapp.agents.imdb://tt0113277?lang=en")]
    [InlineData("2", "local://1000093", "5108", "rk:5108")]
    [InlineData("2", null, "5108", "rk:5108")]
    [InlineData("2", null, null, null)]
    [InlineData("2", "plex://episode/\u0007", "5108", null)]
    public void Source_item_key_follows_d91(string section, string? guid, string? ratingKey, string? expected) =>
        Assert.Equal(expected, PlexMapping.SourceItemKey(section, guid, ratingKey));

    [Fact]
    public void An_overlong_guid_gives_no_key_and_never_the_rating_key()
    {
        var longest = new string('g', ImportRules.MaxItemKeyLength - 2);

        Assert.Equal("2:" + longest, PlexMapping.SourceItemKey("2", longest, "7"));
        Assert.Null(PlexMapping.SourceItemKey("2", longest + "g", "7"));
    }

    [Theory]
    [InlineData("/status/sessions/history/43", 1706882448L, "43:1706882448")]
    [InlineData("17", 5L, "17:5")]
    [InlineData("/status/sessions/history/x1", 5L, null)]
    [InlineData(null, 5L, null)]
    [InlineData("17", 253402300800L, null)]
    public void Source_key_follows_d90(string? historyKey, long viewedAt, string? expected) =>
        Assert.Equal(expected, PlexMapping.SourceKey(historyKey, viewedAt));

    [Fact]
    public void New_agent_guids_win_and_old_agent_guids_are_parsed()
    {
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt1", ["tmdb"] = "2" }, PlexMapping.ExternalIds("plex://movie/x", ["imdb://tt1", "tmdb://2", "anidb://3"]));
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt0113277" }, PlexMapping.ExternalIds("com.plexapp.agents.imdb://tt0113277?lang=en", []));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603" }, PlexMapping.ExternalIds("com.plexapp.agents.themoviedb://603?lang=de", []));
        Assert.Equal(new Dictionary<string, string> { ["tvdb"] = "78874" }, PlexMapping.ExternalIds("com.plexapp.agents.thetvdb://78874?lang=en", []));
        Assert.Empty(PlexMapping.ExternalIds("com.plexapp.agents.thetvdb://78874/1/2?lang=en", []));
        Assert.Empty(PlexMapping.ExternalIds("com.plexapp.agents.none://abc", []));
    }

    [Fact]
    public void An_external_id_outside_the_rules_is_left_out_and_the_next_one_counts()
    {
        var overlong = new string('1', ImportRules.MaxExternalIdValueLength + 1);

        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "2", ["imdb"] = "tt1" },
            PlexMapping.ExternalIds(null, ["tmdb://" + overlong, "tmdb://2", "tvdb://3\u0000", "imdb://tt1", "imdb://"]));
        Assert.Empty(PlexMapping.ExternalIds("com.plexapp.agents.imdb://" + overlong, []));
    }

    [Theory]
    [InlineData("tmdbAiring", "tmdb.aired")]
    [InlineData("aired", "tvdb.aired")]
    [InlineData("tvdbAiring", "tvdb.aired")]
    [InlineData("tvdbDvd", "tvdb.dvd")]
    [InlineData("tvdbAbsolute", "tvdb.absolute")]
    [InlineData("tmdbGroup-5f1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Season_types_map_to_orderings(string? seasonType, string? expected) => Assert.Equal(expected, PlexMapping.Ordering(seasonType));

    [Fact]
    public void The_literals_shared_with_the_host_are_the_same()
    {
        Assert.Equal(EpisodeOrderingRules.File, PlexMapping.FileNumbering);
        Assert.Equal(ReservedProviders.TmdbAiredOrdering, PlexMapping.TmdbAiredOrdering);
    }

    [Theory]
    [InlineData("Windows", "windows")]
    [InlineData("MacOSX", "macos")]
    [InlineData("Linux", "posix")]
    [InlineData(null, "posix")]
    public void Platforms_map_to_the_contract(string? platform, string expected) => Assert.Equal(expected, PlexMapping.Platform(platform));

    [Theory]
    [InlineData(6.5, 65)]
    [InlineData(6.55, 66)]
    [InlineData(10d, 100)]
    [InlineData(1e300, 100)]
    [InlineData(-4d, 0)]
    [InlineData(double.NaN, null)]
    [InlineData(null, null)]
    public void Ratings_go_from_0_to_100(double? rating, int? expected) => Assert.Equal(expected, PlexMapping.Rating(rating));

    [Theory]
    [InlineData(70_000L, 700_000_000L)]
    [InlineData(null, 0L)]
    [InlineData(-1L, 0L)]
    [InlineData(922_337_203_685_477L, 9_223_372_036_854_770_000L)]
    [InlineData(922_337_203_685_478L, long.MaxValue)]
    public void Positions_become_ticks_and_never_overflow(long? milliseconds, long expected) => Assert.Equal(expected, PlexMapping.Ticks(milliseconds));

    [Fact]
    public void An_added_date_is_reliable_from_the_creation_of_the_library_on()
    {
        var created = DateTimeOffset.FromUnixTimeSeconds(1_000);

        Assert.True(PlexMapping.AddedAtReliable(created, created));
        Assert.False(PlexMapping.AddedAtReliable(created.AddSeconds(-1), created));
        Assert.False(PlexMapping.AddedAtReliable(created, null));
        Assert.False(PlexMapping.AddedAtReliable(null, created));
    }
}
