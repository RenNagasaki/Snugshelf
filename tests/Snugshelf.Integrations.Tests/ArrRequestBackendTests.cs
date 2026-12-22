using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Tests;

/// <summary>
/// The pure members of the built-in *arr request backend (decisions 5, 7, 15): the holding quality of D148 (4), the active
/// rule, the catalogue support and the static target and override rules with today's codes.
/// </summary>
public sealed class ArrRequestBackendTests
{
    private static readonly Guid Service = Guid.Parse("0193a000-0000-7000-8000-0000000000aa");

    // The pure members never reach the database, the instance or the sender.
    private static ArrRequestBackend Backend(ArrKind kind) =>
        new(kind, null!, null!, null!, null!, null!, Options.Create(new RequestSyncOptions()));

    private static ServiceTargetRecord Target(string quality, string settings) =>
        new(Guid.NewGuid(), Service, ServiceRules.Movie, quality + " target", quality, false, settings, 1);

    private static ServiceTargetRecord Target(string quality, int profile, int? animeProfile = null) =>
        Target(quality, new ArrTargetSettings { QualityProfileId = profile, RootFolderPath = "/media", AnimeQualityProfileId = animeProfile }.Write());

    private static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);

    private static ServiceRecord Record(string kind) =>
        new(Service, kind, "Main", "http://arr.test", "{}", [ServiceRules.RequestBackend, ServiceRules.MediaManager], true, true, 1);

    public static TheoryData<string, string, string, string?> QualityTable => new()
    {
        // Name, quality key, targets as "<quality>:<profile>[:<anime profile>]" joined by "|", UHD request override profiles.
        { "no target", "6", "", null },
        { "standard targets only", "9", "standard:6|standard:7", null },
        { "UHD targets only", "6", "uhd:9", null },
        { "shared, the UHD target's profile", "9", "standard:6|uhd:9", null },
        { "shared, the UHD target's anime profile", "12", "standard:4:8|uhd:9:12", null },
        { "shared, the profile of a sent UHD request", "11", "standard:6|uhd:9", "11" },
        { "shared, a profile of both qualities", "6", "standard:6|uhd:6", null },
        { "shared, the standard target's profile", "6", "standard:6|uhd:9", "11" },
        { "shared, a 4K profile no target or request names", "13", "standard:6|uhd:9", null },
        { "shared, the standard target's anime profile", "8", "standard:4:8|uhd:9:12", null },
    };

    [Theory]
    [MemberData(nameof(QualityTable))]
    public void Holding_quality_equals_the_library_quality_rule_on_the_D148_table(string name, string qualityKey, string targets, string? requested)
    {
        var parsed = targets.Length == 0 ? [] : targets.Split('|').Select(t => t.Split(':')).ToList();
        var records = parsed.Select(p => Target(p[0], Int(p[1]),
            p.Length > 2 ? Int(p[2]) : null)).ToList();
        var overrides = requested is null ? [] : new[] { new ArrRequestOverrides { QualityProfileId = Int(requested) }.Write() };

        var quality = Backend(ArrKind.Radarr).HoldingQuality(new HoldingQualityInput(qualityKey, records, overrides));

        var expected = ArrLibraryQuality.Of(
            [.. parsed.Select(p => new ArrTargetProfile(p[0] == "uhd", Int(p[1]),
                p.Length > 2 ? Int(p[2]) : null))],
            requested is null ? [] : [Int(requested)],
            Int(qualityKey));
        Assert.Equal(expected switch { true => ServiceRules.Uhd, false => ServiceRules.Standard, null => null }, quality);
        Assert.Equal(name switch
        {
            "no target" => null,
            "UHD targets only" or "shared, the UHD target's profile" or "shared, the UHD target's anime profile"
                or "shared, the profile of a sent UHD request" or "shared, a profile of both qualities" => ServiceRules.Uhd,
            _ => ServiceRules.Standard,
        }, quality);
    }

    [Fact]
    public void Holding_quality_skips_unwritten_keys_and_keeps_unreadable_targets_for_the_service_qualities()
    {
        var backend = Backend(ArrKind.Sonarr);
        var shared = new[] { Target(ServiceRules.Standard, 4), Target(ServiceRules.Uhd, "not json") };

        Assert.Null(backend.HoldingQuality(new HoldingQualityInput("hd-1080", [Target(ServiceRules.Standard, 4)], [])));
        // The unreadable UHD target still makes the service shared, so profile 4 is standard and profile 0 matches it.
        Assert.Equal(ServiceRules.Standard, backend.HoldingQuality(new HoldingQualityInput("4", shared, ["{\"qualityProfileId\":"])));
        Assert.Equal(ServiceRules.Uhd, backend.HoldingQuality(new HoldingQualityInput("0", shared, [])));
    }

    [Fact]
    public void A_backend_is_active_only_with_a_target_of_its_content_kind()
    {
        var radarr = Backend(ArrKind.Radarr);
        var sonarr = Backend(ArrKind.Sonarr);
        var none = new RequestServiceState(Record("radarr"), new Dictionary<string, int>());
        var empty = new RequestServiceState(Record("radarr"), new Dictionary<string, int> { [ServiceRules.Movie] = 0 });
        var series = new RequestServiceState(Record("sonarr"), new Dictionary<string, int> { [ServiceRules.Series] = 2 });
        var movie = new RequestServiceState(Record("radarr"), new Dictionary<string, int> { [ServiceRules.Movie] = 1 });

        Assert.Equal(
            (false, false, false, false, true, true),
            (radarr.IsActive([]), radarr.IsActive([none, empty]), radarr.IsActive([series]), sonarr.IsActive([movie]),
                radarr.IsActive([empty, movie]), sonarr.IsActive([series])));
    }

    [Fact]
    public void Radarr_takes_tmdb_movies_and_Sonarr_tmdb_series_with_a_required_tvdb_id()
    {
        var radarr = Backend(ArrKind.Radarr);
        var sonarr = Backend(ArrKind.Sonarr);

        Assert.Equal(("snugshelf.arr", "radarr", "movie", true), (radarr.AddonId, radarr.Kind, Assert.Single(radarr.ContentKinds), radarr.SupportsAdvancedOptions));
        Assert.Equal(("snugshelf.arr", "sonarr", "series"), (sonarr.AddonId, sonarr.Kind, Assert.Single(sonarr.ContentKinds)));
        Assert.Equal("movie:tmdb::", Support(Assert.Single(radarr.CatalogueSupport)));
        Assert.Equal("series:tmdb:tvdb:tvdb", Support(Assert.Single(sonarr.CatalogueSupport)));

        static string Support(RequestCatalogueSupport s) =>
            $"{s.ContentKind}:{string.Join(',', s.ProviderIds)}:{string.Join(',', s.AlternateProviderIds)}:{string.Join(',', s.RequiredAlternateProviderIds)}";
    }

    public static TheoryData<ArrKind, string, string> InvalidTargets => new()
    {
        { ArrKind.Radarr, """{"qualityProfileId":6,"rootFolderPath":"/movies","seriesType":"daily"}""", "arr.target_field_invalid" },
        { ArrKind.Radarr, """{"qualityProfileId":6,"rootFolderPath":"/movies","animeTags":[2]}""", "arr.target_field_invalid" },
        { ArrKind.Sonarr, """{"qualityProfileId":4,"rootFolderPath":"/tv","minimumAvailability":"released"}""", "arr.target_field_invalid" },
        { ArrKind.Radarr, """{"qualityProfileId":6,"rootFolderPath":"/movies","minimumAvailability":"soon"}""", "arr.target_field_invalid" },
        { ArrKind.Radarr, """{"qualityProfileId":6,"rootFolderPath":"/movies","minimumAvailability":1}""", "arr.target_field_invalid" },
        { ArrKind.Sonarr, "[]", "arr.target_field_invalid" },
        { ArrKind.Sonarr, "null", "arr.target_field_invalid" },
        { ArrKind.Sonarr, "{", "arr.target_field_invalid" },
        { ArrKind.Sonarr, """{"rootFolderPath":"/tv"}""", "arr.target_profile_invalid" },
        { ArrKind.Sonarr, """{"qualityProfileId":4}""", "arr.target_root_invalid" },
        { ArrKind.Sonarr, """{"qualityProfileId":4,"rootFolderPath":"  "}""", "arr.target_root_invalid" },
        { ArrKind.Sonarr, $$"""{"qualityProfileId":4,"rootFolderPath":"/{{new string('a', 2048)}}"}""", "arr.target_root_invalid" },
        { ArrKind.Sonarr, $$"""{"qualityProfileId":4,"rootFolderPath":"/tv","animeRootFolderPath":"/{{new string('a', 2048)}}"}""", "arr.target_root_invalid" },
    };

    [Theory]
    [MemberData(nameof(InvalidTargets))]
    public void Target_settings_breaking_a_static_rule_are_refused_with_todays_code(ArrKind kind, string json, string code)
    {
        var validation = Backend(kind).ValidateTargetSettings(json);

        Assert.Equal((false, code, (string?)null), (validation.IsValid, validation.Code, validation.NormalizedJson));
    }

    [Fact]
    public void Valid_target_settings_come_back_with_the_defaults_of_the_kind()
    {
        var radarr = Backend(ArrKind.Radarr).ValidateTargetSettings("""{ "tags": [5, 3, 5], "rootFolderPath": "/movies", "qualityProfileId": 6 }""");
        var sonarr = Backend(ArrKind.Sonarr).ValidateTargetSettings(
            """{"qualityProfileId":4,"rootFolderPath":"/tv/","animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[7,2],"searchOnAdd":false,"tagRequestsWithUser":true,"seriesType":"daily"}""");

        Assert.Equal(
            """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3,5],"minimumAvailability":"released","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""",
            radarr.NormalizedJson);
        Assert.Equal(
            """{"qualityProfileId":4,"rootFolderPath":"/tv/","tags":[],"seriesType":"daily","seasonFolders":true,"animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2,7],"searchOnAdd":false,"tagRequestsWithUser":true}""",
            sonarr.NormalizedJson);
        Assert.Equal(6, ArrTargetSettings.Parse(radarr.NormalizedJson)!.QualityProfileId);
    }

    public static TheoryData<string> InvalidOverrides => new()
    {
        """{"qualityProfileId":0}""",
        """{"qualityProfileId":-3}""",
        """{"rootFolderPath":" "}""",
        $$"""{"rootFolderPath":"/{{new string('a', 2048)}}"}""",
        """{"tags":[3,0]}""",
        $$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 101))}}]}""",
        """{"qualityProfileId":"six"}""",
        "[]",
        "",
    };

    [Theory]
    [MemberData(nameof(InvalidOverrides))]
    public void Overrides_breaking_todays_rules_are_refused_as_an_invalid_request(string json)
    {
        var validation = Backend(ArrKind.Sonarr).ValidateOverrides(json);

        Assert.Equal((false, "request.invalid"), (validation.IsValid, validation.Code));
    }

    [Fact]
    public void Valid_overrides_are_trimmed_and_sorted_and_none_gives_an_empty_object()
    {
        var backend = Backend(ArrKind.Radarr);
        var tags = $$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 100).Reverse())}}]}""";

        Assert.Equal("""{"qualityProfileId":9,"rootFolderPath":"/movies 4k","tags":[2,5]}""",
            backend.ValidateOverrides("""{"tags":[5,2,5],"rootFolderPath":"  /movies 4k ","qualityProfileId":9}""").NormalizedJson);
        Assert.Equal("{}", backend.ValidateOverrides("{}").NormalizedJson);
        Assert.Equal(Enumerable.Range(1, 100), JsonSerializer.Deserialize<ArrRequestOverrides>(backend.ValidateOverrides(tags).NormalizedJson!, ArrSettingsJson.Options)!.Tags!);
    }

    [Fact]
    public void Holdings_carry_the_held_rule_with_catalogue_ids_and_the_profile_as_quality_key()
    {
        var series = new List<ArrSeries>
        {
            new(10, "Ten", "/tv/ten", null)
            {
                TmdbId = 1399, TvdbId = 121361, Monitored = true, QualityProfileId = 4,
                Seasons = [new ArrSeason(2, true), new ArrSeason(1, false) { Statistics = new ArrSeasonStatistics(3, 3) { TotalEpisodeCount = 3 } }, new ArrSeason(3, false)],
            },
            new(9, "Nine", "/tv/nine", null) { TvdbId = 999, Monitored = false, QualityProfileId = 5, Seasons = [new ArrSeason(1, true)] },
            new(8, "Eight", "/tv/eight", null) { Monitored = true, Seasons = [new ArrSeason(1, true)] },
        };
        var movies = new List<ArrMovie>
        {
            new(100, "Hundred", "/movies/h", true, null) { TmdbId = 603, QualityProfileId = 6 },
            new(20, "Twenty", "/movies/t", false, null) { TmdbId = 550, Monitored = true, QualityProfileId = 7 },
            new(30, "Thirty", "/movies/u", false, null) { TmdbId = 551, Monitored = false, QualityProfileId = 7 },
        };

        var holdings = ArrHoldings.From(new ArrBulkEntries(movies, series));

        Assert.Equal(
            ["20|movie|tmdb:550|7|", "100|movie|tmdb:603|6|", "10|series|tmdb:1399,tvdb:121361|4|1,2"],
            holdings.Select(h => $"{h.EntryKey}|{h.ContentKind}|{string.Join(',', h.CatalogueIds.Select(c => c.Key + ":" + c.Value))}|{h.QualityKey}|"
                + (h.HeldSeasons is null ? "" : string.Join(',', h.HeldSeasons))));
    }
}
