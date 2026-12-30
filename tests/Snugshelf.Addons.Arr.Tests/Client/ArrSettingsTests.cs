using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>
/// The *arr settings records and their one serializer: camelCase keys and enum strings, nulls
/// omitted, round trips of non-ASCII and <c>&amp;</c> paths, parsed equality that ignores key order, whitespace and
/// unknown keys, and unreadable JSON as <c>null</c>.
/// </summary>
public sealed class ArrSettingsTests
{
    private static readonly PathMapping[] Mappings =
    [
        new("/media/Kinderfilme & Maerchen", "/srv/Kinderfilme & Maerchen"),
        new("/anime", "/srv/Anim\u00e9"),
    ];

    private static List<string> Keys(string json) => [.. JsonNode.Parse(json)!.AsObject().Select(p => p.Key)];

    [Fact]
    public void Service_settings_round_trip_an_ampersand_and_a_non_ascii_path()
    {
        var settings = new ArrServiceSettings { PathMappings = Mappings, RemoveEntryAfterDelete = true };

        var parsed = ArrServiceSettings.Parse(settings.Write())!;

        Assert.Equal(Mappings, parsed.PathMappings);
        Assert.True(parsed.RemoveEntryAfterDelete);
        Assert.Equal(["pathMappings", "removeEntryAfterDelete"], Keys(settings.Write()));
    }

    [Fact]
    public void The_stored_text_is_byte_for_byte_the_one_of_the_built_in_code()
    {
        Assert.Equal(
            """{"pathMappings":[{"from":"/media/Kinderfilme \u0026 Maerchen","to":"/srv/Kinderfilme \u0026 Maerchen"},{"from":"/anime","to":"/srv/Anim\u00E9"}],"removeEntryAfterDelete":true}""",
            new ArrServiceSettings { PathMappings = Mappings, RemoveEntryAfterDelete = true }.Write());
        Assert.Equal("""{"pathMappings":[],"removeEntryAfterDelete":false}""", new ArrServiceSettings().Write());
    }

    [Fact]
    public void Settings_written_by_the_database_with_literal_characters_parse_to_the_same_record()
    {
        const string fromSqlite = """{"pathMappings":[{"from":"/media/Kinderfilme & Maerchen","to":"/srv/Kinderfilme & Maerchen"},{"from":"/anime","to":"/srv/Anim""" + "\u00e9"
            + "\"}],\"removeEntryAfterDelete\":true}";
        const string fromPostgres = """{"pathMappings" : [{"from":"/media/Kinderfilme \u0026 Maerchen","to":"/srv/Kinderfilme \u0026 Maerchen"},{"from":"/anime","to":"/srv/Anim\u00E9"}], "removeEntryAfterDelete" : true}""";

        Assert.Equal(Mappings, ArrServiceSettings.Parse(fromSqlite)!.PathMappings);
        Assert.Equal(Mappings, ArrServiceSettings.Parse(fromPostgres)!.PathMappings);
        Assert.True(ArrSettingsJson.ValueEquals<ArrServiceSettings>(fromSqlite, fromPostgres));
    }

    [Fact]
    public void Parsed_equality_ignores_key_order_whitespace_and_unknown_keys_but_not_values()
    {
        const string a = """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":false}""";
        const string reordered = """
            {
              "removeEntryAfterDelete" : false,
              "pathMappings" : [ { "to" : "/media/tv", "from" : "/tv" } ],
              "extra" : 1
            }
            """;
        const string otherValue = """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":true}""";
        const string otherOrder = """{"pathMappings":[{"from":"/a","to":"/x"},{"from":"/tv","to":"/media/tv"}]}""";

        Assert.True(ArrSettingsJson.ValueEquals<ArrServiceSettings>(a, reordered));
        Assert.False(ArrSettingsJson.ValueEquals<ArrServiceSettings>(a, otherValue));
        Assert.False(ArrSettingsJson.ValueEquals<ArrServiceSettings>(a, otherOrder));
        Assert.False(ArrSettingsJson.ValueEquals<ArrServiceSettings>(a, null));
    }

    [Fact]
    public void Target_settings_omit_nulls_and_write_camel_case_enum_strings()
    {
        var radarr = new ArrTargetSettings { QualityProfileId = 6, RootFolderPath = "/movies", Tags = [3], MinimumAvailability = ArrMinimumAvailability.InCinemas };
        var sonarr = new ArrTargetSettings
        {
            QualityProfileId = 4, RootFolderPath = "/tv & mehr", SeriesType = ArrSeriesType.Anime, SeasonFolders = false, AnimeQualityProfileId = 9,
            AnimeRootFolderPath = "/Anim\u00e9", AnimeTags = [5, 6], TagRequestsWithUser = true,
        };

        var radarrJson = JsonNode.Parse(radarr.Write())!.AsObject();
        Assert.Equal(["qualityProfileId", "rootFolderPath", "tags", "minimumAvailability", "animeTags", "searchOnAdd", "tagRequestsWithUser"], Keys(radarr.Write()));
        Assert.Equal("inCinemas", radarrJson["minimumAvailability"]!.GetValue<string>());
        Assert.True(radarrJson["searchOnAdd"]!.GetValue<bool>());
        Assert.Equal("anime", JsonNode.Parse(sonarr.Write())!["seriesType"]!.GetValue<string>());

        var parsed = ArrTargetSettings.Parse(sonarr.Write())!;
        Assert.Equal((4, "/tv & mehr", ArrSeriesType.Anime, (bool?)false, (int?)9, "/Anim\u00e9", true, true),
            (parsed.QualityProfileId, parsed.RootFolderPath, parsed.SeriesType, parsed.SeasonFolders, parsed.AnimeQualityProfileId, parsed.AnimeRootFolderPath,
                parsed.SearchOnAdd, parsed.TagRequestsWithUser));
        Assert.Equal([5, 6], parsed.AnimeTags);
        Assert.Null(parsed.MinimumAvailability);
    }

    [Theory]
    [InlineData("""{"qualityProfileId":4,"rootFolderPath":"/tv","minimumAvailability":1}""")]
    [InlineData("""{"qualityProfileId":4,"rootFolderPath":"/tv","seriesType":"weekly"}""")]
    [InlineData("""{"qualityProfileId":"four"}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"qualityProfileId":4""")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Unreadable_target_settings_parse_to_null(string? json) => Assert.Null(ArrTargetSettings.Parse(json));

    [Fact]
    public void A_missing_key_takes_the_record_default()
    {
        var parsed = ArrTargetSettings.Parse("""{"qualityProfileId":4,"rootFolderPath":"/tv"}""")!;

        Assert.Equal((true, false, (bool?)null), (parsed.SearchOnAdd, parsed.TagRequestsWithUser, parsed.SeasonFolders));
        Assert.Empty(parsed.Tags);
        Assert.Empty(parsed.AnimeTags);
    }

    [Fact]
    public void Request_overrides_without_a_value_store_null_and_partial_ones_only_their_keys()
    {
        Assert.Null(ArrRequestOverrides.ToColumn(null));
        Assert.Null(ArrRequestOverrides.ToColumn(new ArrRequestOverrides()));

        var column = ArrRequestOverrides.ToColumn(new ArrRequestOverrides { RootFolderPath = "/movies4k & co", Tags = [] })!;

        Assert.Equal(["rootFolderPath", "tags"], Keys(column));
        var parsed = ArrRequestOverrides.Parse(column)!;
        Assert.Equal(((int?)null, "/movies4k & co"), (parsed.QualityProfileId, parsed.RootFolderPath));
        Assert.Equal([], parsed.Tags!);
        Assert.False(parsed.IsEmpty);
    }

    [Fact]
    public void Unmonitor_ids_round_trip_and_omit_the_ids_a_kind_does_not_use()
    {
        var season = new ArrUnmonitorIds(SeriesId: 7, SeasonNumber: 2, EpisodeIds: [72, 73]);

        Assert.Equal("""{"seriesId":7,"seasonNumber":2,"episodeIds":[72,73]}""", season.Write());
        var parsed = ArrUnmonitorIds.Parse(season.Write())!;
        Assert.Equal((null, 7, 2), (parsed.MovieId, parsed.SeriesId, parsed.SeasonNumber));
        Assert.Equal([72, 73], parsed.EpisodeIds!);
        Assert.Equal("""{"movieId":42}""", new ArrUnmonitorIds(MovieId: 42).Write());
        Assert.Null(ArrUnmonitorIds.Parse("{broken"));
    }

    [Fact]
    public void Duty_ids_round_trip_and_leave_out_what_the_kind_does_not_need()
    {
        var season = new ArrUnmonitorIds(SeriesId: 41, SeasonNumber: 1, EpisodeIds: [4101, 4102]);
        Assert.Equal("""{"seriesId":41,"seasonNumber":1,"episodeIds":[4101,4102]}""", season.Write());
        var read = ArrUnmonitorIds.Parse(season.Write())!;
        Assert.Equal((41, 1, (int?)null), (read.SeriesId!.Value, read.SeasonNumber!.Value, read.MovieId));
        Assert.Equal([4101, 4102], read.EpisodeIds!);
        Assert.Equal("""{"movieId":31}""", new ArrUnmonitorIds(MovieId: 31).Write());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Unreadable_duty_ids_are_null(string json) => Assert.Null(ArrUnmonitorIds.Parse(json));
}
