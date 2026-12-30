using System.Net;
using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrApiTests
{
    private const string Movies = "/radarr/api/v3/movie";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_read_goes_below_the_url_prefix_with_the_key_header_through_the_client_arr()
    {
        var arr = new ArrFixture();
        arr.Handler.On(Movies, ArrFixture.Answer("radarr-movie.json"));

        var movies = await arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct);

        Assert.Equal([new ArrRequest("GET /radarr/api/v3/movie", null, ArrFixture.ApiKey)], arr.Handler.Requests);
        Assert.Equal(["arr"], arr.Http.Names);
        var film = movies.Single(m => m.Id == 21);
        Assert.Equal(("/movies/Quiet Orbit (2021)", true, 700001, "tt7000001", 6), (film.Path, film.HasFile, film.TmdbId, film.ImdbId, film.QualityProfileId));
        Assert.Equal((201, 8123456789, new DateTimeOffset(2022, 2, 12, 3, 44, 10, TimeSpan.Zero)), (film.MovieFile!.Id, film.MovieFile.Size, film.MovieFile.DateAdded));
    }

    [Fact]
    public async Task Every_read_has_the_path_and_query_of_today()
    {
        var arr = new ArrFixture();
        foreach (var path in new[] { "rootfolder", "qualityprofile", "tag", "movie", "moviefile" })
            arr.Handler.On("/radarr/api/v3/" + path, "[]");
        foreach (var path in new[] { "series", "episode", "episodefile", "series/lookup" })
            arr.Handler.On("/sonarr/api/v3/" + path, "[]");
        foreach (var path in new[] { "/radarr/api/v3/system/status", "/radarr/api/v3/movie/21", "/radarr/api/v3/movie/lookup/tmdb", "/sonarr/api/v3/series/11" })
            arr.Handler.On(path, "{}");

        await arr.Api.GetStatusAsync(ArrFixture.Radarr, Ct);
        await arr.Api.GetRootFoldersAsync(ArrFixture.Radarr, Ct);
        await arr.Api.GetQualityProfilesAsync(ArrFixture.Radarr, Ct);
        await arr.Api.GetTagsAsync(ArrFixture.Radarr, Ct);
        await arr.Api.GetMovieAsync(ArrFixture.Radarr, 21, Ct);
        await arr.Api.GetMoviesByTmdbAsync(ArrFixture.Radarr, 700001, Ct);
        await arr.Api.GetMovieFilesAsync(ArrFixture.Radarr, 21, Ct);
        await arr.Api.LookupMovieAsync(ArrFixture.Radarr, 700001, Ct);
        await arr.Api.GetSeriesAsync(ArrFixture.Sonarr, Ct);
        await arr.Api.GetSeriesAsync(ArrFixture.Sonarr, 11, Ct);
        await arr.Api.GetSeriesByTvdbAsync(ArrFixture.Sonarr, 350001, Ct);
        await arr.Api.GetEpisodesAsync(ArrFixture.Sonarr, 11, Ct);
        await arr.Api.GetEpisodeFilesAsync(ArrFixture.Sonarr, 11, Ct);
        await arr.Api.LookupSeriesAsync(ArrFixture.Sonarr, 350001, Ct);

        Assert.Equal(
            [
                "GET /radarr/api/v3/system/status",
                "GET /radarr/api/v3/rootfolder",
                "GET /radarr/api/v3/qualityprofile",
                "GET /radarr/api/v3/tag",
                "GET /radarr/api/v3/movie/21",
                "GET /radarr/api/v3/movie?tmdbId=700001",
                "GET /radarr/api/v3/moviefile?movieId=21",
                "GET /radarr/api/v3/movie/lookup/tmdb?tmdbId=700001",
                "GET /sonarr/api/v3/series",
                "GET /sonarr/api/v3/series/11",
                "GET /sonarr/api/v3/series?tvdbId=350001",
                "GET /sonarr/api/v3/episode?seriesId=11",
                "GET /sonarr/api/v3/episodefile?seriesId=11",
                "GET /sonarr/api/v3/series/lookup?term=tvdb:350001",
            ],
            arr.Handler.Requests.Select(r => r.Line));
    }

    [Fact]
    public async Task Every_write_sends_the_method_path_and_body_of_today()
    {
        var arr = new ArrFixture();
        foreach (var path in new[] { "moviefile/201", "movie/21", "movie", "movie/editor", "command", "tag" })
            arr.Handler.On("/radarr/api/v3/" + path, "{}");
        foreach (var path in new[] { "episodefile/101", "series/11", "series", "series/editor", "episode/monitor", "seasonpass" })
            arr.Handler.On("/sonarr/api/v3/" + path, "{}");
        var body = new JsonObject { ["x"] = 1 };

        await arr.Api.DeleteMovieFileAsync(ArrFixture.Radarr, 201, Ct);
        await arr.Api.PutMovieResourceAsync(ArrFixture.Radarr, 21, body, Ct);
        await arr.Api.RemoveMovieAsync(ArrFixture.Radarr, 21, Ct);
        await arr.Api.AddMovieAsync(ArrFixture.Radarr, body, Ct);
        await arr.Api.EditMoviesAsync(ArrFixture.Radarr, body, Ct);
        await arr.Api.CommandAsync(ArrFixture.Radarr, body, Ct);
        await arr.Api.AddTagAsync(ArrFixture.Radarr, "snugshelf-a", Ct);
        await arr.Api.DeleteEpisodeFileAsync(ArrFixture.Sonarr, 101, Ct);
        await arr.Api.PutSeriesResourceAsync(ArrFixture.Sonarr, 11, body, Ct);
        await arr.Api.PutEpisodesMonitoredAsync(ArrFixture.Sonarr, [5, 3], false, Ct);
        await arr.Api.RemoveSeriesAsync(ArrFixture.Sonarr, 11, Ct);
        await arr.Api.AddSeriesAsync(ArrFixture.Sonarr, body, Ct);
        await arr.Api.EditSeriesAsync(ArrFixture.Sonarr, body, Ct);
        await arr.Api.SeasonPassAsync(ArrFixture.Sonarr, body, Ct);

        Assert.Equal(
            [
                ("DELETE /radarr/api/v3/moviefile/201", null),
                ("PUT /radarr/api/v3/movie/21?moveFiles=false", """{"x":1}"""),
                ("DELETE /radarr/api/v3/movie/21?deleteFiles=false&addImportExclusion=true", null),
                ("POST /radarr/api/v3/movie", """{"x":1}"""),
                ("PUT /radarr/api/v3/movie/editor", """{"x":1}"""),
                ("POST /radarr/api/v3/command", """{"x":1}"""),
                ("POST /radarr/api/v3/tag", """{"label":"snugshelf-a"}"""),
                ("DELETE /sonarr/api/v3/episodefile/101", null),
                ("PUT /sonarr/api/v3/series/11?moveFiles=false", """{"x":1}"""),
                ("PUT /sonarr/api/v3/episode/monitor", """{"episodeIds":[5,3],"monitored":false}"""),
                ("DELETE /sonarr/api/v3/series/11?deleteFiles=false&addImportListExclusion=true", null),
                ("POST /sonarr/api/v3/series", """{"x":1}"""),
                ("PUT /sonarr/api/v3/series/editor", """{"x":1}"""),
                ("POST /sonarr/api/v3/seasonpass", """{"x":1}"""),
            ],
            arr.Handler.Requests.Select(r => (r.Line, r.Body)));
    }

    [Fact]
    public async Task The_queue_filter_is_named_after_the_kind_with_ascending_ids()
    {
        var arr = new ArrFixture();
        const string page = """{"page":2,"pageSize":50,"totalRecords":51,"records":[{"movieId":7,"size":10,"sizeleft":4}]}""";
        arr.Handler.On("/radarr/api/v3/queue", page).On("/sonarr/api/v3/queue", page);

        var answer = await arr.Api.GetQueuePageAsync(ArrFixture.Radarr, 2, 50, [9, 7], Ct);
        await arr.Api.GetQueuePageAsync(ArrFixture.Sonarr, 1, 100, [3], Ct);
        await arr.Api.GetQueuePageAsync(ArrFixture.Sonarr, 1, 100, [], Ct);

        Assert.Equal(
            [
                "GET /radarr/api/v3/queue?page=2&pageSize=50&movieIds=7&movieIds=9",
                "GET /sonarr/api/v3/queue?page=1&pageSize=100&seriesIds=3",
                "GET /sonarr/api/v3/queue?page=1&pageSize=100",
            ],
            arr.Handler.Requests.Select(r => r.Line));
        var record = Assert.Single(answer.Records!);
        Assert.Equal((51, 7, 10d, 4d), (answer.TotalRecords, record.MovieId, record.Size, record.Sizeleft));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "arr.unauthorized", null, "The instance rejected the API key.")]
    [InlineData(HttpStatusCode.Forbidden, "arr.unauthorized", null, "The instance rejected the API key.")]
    [InlineData(HttpStatusCode.NotFound, "arr.bad_response", 404, "The instance answered 404 for GET api/v3/moviefile.")]
    [InlineData(HttpStatusCode.InternalServerError, "arr.bad_response", 500, "The instance answered 500 for GET api/v3/moviefile.")]
    public async Task A_status_outside_2xx_has_its_code_status_and_message(HttpStatusCode status, string code, int? httpStatus, string message)
    {
        var arr = new ArrFixture();
        arr.Handler.On("/radarr/api/v3/moviefile", "[]", status);

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMovieFilesAsync(ArrFixture.Radarr, 21, Ct));

        Assert.Equal((code, httpStatus, message), (failure.Code, failure.HttpStatus, failure.Message));
    }

    [Theory]
    [InlineData("""[{"errorMessage":"Root folder is missing"},{"errorMessage":"Profile is missing"}]""", " Root folder is missing; Profile is missing")]
    [InlineData("""{"message":"no"}""", """ {"message":"no"}""")]
    [InlineData("<html>", "")]
    [InlineData("[]", " []")]
    [InlineData("""[{"errorMessage":5}]""", "")]
    public async Task A_400_carries_the_validation_message(string body, string detail)
    {
        var arr = new ArrFixture();
        arr.Handler.On(Movies, body, HttpStatusCode.BadRequest);

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.AddMovieAsync(ArrFixture.Radarr, [], Ct));

        Assert.Equal((400, "The instance answered 400 for POST api/v3/movie." + detail), (failure.HttpStatus, failure.Message));
    }

    [Theory]
    [InlineData("<html>", "The instance sent an answer that is not *arr API v3 JSON.")]
    [InlineData("[]", "The instance sent an answer that is not *arr API v3 JSON.")]
    [InlineData("null", "The instance sent an empty answer.")]
    public async Task A_body_that_is_not_the_expected_json_is_a_bad_response(string body, string message)
    {
        var arr = new ArrFixture();
        arr.Handler.On("/radarr/api/v3/movie/21", body);

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMovieResourceAsync(ArrFixture.Radarr, 21, Ct));

        Assert.Equal(("arr.bad_response", null, message), (failure.Code, failure.HttpStatus, failure.Message));
    }

    [Fact]
    public async Task A_list_with_null_in_it_is_a_bad_response()
    {
        var arr = new ArrFixture();
        arr.Handler.On(Movies, """[{"id":21},null]""");

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct));

        Assert.Equal(("arr.bad_response", "The instance sent an answer that is not *arr API v3 JSON."), (failure.Code, failure.Message));
    }

    [Fact]
    public async Task An_unknown_charset_is_a_bad_response()
    {
        var arr = new ArrFixture();
        arr.Handler.On(Movies, () =>
        {
            var answer = new HttpResponseMessage { Content = new StringContent("[]") };
            answer.Content.Headers.ContentType = new("application/json") { CharSet = "no-such-charset" };
            return answer;
        });

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct));

        Assert.Equal("arr.bad_response", failure.Code);
    }

    [Fact]
    public async Task An_instance_that_never_answers_is_unreachable_after_exactly_100_seconds()
    {
        var arr = new ArrFixture(new SilentHandler());

        var call = arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(100) - TimeSpan.FromMilliseconds(1));
        Assert.False(call.IsCompleted);
        arr.Clock.Advance(TimeSpan.FromMilliseconds(1));

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => call);
        Assert.Equal(("arr.unreachable", "The instance did not answer in time."), (failure.Code, failure.Message));
    }

    [Fact]
    public async Task A_body_that_stalls_is_unreachable_when_the_100_seconds_end()
    {
        var arr = new ArrFixture();
        using var body = new BrokenBody(null);
        arr.Handler.On(Movies, () => body.Answer());

        var call = arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct);
        await body.Waiting.WaitAsync(Ct);
        Assert.False(call.IsCompleted);
        arr.Clock.Advance(TimeSpan.FromSeconds(100));

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => call);
        Assert.Equal(("arr.unreachable", "The instance did not answer in time."), (failure.Code, failure.Message));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_body_that_is_cut_is_unreachable(bool httpError)
    {
        var arr = new ArrFixture();
        using var body = new BrokenBody(httpError ? new HttpRequestException("cut") : new IOException("cut"));
        arr.Handler.On(Movies, () => body.Answer());

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMoviesAsync(ArrFixture.Radarr, Ct));

        Assert.Equal(("arr.unreachable", null, "The instance is not reachable: cut"), (failure.Code, failure.HttpStatus, failure.Message));
    }

    [Fact]
    public async Task A_delete_counts_as_done_with_its_status_whatever_happens_to_the_body()
    {
        var arr = new ArrFixture();
        using var body = new BrokenBody(null);
        arr.Handler.On("/radarr/api/v3/moviefile/201", () => body.Answer());

        await arr.Api.DeleteMovieFileAsync(ArrFixture.Radarr, 201, Ct);

        Assert.Equal(["DELETE /radarr/api/v3/moviefile/201"], arr.Handler.Requests.Select(r => r.Line));
        Assert.False(body.Waiting.IsCompleted);
    }

    [Fact]
    public async Task A_400_whose_body_stalls_stays_a_refusal_without_a_message()
    {
        var arr = new ArrFixture();
        using var body = new BrokenBody(null);
        arr.Handler.On(Movies, () => body.Answer(HttpStatusCode.BadRequest));

        var call = arr.Api.AddMovieAsync(ArrFixture.Radarr, [], Ct);
        await body.Waiting.WaitAsync(Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(100));

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => call);
        Assert.Equal((400, "The instance answered 400 for POST api/v3/movie."), (failure.HttpStatus, failure.Message));
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation_before_the_answer_and_inside_the_body()
    {
        using var caller = new CancellationTokenSource();
        var silent = new ArrFixture(new SilentHandler()).Api.GetMoviesAsync(ArrFixture.Radarr, caller.Token);
        var arr = new ArrFixture();
        using var body = new BrokenBody(null);
        arr.Handler.On(Movies, () => body.Answer());
        var reading = arr.Api.GetMoviesAsync(ArrFixture.Radarr, caller.Token);
        await body.Waiting.WaitAsync(Ct);

        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => silent);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task No_failure_carries_the_api_key_even_when_the_other_side_echoes_it()
    {
        const string echo = "X-Api-Key: " + ArrFixture.ApiKey;
        var refused = new ArrFixture();
        refused.Handler.On(Movies, $$"""[{"errorMessage":"{{echo}}"}]""", HttpStatusCode.BadRequest);
        var cut = new ArrFixture(new FailingHandler(new HttpRequestException(echo, new IOException(echo))));

        var first = await Assert.ThrowsAsync<ArrApiException>(() => refused.Api.GetMoviesAsync(ArrFixture.Radarr, Ct));
        var second = await Assert.ThrowsAsync<ArrApiException>(() => cut.Api.GetMoviesAsync(ArrFixture.Radarr, Ct));

        Assert.Equal("The instance answered 400 for GET api/v3/movie. X-Api-Key: ***", first.Message);
        Assert.Equal("The instance is not reachable: X-Api-Key: ***", second.Message);
        Assert.DoesNotContain(ArrFixture.ApiKey, first.ToString() + second, StringComparison.Ordinal);
        Assert.DoesNotContain(ArrFixture.ApiKey, ArrFixture.Radarr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("first\nsecond")]
    [InlineData("first\0second")]
    public async Task A_key_that_cannot_be_a_header_is_refused_without_a_request(string apiKey)
    {
        var arr = new ArrFixture();
        var broken = ArrFixture.Radarr with { ApiKey = apiKey };

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetMoviesAsync(broken, Ct));

        Assert.Equal("arr.unauthorized", failure.Code);
        Assert.DoesNotContain("second", failure.ToString(), StringComparison.Ordinal);
        Assert.Empty(arr.Handler.Requests);
    }

    [Fact]
    public async Task The_cause_of_an_outage_stays_for_the_log()
    {
        var cause = new HttpRequestException("Connection refused (arr.example.org:80)");
        var arr = new ArrFixture(new FailingHandler(cause));

        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Api.GetStatusAsync(ArrFixture.Sonarr, Ct));

        Assert.Equal("The instance is not reachable: Connection refused (arr.example.org:80)", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }
}
