using Snugshelf.Import.Plex;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>Reine Abbildungen der Plex-Werte (D90, D91, D92, IMPORT „Plex-Quelle“).</summary>
public class PlexMappingTests
{
    [Theory]
    [InlineData("2", "plex://episode/5d9c", "7", "2:plex://episode/5d9c")]
    [InlineData("1", "com.plexapp.agents.imdb://tt0113277?lang=en", "7", "1:com.plexapp.agents.imdb://tt0113277?lang=en")]
    [InlineData("2", "local://1000093", "5108", "rk:5108")]
    [InlineData("2", null, "5108", "rk:5108")]
    [InlineData("2", null, null, null)]
    public void Source_item_key_follows_d91(string section, string? guid, string? ratingKey, string? expected) =>
        Assert.Equal(expected, PlexMapping.SourceItemKey(section, guid, ratingKey));

    [Theory]
    [InlineData("/status/sessions/history/43", 1706882448L, "43:1706882448")]
    [InlineData("17", 5L, "17:5")]
    [InlineData("/status/sessions/history/x1", 5L, null)]
    [InlineData(null, 5L, null)]
    public void Source_key_follows_d90(string? historyKey, long viewedAt, string? expected) =>
        Assert.Equal(expected, PlexMapping.SourceKey(historyKey, viewedAt));

    [Fact]
    public void New_agent_guids_win_and_old_agent_guids_are_parsed()
    {
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt1", ["tmdb"] = "2" }, PlexMapping.ExternalIds("plex://movie/x", ["imdb://tt1", "tmdb://2", "anidb://3"]));
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt0113277" }, PlexMapping.ExternalIds("com.plexapp.agents.imdb://tt0113277?lang=en", []));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603" }, PlexMapping.ExternalIds("com.plexapp.agents.themoviedb://603?lang=de", []));
        Assert.Equal(new Dictionary<string, string> { ["tvdb"] = "78874" }, PlexMapping.ExternalIds("com.plexapp.agents.thetvdb://78874?lang=en", []));
        // Alte Episoden-GUID (Serie/Staffel/Episode) trägt keine eigene Episoden-ID, dann greift der Pfad.
        Assert.Empty(PlexMapping.ExternalIds("com.plexapp.agents.thetvdb://78874/1/2?lang=en", []));
        Assert.Empty(PlexMapping.ExternalIds("com.plexapp.agents.none://abc", []));
    }

    [Fact]
    public void Rating_ticks_and_added_at_rule()
    {
        Assert.Equal(65, PlexMapping.Rating(6.5));
        Assert.Equal(100, PlexMapping.Rating(10));
        Assert.Null(PlexMapping.Rating(null));
        Assert.Equal(70_000 * TimeSpan.TicksPerMillisecond, PlexMapping.Ticks(70_000));
        Assert.Equal(0, PlexMapping.Ticks(null));
        var created = DateTimeOffset.FromUnixTimeSeconds(1_000);
        Assert.True(PlexMapping.AddedAtReliable(created, created));
        Assert.False(PlexMapping.AddedAtReliable(created.AddSeconds(-1), created));
        Assert.False(PlexMapping.AddedAtReliable(created, null));
    }
}
