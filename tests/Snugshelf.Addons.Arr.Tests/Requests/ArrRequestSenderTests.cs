using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>
/// Every call of a send with method, path, query and body. The expected calls of a new, existing, anime, 4K and tagged title are
/// those recorded from the built-in code (<c>IntegrationTests/Arr/Recorded/Fixtures/send-*.json</c>; the 4K series with other profiles).
/// </summary>
public sealed class ArrRequestSenderTests
{
    private const string FindMovie = "GET /api/v3/movie?tmdbId=438631";
    private const string LookupMovie = "GET /api/v3/movie/lookup/tmdb?tmdbId=438631";
    private const string FindSeries = "GET /api/v3/series?tvdbId=81189";
    private const string LookupSeries = "GET /api/v3/series/lookup?term=tvdb:81189";

    private const string AddedMovie =
        """POST /api/v3/movie {"title":"Movie 438631","tmdbId":438631,"year":2020,"titleSlug":"438631","images":[],"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3],"minimumAvailability":"inCinemas","monitored":true,"addOptions":{"searchForMovie":true}}""";

    private static readonly ArrTargetSettings MovieTarget = new()
    {
        QualityProfileId = 6, RootFolderPath = "/movies", Tags = [3], MinimumAvailability = ArrMinimumAvailability.InCinemas,
    };

    private static readonly ArrTargetSettings SeriesTarget = new()
    {
        QualityProfileId = 4, RootFolderPath = "/tv", Tags = [7], SeriesType = ArrSeriesType.Standard, SeasonFolders = true,
        AnimeQualityProfileId = 8, AnimeRootFolderPath = "/anime", AnimeTags = [2],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RequestSendContext Movie(ArrTargetSettings? target = null, string quality = ServiceRules.Standard) => new()
    {
        RequestId = Guid.Parse("01938a2b-0000-7000-8000-0000000000aa"),
        ContentKind = ServiceRules.Movie,
        CatalogueProviderId = "tmdb",
        CatalogueKey = "438631",
        Quality = quality,
        Service = ArrFixture.Service("radarr"),
        TargetSettingsJson = (target ?? MovieTarget).Write(),
        UserId = Guid.Parse("01938a2b-0000-7000-8000-00000000c0de"),
        UserName = "Jane Doe",
    };

    private static RequestSendContext Show(ArrTargetSettings? target = null, string quality = ServiceRules.Standard, params int[] seasons) =>
        Movie(quality: quality) with
        {
            ContentKind = ServiceRules.Series,
            CatalogueKey = "1396",
            AlternateIds = new Dictionary<string, string> { ["tvdb"] = "81189" },
            Seasons = [.. seasons.Select(n => new RequestSendSeason(n, [1]))],
            Service = ArrFixture.Service("sonarr"),
            TargetSettingsJson = (target ?? SeriesTarget).Write(),
        };

    private static ServiceTargetRecord StoredTarget(ArrTargetSettings settings, string quality = ServiceRules.Standard) =>
        new(Guid.NewGuid(), ArrFixture.Service("radarr").Id, ServiceRules.Movie, quality, quality, true, settings.Write(), 1);

    private static RequestRig MovieRig()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/movie/lookup/tmdb", """{"id":0,"title":"Movie 438631","tmdbId":438631,"year":2020,"titleSlug":"438631","images":[]}""");
        rig.Arr.On("GET /api/v3/tag", """[{"id":3,"label":"family"},{"id":5,"label":"4k"}]""");
        rig.Arr.On("POST /api/v3/tag", """{"id":6,"label":"snugshelf-jane-doe-0000c0de"}""", HttpStatusCode.Created);
        return rig;
    }

    private static RequestRig SeriesRig()
    {
        var rig = new RequestRig();
        rig.Arr.On("GET /api/v3/series/lookup",
            """[{"title":"Other","tvdbId":1,"seasons":[]},{"title":"Series 81189","tvdbId":81189,"year":2020,"titleSlug":"81189","images":[],"seasons":[{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":false},{"seasonNumber":2,"monitored":false}]}]""");
        rig.Arr.On("GET /api/v3/tag", """[{"id":2,"label":"anime"},{"id":7,"label":"tv"}]""");
        rig.Arr.On("POST /api/v3/tag", """{"id":8,"label":"snugshelf-jane-doe-0000c0de"}""", HttpStatusCode.Created);
        return rig;
    }

    private static void AddExistingMovie(RequestRig rig) =>
        rig.Arr.Titles.Add(new JsonObject { ["id"] = 77, ["title"] = "Dune", ["tmdbId"] = 438631, ["qualityProfileId"] = 6, ["monitored"] = false, ["hasFile"] = true });

    // Season 1 episode 2 was unmonitored by a cleanup run; season 3 episode 1 is already monitored.
    private static void AddExistingSeries(RequestRig rig)
    {
        rig.Arr.Titles.Add(new JsonObject
        {
            ["id"] = 41, ["title"] = "Show", ["tvdbId"] = 81189, ["qualityProfileId"] = 4, ["monitored"] = false,
            ["seasons"] = new JsonArray([.. new[] { 1, 2, 3 }.Select(n => (JsonNode)new JsonObject { ["seasonNumber"] = n, ["monitored"] = n == 1 })]),
        });
        rig.Arr.On("GET /api/v3/episode", """
            [
              {"id":4101,"seriesId":41,"seasonNumber":1,"episodeNumber":1,"monitored":true,"episodeFileId":0},
              {"id":4102,"seriesId":41,"seasonNumber":1,"episodeNumber":2,"monitored":false,"episodeFileId":0},
              {"id":4201,"seriesId":41,"seasonNumber":2,"episodeNumber":1,"monitored":false,"episodeFileId":0},
              {"id":4302,"seriesId":41,"seasonNumber":3,"episodeNumber":2,"monitored":false,"episodeFileId":0},
              {"id":4301,"seriesId":41,"seasonNumber":3,"episodeNumber":1,"monitored":true,"episodeFileId":0}
            ]
            """);
    }

    private static string AddedSeries(string seasons, int profile, string root, int tag, string type) =>
        $$$"""POST /api/v3/series {"title":"Series 81189","tvdbId":81189,"year":2020,"titleSlug":"81189","images":[],"seasons":[{{{seasons}}}],"qualityProfileId":{{{profile}}},"rootFolderPath":"{{{root}}}","tags":[{{{tag}}}],"seasonFolder":true,"seriesType":"{{{type}}}","monitored":true,"addOptions":{"ignoreEpisodesWithFiles":true,"ignoreEpisodesWithoutFiles":false,"searchForMissingEpisodes":true,"searchForCutoffUnmetEpisodes":false}}""";

    [Fact]
    public async Task A_new_movie_is_looked_up_and_added_and_a_repeat_only_changes_it()
    {
        var rig = MovieRig();

        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));
        Assert.Equal([FindMovie, LookupMovie, AddedMovie], rig.Arr.Calls);
        Assert.Equal(["ReadSecretAsync"], rig.Services.Asked);

        rig.Arr.ForgetCalls();
        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));
        Assert.Equal(
            [FindMovie, """PUT /api/v3/movie/editor {"movieIds":[9001],"monitored":true}""", """POST /api/v3/command {"name":"MoviesSearch","movieIds":[9001]}"""],
            rig.Arr.Calls);
    }

    [Fact]
    public async Task A_new_series_is_added_with_exactly_the_requested_seasons_monitored()
    {
        var rig = SeriesRig();

        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Sonarr.SendAsync(Show(seasons: [2, 1, 2]), Ct));

        Assert.Equal(
            [
                FindSeries, LookupSeries,
                AddedSeries("""{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":true}""", 4, "/tv", 7, "standard"),
            ],
            rig.Arr.Calls);
    }

    [Fact]
    public async Task An_anime_series_takes_the_anime_values_unless_the_request_overrides_the_profile()
    {
        const string seasons = """{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false}""";
        var rig = SeriesRig();

        await rig.Sonarr.SendAsync(Show(seasons: 1) with { IsAnime = true }, Ct);
        Assert.Equal(AddedSeries(seasons, 8, "/anime", 2, "anime"), rig.Arr.Calls[^1]);

        rig.Arr.Titles.Clear();
        await rig.Sonarr.SendAsync(Show(seasons: 1) with { IsAnime = true, OverridesJson = """{"qualityProfileId":5}""" }, Ct);
        Assert.Equal(AddedSeries(seasons, 5, "/tv", 7, "anime"), rig.Arr.Calls[^1]);

        rig.Arr.Titles.Clear();
        await rig.Sonarr.SendAsync(Show(seasons: 1) with { IsAnime = true, OverridesJson = """{"rootFolderPath":"/own","tags":[9]}""" }, Ct);
        Assert.Equal(AddedSeries(seasons, 8, "/own", 9, "anime"), rig.Arr.Calls[^1]);
    }

    [Fact]
    public async Task The_overrides_of_a_movie_go_before_the_target()
    {
        var rig = MovieRig();

        await rig.Radarr.SendAsync(Movie(MovieTarget with { SearchOnAdd = false, MinimumAvailability = null }) with
        {
            OverridesJson = """{"qualityProfileId":9,"rootFolderPath":"/uhd","tags":[]}""",
        }, Ct);

        Assert.Equal(
            """POST /api/v3/movie {"title":"Movie 438631","tmdbId":438631,"year":2020,"titleSlug":"438631","images":[],"qualityProfileId":9,"rootFolderPath":"/uhd","tags":[],"minimumAvailability":"released","monitored":true,"addOptions":{"searchForMovie":false}}""",
            rig.Arr.Calls[^1]);
    }

    [Fact]
    public async Task Further_seasons_of_an_existing_series_change_only_the_named_fields()
    {
        var rig = SeriesRig();
        AddExistingSeries(rig);

        Assert.Equal(RequestSendOutcome.Sent("41"), await rig.Sonarr.SendAsync(Show(seasons: [2, 3]), Ct));

        Assert.Equal(
            [
                FindSeries,
                """POST /api/v3/seasonpass {"series":[{"id":41,"monitored":true,"seasons":[{"seasonNumber":2,"monitored":true},{"seasonNumber":3,"monitored":true}]}]}""",
                "GET /api/v3/episode?seriesId=41",
                """PUT /api/v3/episode/monitor {"episodeIds":[4201,4302],"monitored":true}""",
                """POST /api/v3/command {"name":"SeasonSearch","seriesId":41,"seasonNumber":2}""",
                """POST /api/v3/command {"name":"SeasonSearch","seriesId":41,"seasonNumber":3}""",
            ],
            rig.Arr.Calls);
    }

    [Fact]
    public async Task A_4K_request_raises_the_profile_of_a_standard_target_only()
    {
        var rig = MovieRig();
        AddExistingMovie(rig);
        var uhd = MovieTarget with { QualityProfileId = 9 };
        rig.Services.Targets.AddRange([StoredTarget(MovieTarget), StoredTarget(uhd, ServiceRules.Uhd)]);

        Assert.Equal(RequestSendOutcome.Sent("77"), await rig.Radarr.SendAsync(Movie(uhd, ServiceRules.Uhd), Ct));
        Assert.Equal(
            [
                FindMovie, """PUT /api/v3/movie/editor {"movieIds":[77],"monitored":true,"qualityProfileId":9,"moveFiles":false}""",
                """POST /api/v3/command {"name":"MoviesSearch","movieIds":[77]}""",
            ],
            rig.Arr.Calls);

        // Neither down from 4K nor away from a profile no standard target has.
        const string monitorOnly = """PUT /api/v3/movie/editor {"movieIds":[77],"monitored":true}""";
        rig.Arr.Titles[0]!["qualityProfileId"] = 9;
        await rig.Radarr.SendAsync(Movie(), Ct);
        Assert.Equal(monitorOnly, rig.Arr.Calls[^2]);
        rig.Arr.Titles[0]!["qualityProfileId"] = 12;
        await rig.Radarr.SendAsync(Movie(uhd, ServiceRules.Uhd), Ct);
        Assert.Equal(monitorOnly, rig.Arr.Calls[^2]);
    }

    [Fact]
    public async Task A_4K_series_request_raises_the_profile_and_searches_every_requested_season()
    {
        var rig = SeriesRig();
        AddExistingSeries(rig);
        rig.Arr.Titles[0]!["qualityProfileId"] = 8;
        // Profile 8 is the anime profile of the standard target.
        rig.Services.Targets.Add(StoredTarget(SeriesTarget));
        var uhd = SeriesTarget with { QualityProfileId = 11, AnimeQualityProfileId = null };

        Assert.Equal(RequestSendOutcome.Sent("41"), await rig.Sonarr.SendAsync(Show(uhd, ServiceRules.Uhd, 1, 2), Ct));

        Assert.Equal(
            [
                FindSeries,
                """PUT /api/v3/series/editor {"seriesIds":[41],"qualityProfileId":11,"moveFiles":false}""",
                """POST /api/v3/seasonpass {"series":[{"id":41,"monitored":true,"seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":true}]}]}""",
                "GET /api/v3/episode?seriesId=41",
                """PUT /api/v3/episode/monitor {"episodeIds":[4102,4201],"monitored":true}""",
                """POST /api/v3/command {"name":"SeasonSearch","seriesId":41,"seasonNumber":1}""",
                """POST /api/v3/command {"name":"SeasonSearch","seriesId":41,"seasonNumber":2}""",
            ],
            rig.Arr.Calls);
    }

    [Fact]
    public async Task The_user_tag_is_created_when_missing_and_found_without_regard_to_case()
    {
        const string newTag = """POST /api/v3/tag {"label":"snugshelf-jane-doe-0000c0de"}""";
        var rig = MovieRig();
        var target = MovieTarget with { TagRequestsWithUser = true };

        await rig.Radarr.SendAsync(Movie(target), Ct);
        Assert.Equal(
            [FindMovie, "GET /api/v3/tag", newTag, LookupMovie, AddedMovie.Replace("[3]", "[3,6]", StringComparison.Ordinal)],
            rig.Arr.Calls);

        rig.Arr.ForgetCalls();
        rig.Arr.On("GET /api/v3/tag", """[{"id":12,"label":"Snugshelf-Jane-Doe-0000C0DE"}]""");
        await rig.Radarr.SendAsync(Movie(target), Ct);
        Assert.Equal(
            [
                FindMovie, "GET /api/v3/tag", """PUT /api/v3/movie/editor {"movieIds":[9001],"monitored":true,"tags":[12],"applyTags":"add"}""",
                """POST /api/v3/command {"name":"MoviesSearch","movieIds":[9001]}""",
            ],
            rig.Arr.Calls);

        var series = SeriesRig();
        AddExistingSeries(series);
        await series.Sonarr.SendAsync(Show(SeriesTarget with { TagRequestsWithUser = true }, seasons: 3), Ct);
        Assert.Equal(
            [
                FindSeries, "GET /api/v3/tag", newTag, """PUT /api/v3/series/editor {"seriesIds":[41],"tags":[8],"applyTags":"add"}""",
                """POST /api/v3/seasonpass {"series":[{"id":41,"monitored":true,"seasons":[{"seasonNumber":3,"monitored":true}]}]}""",
                "GET /api/v3/episode?seriesId=41", """PUT /api/v3/episode/monitor {"episodeIds":[4302],"monitored":true}""",
                """POST /api/v3/command {"name":"SeasonSearch","seriesId":41,"seasonNumber":3}""",
            ],
            series.Arr.Calls);
    }

    [Fact]
    public async Task What_the_request_or_the_instance_lacks_is_refused_before_any_write()
    {
        var movie = MovieRig();
        Assert.Equal(RequestSendOutcome.Failed("refused", "The request has no valid TMDB id."),
            await movie.Radarr.SendAsync(Movie() with { CatalogueProviderId = "bookdb" }, Ct));
        Assert.Equal(RequestSendOutcome.Failed("refused", "The request has no valid TMDB id."),
            await movie.Radarr.SendAsync(Movie() with { CatalogueKey = "0" }, Ct));
        Assert.Empty(movie.Arr.Calls);

        var series = SeriesRig();
        Assert.Equal(RequestSendOutcome.Failed("refused", "The request has no valid TVDB id."),
            await series.Sonarr.SendAsync(Show(seasons: 1) with { AlternateIds = new Dictionary<string, string>() }, Ct));
        Assert.Equal(RequestSendOutcome.Failed("refused", "The request names no season."), await series.Sonarr.SendAsync(Show(), Ct));
        Assert.Empty(series.Arr.Calls);
        Assert.Equal(RequestSendOutcome.Failed("season_unknown", "Season 5 is unknown to the *arr instance."),
            await series.Sonarr.SendAsync(Show(seasons: [2, 5]), Ct));
        Assert.Equal([FindSeries, LookupSeries], series.Arr.Calls);

        series.Arr.ForgetCalls();
        AddExistingSeries(series);
        Assert.Equal(RequestSendOutcome.Failed("season_unknown", "Season 4 is unknown to the *arr instance."),
            await series.Sonarr.SendAsync(Show(seasons: [4, 5]), Ct));
        Assert.Equal([FindSeries], series.Arr.Calls);

        series.Arr.Titles.Clear();
        series.Arr.On("GET /api/v3/series/lookup", "[]");
        Assert.Equal(RequestSendOutcome.Failed("refused", "The *arr instance does not know the TVDB id 81189."),
            await series.Sonarr.SendAsync(Show(seasons: 1), Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "refused", "The instance answered 400 for POST api/v3/movie. Invalid Path")]
    [InlineData(HttpStatusCode.Conflict, "refused", "The instance answered 409 for POST api/v3/movie.")]
    [InlineData(HttpStatusCode.Unauthorized, "unreachable", "The instance rejected the API key.")]
    [InlineData(HttpStatusCode.InternalServerError, "unreachable", "The instance answered 500 for POST api/v3/movie.")]
    public async Task A_refused_add_names_its_reason_and_is_not_looked_up_again(HttpStatusCode status, string code, string message)
    {
        var rig = MovieRig();
        rig.Arr.On("POST /api/v3/movie", """[{"propertyName":"Path","errorMessage":"Invalid Path"}]""", status);

        Assert.Equal(RequestSendOutcome.Failed(code, message), await rig.Radarr.SendAsync(Movie(), Ct));

        Assert.Equal([FindMovie, LookupMovie, AddedMovie], rig.Arr.Calls);
    }

    [Fact]
    public async Task A_service_deleted_meanwhile_or_of_an_unknown_kind_is_gone_and_an_unreadable_key_is_an_outage()
    {
        var gone = RequestSendOutcome.Failed("instance_gone", "The *arr instance of the request target no longer exists.");
        var rig = MovieRig();

        Assert.Equal(gone, await rig.Radarr.SendAsync(Movie() with { Service = ArrFixture.Service("vault") }, Ct));
        rig.Services.Deleted = true;
        Assert.Equal(gone, await rig.Radarr.SendAsync(Movie(), Ct));
        rig.Services.Deleted = false;
        rig.Services.ApiKey = null;
        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The stored API key of the *arr instance cannot be decrypted."),
            await rig.Radarr.SendAsync(Movie(), Ct));

        Assert.Empty(rig.Arr.Calls);
    }

    [Fact]
    public async Task An_add_without_an_answer_is_looked_up_and_counts_as_sent()
    {
        var rig = MovieRig();
        rig.Arr.On("POST /api/v3/movie", (body, _) =>
        {
            rig.Arr.Add(body);
            throw new TaskCanceledException("The request timed out.", new TimeoutException());
        });

        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));

        Assert.Equal([FindMovie, LookupMovie, AddedMovie, FindMovie], rig.Arr.Calls);
    }

    [Fact]
    public async Task An_unreachable_add_that_did_not_happen_stays_an_outage_also_when_the_look_fails()
    {
        var rig = MovieRig();
        var outage = RequestSendOutcome.Failed("unreachable", "The instance is not reachable: down");
        rig.Arr.On("POST /api/v3/movie", (_, _) => throw new HttpRequestException("down"));

        Assert.Equal(outage, await rig.Radarr.SendAsync(Movie(), Ct));
        Assert.Equal([FindMovie, LookupMovie, AddedMovie, FindMovie], rig.Arr.Calls);

        rig.Arr.On("POST /api/v3/movie", (_, _) =>
        {
            rig.Arr.On("GET /api/v3/movie", "", HttpStatusCode.BadGateway);
            throw new HttpRequestException("down");
        });
        Assert.Equal(outage, await rig.Radarr.SendAsync(Movie(), Ct));
    }

    [Fact]
    public async Task An_add_answered_without_an_id_is_looked_up()
    {
        var rig = MovieRig();
        rig.Arr.On("POST /api/v3/movie", "{}", HttpStatusCode.Created);
        Assert.Equal(RequestSendOutcome.Failed("refused", "The *arr instance did not return the added entry."), await rig.Radarr.SendAsync(Movie(), Ct));

        rig.Arr.On("POST /api/v3/movie", (body, _) =>
        {
            rig.Arr.Add(body);
            return Task.FromResult(ScriptedArr.Json("{}", HttpStatusCode.Created));
        });
        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));
    }

    [Theory]
    [InlineData("\"9001\"")]
    [InlineData("1.5")]
    [InlineData("{}")]
    public async Task An_add_answered_with_an_id_that_is_no_number_is_looked_up(string id)
    {
        var rig = MovieRig();
        rig.Arr.On("POST /api/v3/movie", (body, _) =>
        {
            rig.Arr.Add(body);
            return Task.FromResult(ScriptedArr.Json($$"""{"id":{{id}}}""", HttpStatusCode.Created));
        });

        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));
    }

    [Theory]
    [InlineData("""[{"tvdbId":81189,"seasons":[{"seasonNumber":"1"}]}]""", "unreachable", "The instance sent an answer without a valid seasonNumber.")]
    [InlineData("""[{"tvdbId":81189,"seasons":[{"monitored":true}]}]""", "unreachable", "The instance sent an answer without a valid seasonNumber.")]
    [InlineData("""[{"tvdbId":"81189","seasons":[]}]""", "refused", "The *arr instance does not know the TVDB id 81189.")]
    [InlineData("[null]", "unreachable", "The instance sent an answer that is not *arr API v3 JSON.")]
    public async Task A_lookup_with_fields_of_another_type_fails_the_send_before_any_write(string lookup, string code, string message)
    {
        var rig = SeriesRig();
        rig.Arr.On("GET /api/v3/series/lookup", lookup);

        Assert.Equal(RequestSendOutcome.Failed(code, message), await rig.Sonarr.SendAsync(Show(seasons: 1), Ct));
        Assert.DoesNotContain(rig.Arr.Calls, c => !c.StartsWith("GET ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_existing_series_that_lists_a_season_twice_fails_the_send_before_any_write()
    {
        var rig = SeriesRig();
        AddExistingSeries(rig);
        rig.Arr.Titles[0]!["seasons"]!.AsArray().Add(new JsonObject { ["seasonNumber"] = 2, ["monitored"] = true });

        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The instance lists season 2 twice."), await rig.Sonarr.SendAsync(Show(seasons: 1), Ct));
        Assert.Equal(["GET /api/v3/series?tvdbId=81189"], rig.Arr.Calls);
    }

    [Fact]
    public async Task A_created_user_tag_without_a_valid_id_fails_the_send_before_the_add()
    {
        var rig = MovieRig();
        rig.Arr.On("POST /api/v3/tag", """{"id":"6"}""", HttpStatusCode.Created);

        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The instance sent an answer without a valid id."), await rig.Radarr.SendAsync(Movie(MovieTarget with { TagRequestsWithUser = true }), Ct));
        Assert.DoesNotContain(rig.Arr.Calls, c => c.StartsWith("POST /api/v3/movie", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_end_of_the_budget_during_the_add_still_finds_the_added_entry()
    {
        var rig = SeriesRig();
        // The find takes 10 s, so the budget of 105 s ends before the 100 s of the add.
        rig.Arr.On("GET /api/v3/series", (_, _) =>
        {
            rig.Advance(10);
            rig.Arr.Forget("GET /api/v3/series");
            return Task.FromResult(ScriptedArr.Json("[]"));
        });
        var add = rig.Arr.Stall("POST /api/v3/series", body => rig.Arr.Add(body));

        var send = rig.Sonarr.SendAsync(Show(seasons: 1), Ct);
        await add.WaitAsync(Ct);
        rig.Advance(94.999);
        Assert.False(send.IsCompleted);
        rig.Advance(0.001);

        Assert.Equal(RequestSendOutcome.Sent("9001"), await send);
        Assert.Equal([FindSeries, FindSeries], rig.Arr.Calls.Where(c => c == FindSeries));
    }

    [Fact]
    public async Task The_last_look_ends_a_second_before_the_limit_of_the_host_and_a_retry_adds_nothing_twice()
    {
        var rig = MovieRig();
        Task? look = null;
        rig.Arr.On("GET /api/v3/movie/lookup/tmdb", (_, _) =>
        {
            rig.Advance(10);
            return Task.FromResult(ScriptedArr.Json("""{"title":"Dune","tmdbId":438631}"""));
        });
        var add = rig.Arr.Stall("POST /api/v3/movie", body =>
        {
            rig.Arr.Add(body);
            look = rig.Arr.Stall("GET /api/v3/movie");
        });

        var send = rig.Radarr.SendAsync(Movie(), Ct);
        await add.WaitAsync(Ct);
        rig.Advance(95);
        await look!.WaitAsync(Ct);
        rig.Advance(13.999);
        Assert.False(send.IsCompleted);
        rig.Advance(0.001);
        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The instance did not answer in time."), await send);

        rig.Arr.Forget("GET /api/v3/movie");
        rig.Arr.ForgetCalls();
        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(), Ct));
        Assert.Equal(
            [FindMovie, """PUT /api/v3/movie/editor {"movieIds":[9001],"monitored":true}""", """POST /api/v3/command {"name":"MoviesSearch","movieIds":[9001]}"""],
            rig.Arr.Calls);
    }

    [Fact]
    public async Task The_calls_of_one_send_share_one_budget()
    {
        var rig = MovieRig();
        rig.Arr.On("GET /api/v3/movie", (_, _) =>
        {
            rig.Advance(60);
            return Task.FromResult(ScriptedArr.Json("[]"));
        });
        var lookup = rig.Arr.Stall("GET /api/v3/movie/lookup/tmdb");

        var send = rig.Radarr.SendAsync(Movie(), Ct);
        await lookup.WaitAsync(Ct);
        rig.Advance(44.999);
        Assert.False(send.IsCompleted);
        rig.Advance(0.001);

        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The instance did not answer in time."), await send);
        Assert.Equal([FindMovie, LookupMovie], rig.Arr.Calls);
    }

    [Fact]
    public async Task An_aborted_approval_stays_a_cancellation_and_the_retry_finds_the_added_entry()
    {
        var rig = MovieRig();
        using var approval = new CancellationTokenSource();
        var add = rig.Arr.Stall("POST /api/v3/movie", body => rig.Arr.Add(body));

        var send = rig.Radarr.SendAsync(Movie(), approval.Token);
        await add.WaitAsync(Ct);
        await approval.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Equal([FindMovie, LookupMovie, AddedMovie], rig.Arr.Calls);

        rig.Arr.ForgetCalls();
        Assert.Equal(RequestSendOutcome.Sent("9001"), await rig.Radarr.SendAsync(Movie(MovieTarget with { SearchOnAdd = false }), Ct));
        Assert.Equal([FindMovie, """PUT /api/v3/movie/editor {"movieIds":[9001],"monitored":true}"""], rig.Arr.Calls);
    }

    [Fact]
    public async Task A_failed_send_is_logged_without_the_API_key()
    {
        var rig = MovieRig();
        rig.Arr.On("GET /api/v3/movie", (_, _) => throw new HttpRequestException("proxy refused " + ArrFixture.ApiKey));

        var outcome = await rig.Radarr.SendAsync(Movie(), Ct);

        Assert.Equal(RequestSendOutcome.Failed("unreachable", "The instance is not reachable: proxy refused ***"), outcome);
        var line = Assert.Single(rig.Log.Lines);
        Assert.StartsWith(
            "Warning: Request 01938a2b-0000-7000-8000-0000000000aa: sending to *arr instance 0193a000-0000-7000-8000-000000000001 failed (arr.unreachable)",
            line, StringComparison.Ordinal);
        Assert.DoesNotContain(ArrFixture.ApiKey, line, StringComparison.Ordinal);
    }
}
