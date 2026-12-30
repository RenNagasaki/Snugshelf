using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrRequestBackendTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceTargetRecord Target(string quality, string settings) =>
        new(Guid.NewGuid(), ArrFixture.Service("radarr").Id, ServiceRules.Movie, quality + " target", quality, false, settings, 1);

    private static ServiceTargetRecord Target(string quality, int profile, int? animeProfile = null) =>
        Target(quality, new ArrTargetSettings { QualityProfileId = profile, RootFolderPath = "/media", AnimeQualityProfileId = animeProfile }.Write());

    private static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("no target", "6", "", null, null)]
    [InlineData("standard targets only", "9", "standard:6|standard:7", null, "standard")]
    [InlineData("UHD targets only", "6", "uhd:9", null, "uhd")]
    [InlineData("shared, the UHD target's profile", "9", "standard:6|uhd:9", null, "uhd")]
    [InlineData("shared, the UHD target's anime profile", "12", "standard:4:8|uhd:9:12", null, "uhd")]
    [InlineData("shared, the profile of a sent UHD request", "11", "standard:6|uhd:9", "11", "uhd")]
    [InlineData("shared, a profile of both qualities", "6", "standard:6|uhd:6", null, "uhd")]
    [InlineData("shared, the standard target's profile", "6", "standard:6|uhd:9", "11", "standard")]
    [InlineData("shared, a 4K profile no target or request names", "13", "standard:6|uhd:9", null, "standard")]
    [InlineData("shared, the standard target's anime profile", "8", "standard:4:8|uhd:9:12", null, "standard")]
    public void Holding_quality_follows_the_D148_table(string name, string qualityKey, string targets, string? requested, string? expected)
    {
        var records = targets.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Split(':'))
            .Select(p => Target(p[0], Int(p[1]), p.Length > 2 ? Int(p[2]) : null)).ToList();
        var overrides = requested is null ? [] : new[] { new ArrRequestOverrides { QualityProfileId = Int(requested) }.Write() };

        var quality = new RequestRig().Radarr.HoldingQuality(new HoldingQualityInput(qualityKey, records, overrides));

        Assert.True(expected == quality, $"{name}: {quality}");
    }

    [Fact]
    public void Holding_quality_skips_unwritten_keys_and_keeps_unreadable_targets_for_the_service_qualities()
    {
        var backend = new RequestRig().Sonarr;
        var shared = new[] { Target(ServiceRules.Standard, 4), Target(ServiceRules.Uhd, "not json") };

        Assert.Null(backend.HoldingQuality(new HoldingQualityInput("hd-1080", [Target(ServiceRules.Standard, 4)], [])));
        // The unreadable UHD target still makes the service shared, so profile 4 is standard and profile 0 matches it.
        Assert.Equal(ServiceRules.Standard, backend.HoldingQuality(new HoldingQualityInput("4", shared, ["{\"qualityProfileId\":"])));
        Assert.Equal(ServiceRules.Uhd, backend.HoldingQuality(new HoldingQualityInput("0", shared, [])));
    }

    [Fact]
    public void A_backend_is_active_only_with_a_target_of_its_content_kind()
    {
        var rig = new RequestRig();
        var none = new RequestServiceState(ArrFixture.Service("radarr"), new Dictionary<string, int>());
        var empty = new RequestServiceState(ArrFixture.Service("radarr"), new Dictionary<string, int> { [ServiceRules.Movie] = 0 });
        var series = new RequestServiceState(ArrFixture.Service("sonarr"), new Dictionary<string, int> { [ServiceRules.Series] = 2 });
        var movie = new RequestServiceState(ArrFixture.Service("radarr"), new Dictionary<string, int> { [ServiceRules.Movie] = 1 });

        Assert.Equal(
            (false, false, false, false, true, true),
            (rig.Radarr.IsActive([]), rig.Radarr.IsActive([none, empty]), rig.Radarr.IsActive([series]), rig.Sonarr.IsActive([movie]),
                rig.Radarr.IsActive([empty, movie]), rig.Sonarr.IsActive([series])));
    }

    [Fact]
    public void Radarr_takes_tmdb_movies_and_Sonarr_tmdb_series_with_a_required_tvdb_id()
    {
        var rig = new RequestRig();

        Assert.Equal(("movie", true), (Assert.Single(rig.Radarr.ContentKinds), rig.Radarr.SupportsAdvancedOptions));
        Assert.Equal(("series", true), (Assert.Single(rig.Sonarr.ContentKinds), rig.Sonarr.SupportsAdvancedOptions));
        Assert.Equal("movie:tmdb::", Support(Assert.Single(rig.Radarr.CatalogueSupport)));
        Assert.Equal("series:tmdb:tvdb:tvdb", Support(Assert.Single(rig.Sonarr.CatalogueSupport)));

        static string Support(RequestCatalogueSupport s) =>
            $"{s.ContentKind}:{string.Join(',', s.ProviderIds)}:{string.Join(',', s.AlternateProviderIds)}:{string.Join(',', s.RequiredAlternateProviderIds)}";
    }

    public static TheoryData<string, string, string, string?> InvalidOverrides => new()
    {
        { """{"qualityProfileId":0}""", "profile", "qualityProfileId must be positive.", "qualityProfileId" },
        { """{"rootFolderPath":" "}""", "root_folder", "rootFolderPath needs 1 to 2048 characters.", "rootFolderPath" },
        { $$"""{"rootFolderPath":"/{{new string('a', 2048)}}"}""", "root_folder", "rootFolderPath needs 1 to 2048 characters.", "rootFolderPath" },
        { """{"tags":[3,0]}""", "tags", "tags lists at most 100 positive tag ids.", "tags" },
        { "[]", "json", "The overrides are no JSON object of request fields.", null },
        { "", "json", "The overrides are no JSON object of request fields.", null },
    };

    [Theory]
    [MemberData(nameof(InvalidOverrides))]
    public void A_refused_override_names_its_field_and_text(string json, string variant, string message, string? field)
    {
        var validation = new RequestRig().Sonarr.ValidateOverrides(json);

        Assert.Equal((false, "overrides_invalid", variant, message, field), (validation.IsValid, validation.Code, validation.Variant, validation.Message, validation.Field));
        Assert.Equal(variant switch { "root_folder" => 2048, "tags" => 100, _ => null }, validation.Arguments?["max"]);
    }

    [Fact]
    public void Valid_overrides_are_trimmed_and_sorted_and_none_gives_an_empty_object()
    {
        var backend = new RequestRig().Radarr;
        var tags = $$"""{"tags":[{{string.Join(',', Enumerable.Range(1, 100).Reverse())}}]}""";

        Assert.Equal("""{"qualityProfileId":9,"rootFolderPath":"/movies 4k","tags":[2,5]}""",
            backend.ValidateOverrides("""{"tags":[5,2,5],"rootFolderPath":"  /movies 4k ","qualityProfileId":9}""").NormalizedJson);
        Assert.Equal("{}", backend.ValidateOverrides("{}").NormalizedJson);
        Assert.Equal(Enumerable.Range(1, 100), JsonSerializer.Deserialize<ArrRequestOverrides>(backend.ValidateOverrides(tags).NormalizedJson!, ArrSettingsJson.Options)!.Tags!);
    }

    [Fact]
    public void Target_settings_are_checked_for_the_kind_of_the_backend()
    {
        const string daily = """{"qualityProfileId":4,"rootFolderPath":"/tv","seriesType":"daily"}""";
        var rig = new RequestRig();

        var refused = rig.Radarr.ValidateTargetSettings(daily);
        Assert.Equal((false, "arr.target_field_invalid", "series_fields", (string?)null), (refused.IsValid, refused.Code, refused.Variant, refused.NormalizedJson));
        Assert.Equal(
            """{"qualityProfileId":4,"rootFolderPath":"/tv","tags":[],"seriesType":"daily","seasonFolders":true,"animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""",
            rig.Sonarr.ValidateTargetSettings(daily).NormalizedJson);
    }

    [Fact]
    public async Task Entry_states_come_from_one_bulk_call()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/series", """
            [{"id":41,"title":"Show","seasons":[
              {"seasonNumber":1,"monitored":true,"statistics":{"episodeCount":2,"episodeFileCount":2}},
              {"seasonNumber":2,"monitored":true,"statistics":{"episodeCount":2,"episodeFileCount":1}}]}]
            """);
        rig.Arr.On("GET /api/v3/movie", """[{"id":31,"title":"A","hasFile":true},{"id":32,"title":"B","hasFile":false}]""");
        RequestEntryQuery[] shows =
        [
            RequestEntryQuery.Of("41", ServiceRules.Series, [1]),
            RequestEntryQuery.Of("41", ServiceRules.Series, [2, 1]),
            RequestEntryQuery.Of("41", ServiceRules.Series, []),
            RequestEntryQuery.Of("42", ServiceRules.Series, [1]),
            RequestEntryQuery.Of("x41", ServiceRules.Series, [1]),
        ];
        RequestEntryQuery[] movies =
        [
            RequestEntryQuery.Of("31", ServiceRules.Movie, null), RequestEntryQuery.Of("32", ServiceRules.Movie, null), RequestEntryQuery.Of("33", ServiceRules.Movie, null),
        ];

        var showStates = await rig.Sonarr.GetEntryStatesAsync(ArrFixture.Service("sonarr"), shows, Ct);
        var movieStates = await rig.Radarr.GetEntryStatesAsync(ArrFixture.Service("radarr"), movies, Ct);

        Assert.Equal(
            [RequestEntryState.Complete, RequestEntryState.Incomplete, RequestEntryState.Incomplete, RequestEntryState.Gone, RequestEntryState.Gone],
            shows.Select(q => showStates.Value![q]));
        Assert.Equal([RequestEntryState.Complete, RequestEntryState.Incomplete, RequestEntryState.Gone], movies.Select(q => movieStates.Value![q]));
        Assert.Equal(["GET /api/v3/series", "GET /api/v3/movie"], rig.Arr.Calls);
    }

    [Fact]
    public async Task The_queue_is_read_page_by_page_with_the_entries_as_filter()
    {
        var rig = new RequestRig();
        var page = 0;
        rig.Arr.On("GET /api/v3/queue", (_, _) => Task.FromResult(ScriptedArr.Json(++page == 1
            ? """{"page":1,"pageSize":100,"totalRecords":101,"records":[{"movieId":31,"size":100,"sizeleft":25,"estimatedCompletionTime":"2026-12-30T13:00:00Z"},{"movieId":50,"size":1,"sizeleft":1}]}"""
            : """{"page":2,"pageSize":100,"totalRecords":101,"records":[{"movieId":7,"size":200,"sizeleft":200}]}""")));

        var queue = await rig.Radarr.GetQueueAsync(ArrFixture.Service("radarr"), ["31", "x", "7"], Ct);

        Assert.Equal(
            [new RequestQueueEntry("7", 0, null), new RequestQueueEntry("31", 0.75, new DateTimeOffset(2026, 12, 30, 13, 0, 0, TimeSpan.Zero))],
            queue.Value!);
        Assert.Equal(
            ["GET /api/v3/queue?page=1&pageSize=100&movieIds=7&movieIds=31", "GET /api/v3/queue?page=2&pageSize=100&movieIds=7&movieIds=31"],
            rig.Arr.Calls);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public async Task More_than_100_entries_read_the_whole_queue(int entries, bool filtered)
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/queue", """{"page":1,"pageSize":100,"totalRecords":500,"records":[]}""");

        var queue = await rig.Sonarr.GetQueueAsync(ArrFixture.Service("sonarr"), [.. Enumerable.Range(1, entries).Select(ArrKeys.Format)], Ct);

        Assert.Empty(queue.Value!);
        var filter = filtered ? string.Concat(Enumerable.Range(1, entries).Select(i => $"&seriesIds={i}")) : "";
        Assert.Equal(["GET /api/v3/queue?page=1&pageSize=100" + filter], rig.Arr.Calls);
    }

    [Fact]
    public async Task Holdings_come_from_one_bulk_call()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/movie", """[{"id":100,"tmdbId":603,"hasFile":true,"qualityProfileId":6},{"id":20,"tmdbId":550,"monitored":true,"qualityProfileId":7},{"id":30,"tmdbId":551}]""");

        var holdings = await rig.Radarr.ListHoldingsAsync(ArrFixture.Service("radarr"), Ct);

        Assert.Equal(["20 movie 7 550", "100 movie 6 603"],
            holdings.Value!.Select(h => $"{h.EntryKey} {h.ContentKind} {h.QualityKey} {h.CatalogueIds["tmdb"]}"));
        Assert.Equal(["GET /api/v3/movie"], rig.Arr.Calls);
    }

    [Fact]
    public async Task Advanced_options_list_profiles_and_tags_by_id_and_root_folders_by_path()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/qualityprofile", """[{"id":9,"name":"Ultra-HD"},{"id":6,"name":"HD-1080p"}]""");
        rig.Arr.On("GET /api/v3/rootfolder", """[{"id":1,"path":"/uhd"},{"id":2},{"id":3,"path":"/movies"}]""");
        rig.Arr.On("GET /api/v3/tag", """[{"id":5,"label":"4k"},{"id":3}]""");

        var options = (await rig.Radarr.GetAdvancedOptionsAsync(ArrFixture.Service("radarr"), ServiceRules.Movie, Ct))!.Value!;

        Assert.Equal([new RequestOption(6, "HD-1080p"), new RequestOption(9, "Ultra-HD")], options.Profiles);
        Assert.Equal(["/movies", "/uhd"], options.RootFolders);
        Assert.Equal([new RequestOption(3, ""), new RequestOption(5, "4k")], options.Tags);
    }

    /// <summary>The code of every read of <paramref name="service"/>, <c>ok</c> for an answer.</summary>
    private static async Task<string[]> ReadAllAsync(ArrRequestBackend backend, ServiceRecord service) =>
    [
        (await backend.GetEntryStatesAsync(service, [RequestEntryQuery.Of("31", ServiceRules.Movie, null)], Ct)).Code ?? "ok",
        (await backend.GetQueueAsync(service, ["31"], Ct)).Code ?? "ok",
        (await backend.ListHoldingsAsync(service, Ct)).Code ?? "ok",
        (await backend.GetAdvancedOptionsAsync(service, ServiceRules.Movie, Ct))!.Code ?? "ok",
    ];

    [Fact]
    public async Task A_service_of_the_other_kind_a_deleted_one_and_an_unreadable_key_do_not_answer_without_a_request()
    {
        var rig = new RequestRig();

        Assert.Equal(Enumerable.Repeat("arr.not_found", 4), await ReadAllAsync(rig.Radarr, ArrFixture.Service("sonarr")));
        Assert.Empty(rig.Services.Asked);
        rig.Services.Deleted = true;
        Assert.Equal(Enumerable.Repeat("arr.not_found", 4), await ReadAllAsync(rig.Radarr, ArrFixture.Service("radarr")));
        rig.Services.Deleted = false;
        rig.Services.ApiKey = null;
        Assert.Equal(Enumerable.Repeat("arr.api_key_unreadable", 4), await ReadAllAsync(rig.Radarr, ArrFixture.Service("radarr")));

        Assert.Empty(rig.Arr.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "arr.unauthorized")]
    [InlineData(HttpStatusCode.BadGateway, "arr.bad_response")]
    public async Task An_arr_error_keeps_its_code(HttpStatusCode status, string code)
    {
        var rig = new RequestRig();
        foreach (var path in new[] { "movie", "queue", "qualityprofile" })
            rig.Arr.On("GET /api/v3/" + path, "", status);

        Assert.Equal(Enumerable.Repeat(code, 4), await ReadAllAsync(rig.Radarr, ArrFixture.Service("radarr")));
    }

    [Fact]
    public async Task The_pages_of_a_queue_share_the_budget_of_105_seconds()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/queue", (_, _) =>
        {
            rig.Advance(30);
            return Task.FromResult(ScriptedArr.Json("""{"page":1,"pageSize":100,"totalRecords":100000,"records":[{"movieId":31,"size":1,"sizeleft":0}]}"""));
        });

        var queue = await rig.Radarr.GetQueueAsync(ArrFixture.Service("radarr"), ["31"], Ct);

        Assert.Equal((false, "arr.unreachable", 4), (queue.IsOk, queue.Code, rig.Arr.Calls.Count));
    }

    [Fact]
    public async Task Entry_states_and_holdings_end_with_the_100_seconds_of_their_call_and_options_after_14()
    {
        var rig = new RequestRig();
        var service = ArrFixture.Service("radarr");

        var bulk = rig.Arr.Stall("GET /api/v3/movie");
        var states = rig.Radarr.GetEntryStatesAsync(service, [], Ct);
        await bulk.WaitAsync(Ct);
        rig.Advance(99.999);
        Assert.False(states.IsCompleted);
        rig.Advance(0.001);
        Assert.Equal("arr.unreachable", (await states).Code);

        bulk = rig.Arr.Stall("GET /api/v3/movie");
        var holdings = rig.Radarr.ListHoldingsAsync(service, Ct);
        await bulk.WaitAsync(Ct);
        rig.Advance(100);
        Assert.Equal("arr.unreachable", (await holdings).Code);

        rig.Arr.On("GET /api/v3/qualityprofile", "[]");
        var roots = rig.Arr.Stall("GET /api/v3/rootfolder");
        var options = rig.Radarr.GetAdvancedOptionsAsync(service, ServiceRules.Movie, Ct);
        await roots.WaitAsync(Ct);
        rig.Advance(13.999);
        Assert.False(options.IsCompleted);
        rig.Advance(0.001);
        Assert.Equal("arr.unreachable", (await options)!.Code);
    }

    [Fact]
    public async Task A_cancelled_host_stays_a_cancellation()
    {
        var rig = new RequestRig();
        using var host = new CancellationTokenSource();
        var bulk = rig.Arr.Stall("GET /api/v3/movie");

        var holdings = rig.Radarr.ListHoldingsAsync(ArrFixture.Service("radarr"), host.Token);
        await bulk.WaitAsync(Ct);
        await host.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => holdings);
    }
}
