namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrTargetValidationTests
{
    private static readonly string TooLong = "/" + new string('a', 2048);

    public static TheoryData<string, string, string, string?, int?> InvalidTargets => new()
    {
        { "radarr", """{"qualityProfileId":6,"rootFolderPath":"/movies","seriesType":"daily"}""", "arr.target_field_invalid", "series_fields", null },
        { "radarr", """{"qualityProfileId":6,"rootFolderPath":"/movies","animeTags":[2]}""", "arr.target_field_invalid", "series_fields", null },
        { "sonarr", """{"qualityProfileId":4,"rootFolderPath":"/tv","minimumAvailability":"released"}""", "arr.target_field_invalid", "movie_fields", null },
        { "radarr", """{"qualityProfileId":6,"rootFolderPath":"/movies","minimumAvailability":"soon"}""", "arr.target_field_invalid", null, null },
        { "radarr", """{"qualityProfileId":6,"rootFolderPath":"/movies","minimumAvailability":1}""", "arr.target_field_invalid", null, null },
        { "sonarr", "[]", "arr.target_field_invalid", null, null },
        { "sonarr", "null", "arr.target_field_invalid", null, null },
        { "sonarr", "{", "arr.target_field_invalid", null, null },
        { "sonarr", """{"rootFolderPath":"/tv"}""", "arr.target_profile_invalid", "required", null },
        { "sonarr", """{"qualityProfileId":4}""", "arr.target_root_invalid", "required", 2048 },
        { "sonarr", """{"qualityProfileId":4,"rootFolderPath":"  "}""", "arr.target_root_invalid", "required", 2048 },
        { "sonarr", $$"""{"qualityProfileId":4,"rootFolderPath":"{{TooLong}}"}""", "arr.target_root_invalid", "required", 2048 },
        { "sonarr", $$"""{"qualityProfileId":4,"rootFolderPath":"/tv","animeRootFolderPath":"{{TooLong}}"}""", "arr.target_root_invalid", "required", 2048 },
    };

    [Theory]
    [MemberData(nameof(InvalidTargets))]
    public void Target_settings_breaking_a_static_rule_are_refused_with_code_text_and_limit(string kind, string json, string code, string? variant, int? max)
    {
        var validation = ArrTargetValidation.ValidateSettings(ArrKinds.Parse(kind), json);

        Assert.Null(validation.NormalizedJson);
        Assert.Equal((code, variant, max, null), (validation.Error!.Code, validation.Error.Variant, (int?)validation.Error.Arguments?["max"], validation.Error.Field));
    }

    [Fact]
    public void An_enum_value_outside_the_known_ones_is_refused()
    {
        var fields = new ArrTargetFields(QualityProfileId: 4, RootFolderPath: "/tv");

        Assert.Equal("unknown_value", ArrTargetValidation.CheckTarget(ArrKind.Sonarr, fields with { SeriesType = (ArrSeriesType)9 })!.Variant);
        Assert.Equal("unknown_value", ArrTargetValidation.CheckTarget(ArrKind.Radarr, fields with { MinimumAvailability = (ArrMinimumAvailability)9 })!.Variant);
        Assert.Null(ArrTargetValidation.CheckTarget(ArrKind.Sonarr, fields));
    }

    [Theory]
    [InlineData("radarr", """{ "tags": [5, 3, 5], "rootFolderPath": "/movies", "qualityProfileId": 6 }""",
        """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3,5],"minimumAvailability":"released","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""")]
    [InlineData("sonarr",
        """{"qualityProfileId":4,"rootFolderPath":"/tv/","animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[7,2],"searchOnAdd":false,"tagRequestsWithUser":true,"seriesType":"daily"}""",
        """{"qualityProfileId":4,"rootFolderPath":"/tv/","tags":[],"seriesType":"daily","seasonFolders":true,"animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2,7],"searchOnAdd":false,"tagRequestsWithUser":true}""")]
    public void Valid_target_settings_come_back_with_the_defaults_of_the_kind(string kind, string json, string stored) =>
        Assert.Equal(new ArrValidation(stored, null), ArrTargetValidation.ValidateSettings(ArrKinds.Parse(kind), json));

    public static TheoryData<string, string, string?, int?> InvalidOverrides => new()
    {
        { """{"qualityProfileId":0}""", "profile", "qualityProfileId", null },
        { """{"qualityProfileId":-3}""", "profile", "qualityProfileId", null },
        { """{"rootFolderPath":" "}""", "root_folder", "rootFolderPath", 2048 },
        { $$"""{"rootFolderPath":"{{TooLong}}"}""", "root_folder", "rootFolderPath", 2048 },
        { """{"tags":[3,0]}""", "tags", "tags", 100 },
        { $$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 101))}}]}""", "tags", "tags", 100 },
        { """{"qualityProfileId":"six"}""", "json", null, null },
        { "[]", "json", null, null },
        { "", "json", null, null },
    };

    [Theory]
    [MemberData(nameof(InvalidOverrides))]
    public void Refused_overrides_name_their_text_field_and_limit(string json, string variant, string? field, int? max)
    {
        var validation = ArrTargetValidation.ValidateOverrides(json);

        Assert.Null(validation.NormalizedJson);
        Assert.Equal(("overrides_invalid", variant, field, max),
            (validation.Error!.Code, validation.Error.Variant, validation.Error.Field, (int?)validation.Error.Arguments?["max"]));
    }

    [Fact]
    public void Valid_overrides_are_trimmed_and_sorted_and_none_gives_an_empty_object()
    {
        Assert.Equal("""{"qualityProfileId":9,"rootFolderPath":"/movies 4k","tags":[2,5]}""",
            ArrTargetValidation.ValidateOverrides("""{"tags":[5,2,5],"rootFolderPath":"  /movies 4k ","qualityProfileId":9}""").NormalizedJson);
        Assert.Equal(new ArrValidation("{}", null), ArrTargetValidation.ValidateOverrides("{}"));
        Assert.Equal($$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 100))}}]}""",
            ArrTargetValidation.ValidateOverrides($$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 100).Reverse())}}]}""").NormalizedJson);
    }
}
