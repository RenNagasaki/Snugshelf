using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>Files, deletes, unmonitor and entry removal of the managers, checked by their results and the requests they send.</summary>
public sealed class ArrMediaManagerTests
{
    private static readonly ArrServiceSettings Mapped = new() { PathMappings = [new PathMapping("/tv", "/srv/tv"), new PathMapping("/movies", "/srv/movies")] };

    private static readonly ArrServiceSettings Removing = new() { RemoveEntryAfterDelete = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceRecord Sonarr(ArrServiceSettings? settings = null) => ManagerFixture.Service("sonarr", settings: settings);

    private static ServiceRecord Radarr(ArrServiceSettings? settings = null) => ManagerFixture.Service("radarr", settings: settings);

    private static ManagerFixture Show41()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/episodefile?seriesId=41", """
                [{"id":411,"seriesId":41,"seasonNumber":1,"path":"/tv/s1e1.mkv","size":100},{"id":412,"seriesId":41,"seasonNumber":1,"path":"/tv/s1e2-3.mkv","size":200},
                 {"id":421,"seriesId":41,"seasonNumber":2,"path":"/tv/s2e9.mkv","size":300}]
                """)
            .On("one GET /api/v3/episode?seriesId=41", """
                [{"id":403,"seasonNumber":1,"episodeNumber":3,"episodeFileId":412},{"id":401,"seasonNumber":1,"episodeNumber":1,"episodeFileId":411},
                 {"id":402,"seasonNumber":1,"episodeNumber":2,"episodeFileId":412},{"id":404,"seasonNumber":2,"episodeNumber":1,"episodeFileId":0},
                 {"id":405,"seasonNumber":2,"episodeNumber":2,"episodeFileId":0}]
                """);
        return arr;
    }

    [Fact]
    public void A_changed_path_mapping_or_entry_removal_changes_ownership()
    {
        var manager = new ManagerFixture().Radarr;
        var before = new ArrServiceSettings { PathMappings = [new PathMapping("/movies", "/srv/movies")] };

        Assert.True(manager.IsOwnershipChange(before.Write(), (before with { PathMappings = [new PathMapping("/movies", "/srv/films")] }).Write()));
        Assert.True(manager.IsOwnershipChange(before.Write(), (before with { RemoveEntryAfterDelete = true }).Write()));
    }

    [Fact]
    public void Reordered_keys_with_equal_values_and_unknown_keys_are_no_ownership_change()
    {
        const string before = """{"pathMappings":[{"from":"/tv","to":"/srv/tv"}],"removeEntryAfterDelete":true}""";
        const string reordered = """{ "removeEntryAfterDelete" : true, "pathMappings" : [ { "to" : "/srv/tv", "from" : "/tv" } ], "note" : "x" }""";

        Assert.False(new ManagerFixture().Sonarr.IsOwnershipChange(before, reordered));
    }

    [Fact]
    public void Each_kind_names_its_content_kind_and_the_four_unmonitor_actions()
    {
        var arr = new ManagerFixture();

        Assert.Equal(["movie"], arr.Radarr.ContentKinds);
        Assert.Equal(["series"], arr.Sonarr.ContentKinds);
        Assert.Equal(
            [new("unmonitor-movie", "Movie"), new("unmonitor-episode", "Episode"), new("unmonitor-season", "Season"), new("unmonitor-series", "Series")],
            arr.Sonarr.ActionKinds);
        Assert.Equal(arr.Sonarr.ActionKinds, arr.Radarr.ActionKinds);
    }

    [Fact]
    public void The_addon_registers_sonarr_then_radarr_as_singletons_with_everything_they_need()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, ClientRegistrationTests.RecordingBuilder>();
        var recorder = (ClientRegistrationTests.RecordingBuilder)(object)builder;

        ClientRegistration.Register(builder);
        ManagerRegistration.Register(builder);

        Assert.Equal([("AddMediaManager", typeof(SonarrMediaManager), "sonarr"), ("AddMediaManager", typeof(RadarrMediaManager), "radarr")],
            recorder.Calls.Select(c => (c.Method, c.Type!, (string)c.Arguments[0]!)));
        Type[] kept = [typeof(SonarrMediaManager), typeof(RadarrMediaManager), typeof(ArrOwnershipService), typeof(ArrDateAdded), typeof(ArrServiceOpener)];
        Assert.All(kept, type => Assert.Equal(ServiceLifetime.Singleton, recorder.Services.Single(d => d.ServiceType == type).Lifetime));
        var needed = kept.SelectMany(type => type.GetConstructors().Single().GetParameters()).Select(p => p.ParameterType)
            .Where(type => !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>)));
        Assert.Equal([typeof(IAddonServices)], needed.Except(recorder.Services.Select(d => d.ServiceType)));
    }

    [Fact]
    public async Task A_content_kind_the_manager_does_not_serve_is_refused()
    {
        var arr = new ManagerFixture();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => arr.Radarr.LoadSnapshotAsync([], "series", Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => arr.Radarr.GetCoverageAsync([], "series", [], Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => arr.Sonarr.GetDateAddedAsync([], "movie", [], Ct));
    }

    [Fact]
    public async Task A_file_key_is_deleted_as_its_arr_file_id_and_a_non_numeric_key_is_not_found()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one DELETE /api/v3/moviefile/311").On("one DELETE /api/v3/episodefile/412");

        var movie = await arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);
        var episode = await arr.Sonarr.DeleteFileAsync(Sonarr(), "41", "412", Ct);
        var invalid = await arr.Sonarr.DeleteFileAsync(Sonarr(), "41", "x", Ct);

        Assert.Equal((ManagerCallStatus.Ok, true), (movie.Status, movie.Value));
        Assert.Equal((ManagerCallStatus.Ok, true), (episode.Status, episode.Value));
        Assert.Equal((ManagerCallStatus.EntryNotFound, "arr.entry_not_found"), (invalid.Status, invalid.Code));
        Assert.Equal(["one DELETE /api/v3/moviefile/311", "one DELETE /api/v3/episodefile/412"], arr.Arr.Requests);
    }

    [Theory]
    [InlineData(404, "EntryNotFound", "arr.entry_not_found")]
    [InlineData(401, "Unavailable", "arr.unauthorized")]
    [InlineData(500, "Unavailable", "arr.bad_response")]
    public async Task A_refused_delete_carries_the_code_of_its_reason(int status, string expected, string code)
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one DELETE /api/v3/moviefile/311", status: (HttpStatusCode)status);

        var result = await arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);

        Assert.Equal((Enum.Parse<ManagerCallStatus>(expected), code), (result.Status, result.Code));
    }

    [Fact]
    public async Task A_delete_that_takes_sixty_seconds_is_done()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one DELETE /api/v3/moviefile/311", delay: TimeSpan.FromSeconds(60));

        var delete = arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);
        await arr.AdvanceAsync(1, TimeSpan.FromSeconds(60));

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await delete);
        Assert.Single(arr.Arr.Requests);
    }

    [Fact]
    public async Task A_delete_without_an_answer_is_unavailable_and_a_cancelled_one_stays_a_cancellation()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one DELETE /api/v3/moviefile/311", delay: TimedArr.Never);
        using var host = new CancellationTokenSource();

        var silent = arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);
        await arr.AdvanceAsync(1, ArrApi.CallLimit);
        Assert.Equal(ManagerCallResult<bool>.Unavailable("arr.unreachable"), await silent);
        var cancelled = arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", host.Token);
        await arr.Arr.WaitForPendingAsync(1);
        await host.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
    }

    [Fact]
    public async Task A_deleted_service_an_unreadable_key_and_a_service_of_the_other_kind_are_unavailable_without_a_request()
    {
        var arr = new ManagerFixture();

        var kind = await arr.Radarr.DeleteFileAsync(Sonarr(), "31", "311", Ct);
        arr.Services.Keys[ManagerFixture.IdOf("one")] = null;
        var key = await arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);
        arr.Services.Deleted.Add(ManagerFixture.IdOf("one"));
        var deleted = await arr.Radarr.DeleteFileAsync(Radarr(), "31", "311", Ct);

        Assert.Equal(ManagerCallResult<bool>.Unavailable("arr.kind_mismatch"), kind);
        Assert.Equal(ManagerCallResult<bool>.Unavailable("arr.api_key_unreadable"), key);
        Assert.Equal(ManagerCallResult<bool>.Unavailable("arr.not_found"), deleted);
        Assert.Empty(arr.Arr.Requests);
    }

    [Fact]
    public void The_unmonitor_level_follows_the_scope_and_the_kind()
    {
        Assert.Equal(ArrUnmonitorKind.Movie, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Entry));
        Assert.Equal(ArrUnmonitorKind.Series, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Entry));
        Assert.Equal(ArrUnmonitorKind.Season, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Season(1)));
        Assert.Equal(ArrUnmonitorKind.Episode, ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Sonarr, ManagerScope.Episode(1, 2)));
        Assert.Null(ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Season(1)));
        Assert.Null(ArrMediaManagerEntries.UnmonitorKindOf(ArrKind.Radarr, ManagerScope.Episode(1, 2)));
    }

    [Fact]
    public async Task A_movie_entry_lists_its_files_with_the_movie_unmonitor()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/moviefile?movieId=31", """[{"id":311,"movieId":31,"path":"/movies/a.mkv","size":1234},{"id":312,"movieId":31,"path":"x/b.mkv","size":5}]""");

        var result = await arr.Radarr.GetEntryFilesAsync(Radarr(Mapped), "31", ManagerScope.Entry, Ct);

        Assert.Equal([new ManagerFile("311", "/srv/movies/a.mkv", 1234, null), new ManagerFile("312", null, 5, null)], result.Value!.Files);
        Assert.Equal(new ManagerPendingAction("unmonitor-movie", """{"movieId":31}"""), result.Value.PendingAction);
        Assert.Equal(["one GET /api/v3/moviefile?movieId=31"], arr.Arr.Requests);
    }

    [Fact]
    public async Task A_series_entry_lists_every_file_without_reading_episodes()
    {
        var arr = Show41();

        var result = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "41", ManagerScope.Entry, Ct);

        Assert.Equal(["411", "412", "421"], result.Value!.Files.Select(f => f.FileKey));
        Assert.Equal(new ManagerPendingAction("unmonitor-series", """{"seriesId":41}"""), result.Value.PendingAction);
        Assert.Equal(["one GET /api/v3/episodefile?seriesId=41"], arr.Arr.Requests);
    }

    [Fact]
    public async Task A_season_keeps_its_files_and_unmonitors_its_episodes_and_flag()
    {
        var arr = Show41();

        var result = await arr.Sonarr.GetEntryFilesAsync(Sonarr(Mapped), "41", ManagerScope.Season(1), Ct);

        Assert.Equal([new ManagerFile("411", "/srv/tv/s1e1.mkv", 100, 1), new ManagerFile("412", "/srv/tv/s1e2-3.mkv", 200, 1)], result.Value!.Files);
        Assert.Equal(new ManagerPendingAction("unmonitor-season", """{"seriesId":41,"seasonNumber":1,"episodeIds":[401,402,403]}"""), result.Value.PendingAction);
        Assert.Equal(1, arr.Services.KeyReads);
    }

    [Fact]
    public async Task An_episode_in_a_multi_episode_file_unmonitors_every_episode_of_that_file()
    {
        var result = await Show41().Sonarr.GetEntryFilesAsync(Sonarr(), "41", ManagerScope.Episode(1, 2), Ct);

        Assert.Equal(["412"], result.Value!.Files.Select(f => f.FileKey));
        Assert.Equal(new ManagerPendingAction("unmonitor-episode", """{"seriesId":41,"episodeIds":[402,403]}"""), result.Value.PendingAction);
    }

    [Fact]
    public async Task An_episode_without_a_file_shares_no_file_with_another_one_without()
    {
        var result = await Show41().Sonarr.GetEntryFilesAsync(Sonarr(), "41", ManagerScope.Episode(2, 1), Ct);

        Assert.Empty(result.Value!.Files);
        Assert.Equal(new ManagerPendingAction("unmonitor-episode", """{"seriesId":41,"episodeIds":[404]}"""), result.Value.PendingAction);
    }

    [Fact]
    public async Task An_unknown_episode_a_scope_that_does_not_fit_or_a_gone_series_is_not_found_and_an_outage_unavailable()
    {
        var arr = Show41();

        var episode = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "41", ManagerScope.Episode(3, 1), Ct);
        var scope = await arr.Radarr.GetEntryFilesAsync(Radarr(), "31", ManagerScope.Season(1), Ct);
        var gone = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "99", ManagerScope.Season(1), Ct);
        arr.Arr.On("one GET /api/v3/episode?seriesId=41", status: HttpStatusCode.Unauthorized);
        var down = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "41", ManagerScope.Season(1), Ct);

        Assert.All([episode, scope, gone], r => Assert.Equal((ManagerCallStatus.EntryNotFound, "arr.entry_not_found"), (r.Status, r.Code)));
        Assert.Equal((ManagerCallStatus.Unavailable, "arr.unauthorized"), (down.Status, down.Code));
    }

    private static JsonObject Resource(string file, int id) =>
        JsonNode.Parse(ArrFixture.Answer("cleanup/" + file))!.AsArray().Single(e => (int)e!["id"]! == id)!.DeepClone().AsObject();

    [Fact]
    public async Task A_movie_unmonitor_puts_the_whole_resource_back_with_only_the_flag_changed()
    {
        var arr = new ManagerFixture();
        var movie = Resource("radarr-movie.json", 31);
        arr.Arr.On("one GET /api/v3/movie/31", movie.ToJsonString()).On("one PUT /api/v3/movie/31?moveFiles=false", status: HttpStatusCode.Accepted);

        var result = await arr.Radarr.RunActionAsync(Radarr(), "unmonitor-movie", """{"movieId":31}""", Ct);

        Assert.Equal(ManagerCallResult<bool>.Ok(true), result);
        movie["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(movie, JsonNode.Parse(arr.Arr.BodyOf("one PUT /api/v3/movie/31?moveFiles=false")!)));
    }

    [Fact]
    public async Task A_series_unmonitor_changes_only_the_flag_and_keeps_every_season()
    {
        var arr = new ManagerFixture();
        var series = Resource("sonarr-series.json", 41);
        arr.Arr.On("one GET /api/v3/series/41", series.ToJsonString()).On("one PUT /api/v3/series/41?moveFiles=false");

        var result = await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-series", """{"seriesId":41}""", Ct);

        Assert.Equal(ManagerCallResult<bool>.Ok(true), result);
        series["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(series, JsonNode.Parse(arr.Arr.BodyOf("one PUT /api/v3/series/41?moveFiles=false")!)));
    }

    [Fact]
    public async Task A_season_unmonitor_sets_its_episodes_then_the_season_flag()
    {
        var arr = new ManagerFixture();
        var series = Resource("sonarr-series.json", 41);
        arr.Arr.On("one PUT /api/v3/episode/monitor").On("one GET /api/v3/series/41", series.ToJsonString()).On("one PUT /api/v3/series/41?moveFiles=false");

        var result = await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-season", """{"seriesId":41,"seasonNumber":2,"episodeIds":[4201,4202]}""", Ct);

        Assert.Equal(ManagerCallResult<bool>.Ok(true), result);
        Assert.Equal(["one PUT /api/v3/episode/monitor", "one GET /api/v3/series/41", "one PUT /api/v3/series/41?moveFiles=false"], arr.Arr.Requests);
        Assert.Equal("""{"episodeIds":[4201,4202],"monitored":false}""", arr.Arr.BodyOf("one PUT /api/v3/episode/monitor"));
        series["seasons"]![1]!["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(series, JsonNode.Parse(arr.Arr.BodyOf("one PUT /api/v3/series/41?moveFiles=false")!)));
    }

    // Rows of ExternalPendingAction hold exactly these texts, and a server rolled back reads what the addon wrote.
    private const string StoredMovie = """{"movieId":42}""";
    private const string StoredEpisode = """{"seriesId":7,"episodeIds":[70,71]}""";
    private const string StoredSeason = """{"seriesId":7,"seasonNumber":2,"episodeIds":[72]}""";
    private const string StoredSeries = """{"seriesId":8}""";

    [Fact]
    public async Task Stored_payloads_run_as_their_requests()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/movie/42", """{"id":42,"monitored":true}""").On("one PUT /api/v3/movie/42?moveFiles=false")
            .On("one PUT /api/v3/episode/monitor")
            .On("one GET /api/v3/series/7", """{"id":7,"monitored":true,"seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":true}]}""")
            .On("one PUT /api/v3/series/7?moveFiles=false")
            .On("one GET /api/v3/series/8", """{"id":8,"monitored":true}""").On("one PUT /api/v3/series/8?moveFiles=false");

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await arr.Radarr.RunActionAsync(Radarr(), "unmonitor-movie", StoredMovie, Ct));
        Assert.Equal(["one GET /api/v3/movie/42", "one PUT /api/v3/movie/42?moveFiles=false"], arr.Arr.Requests);
        Assert.Equal("""{"id":42,"monitored":false}""", arr.Arr.BodyOf("one PUT /api/v3/movie/42?moveFiles=false"));

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-episode", StoredEpisode, Ct));
        Assert.Equal(["one PUT /api/v3/episode/monitor"], arr.Arr.Requests.Skip(2));
        Assert.Equal("""{"episodeIds":[70,71],"monitored":false}""", arr.Arr.BodyOf("one PUT /api/v3/episode/monitor"));

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-season", StoredSeason, Ct));
        Assert.Equal(["one PUT /api/v3/episode/monitor", "one GET /api/v3/series/7", "one PUT /api/v3/series/7?moveFiles=false"], arr.Arr.Requests.Skip(3));
        Assert.Equal("""{"episodeIds":[72],"monitored":false}""", arr.Arr.LastBodyOf("one PUT /api/v3/episode/monitor"));
        Assert.Equal("""{"id":7,"monitored":true,"seasons":[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false}]}""",
            arr.Arr.BodyOf("one PUT /api/v3/series/7?moveFiles=false"));

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-series", StoredSeries, Ct));
        Assert.Equal(["one GET /api/v3/series/8", "one PUT /api/v3/series/8?moveFiles=false"], arr.Arr.Requests.Skip(6));
        Assert.Equal("""{"id":8,"monitored":false}""", arr.Arr.BodyOf("one PUT /api/v3/series/8?moveFiles=false"));
    }

    [Fact]
    public async Task Payloads_are_written_in_the_stored_form()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/moviefile?movieId=42", "[]").On("one GET /api/v3/episodefile?seriesId=8", "[]")
            .On("one GET /api/v3/episodefile?seriesId=7", """[{"id":1,"seriesId":7,"seasonNumber":1,"path":"/tv/1.mkv","size":1}]""")
            .On("one GET /api/v3/episode?seriesId=7", """
                [{"id":70,"seasonNumber":1,"episodeNumber":1,"episodeFileId":1},{"id":71,"seasonNumber":1,"episodeNumber":2,"episodeFileId":1},
                 {"id":72,"seasonNumber":2,"episodeNumber":1,"episodeFileId":0}]
                """);

        var movie = await arr.Radarr.GetEntryFilesAsync(Radarr(), "42", ManagerScope.Entry, Ct);
        var episode = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "7", ManagerScope.Episode(1, 1), Ct);
        var season = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "7", ManagerScope.Season(2), Ct);
        var series = await arr.Sonarr.GetEntryFilesAsync(Sonarr(), "8", ManagerScope.Entry, Ct);

        Assert.Equal(
            [new("unmonitor-movie", StoredMovie), new("unmonitor-episode", StoredEpisode), new("unmonitor-season", StoredSeason), new("unmonitor-series", StoredSeries)],
            new[] { movie, episode, season, series }.Select(r => r.Value!.PendingAction));
    }

    [Fact]
    public async Task An_empty_episode_list_sends_nothing()
    {
        var arr = new ManagerFixture();

        Assert.Equal(ManagerCallResult<bool>.Ok(true), await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-episode", """{"seriesId":41,"episodeIds":[]}""", Ct));

        Assert.Empty(arr.Arr.Requests);
    }

    [Fact]
    public async Task An_unknown_season_is_not_found_without_a_put_and_its_duty_done()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/series/41", Resource("sonarr-series.json", 41).ToJsonString());
        using var scope = new ArrFixture().Budget.Start(ArrCallKind.Work, Ct);
        var calls = new ArrServiceCalls(new ArrFixture(arr.Arr).Api, new ArrOpenedService(ArrConnections.Connect(Sonarr(), "k"), null), scope);

        var call = await calls.UnmonitorSeasonAsync(41, 9);
        var duty = await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-season", """{"seriesId":41,"seasonNumber":9}""", Ct);

        Assert.Equal((false, "arr.entry_not_found"), (call.IsOk, call.Code));
        Assert.Equal(ManagerCallResult<bool>.Ok(true), duty);
        Assert.Equal(["one GET /api/v3/series/41", "one GET /api/v3/series/41"], arr.Arr.Requests);
    }

    [Fact]
    public async Task An_unmonitor_of_an_entry_arr_no_longer_knows_is_done_and_one_that_fails_stays_open()
    {
        var arr = new ManagerFixture();

        var gone = await arr.Radarr.RunActionAsync(Radarr(), "unmonitor-movie", """{"movieId":31}""", Ct);
        arr.Arr.On("one PUT /api/v3/episode/monitor", status: HttpStatusCode.InternalServerError);
        var failed = await arr.Sonarr.RunActionAsync(Sonarr(), "unmonitor-season", """{"seriesId":41,"seasonNumber":1,"episodeIds":[401]}""", Ct);

        Assert.Equal(ManagerCallResult<bool>.Ok(true), gone);
        Assert.Equal(ManagerCallResult<bool>.Unavailable("arr.bad_response"), failed);
        Assert.Equal(["one GET /api/v3/movie/31", "one PUT /api/v3/episode/monitor"], arr.Arr.Requests);
    }

    [Theory]
    [InlineData("unmonitor-trailer", """{"movieId":31}""")]
    [InlineData("unmonitor-movie", "not json")]
    [InlineData("unmonitor-movie", """{"seriesId":41}""")]
    [InlineData("unmonitor-season", """{"seriesId":41}""")]
    public async Task An_unknown_action_or_unusable_ids_fail_as_a_mismatch_without_a_call(string actionKind, string payload)
    {
        var arr = new ManagerFixture();

        var result = await arr.Radarr.RunActionAsync(Radarr(), actionKind, payload, Ct);

        Assert.Equal(ManagerCallResult<bool>.Unavailable("cleanup.arr_mismatch"), result);
        Assert.Empty(arr.Arr.Requests);
    }

    [Fact]
    public async Task Without_RemoveEntryAfterDelete_the_entry_is_kept_without_a_call()
    {
        var arr = new ManagerFixture();

        Assert.Equal(ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept), await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(), "31", Ct));

        Assert.Empty(arr.Arr.Requests);
    }

    [Fact]
    public async Task An_entry_with_files_left_is_kept_and_one_without_is_removed_without_deleting_files()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/movie/31", """{"id":31}""").On("one GET /api/v3/moviefile?movieId=31", """[{"id":311,"path":"/m/a.mkv","size":1}]""")
            .On("one GET /api/v3/movie/32", """{"id":32}""").On("one GET /api/v3/moviefile?movieId=32", "[]")
            .On("one DELETE /api/v3/movie/32?deleteFiles=false&addImportExclusion=true")
            .On("one GET /api/v3/series/41", """{"id":41}""").On("one GET /api/v3/episodefile?seriesId=41", "[]")
            .On("one DELETE /api/v3/series/41?deleteFiles=false&addImportListExclusion=true");

        var kept = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "31", Ct);
        var movie = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "32", Ct);
        var series = await arr.Sonarr.RemoveEntryAfterDeleteAsync(Sonarr(Removing), "41", Ct);

        Assert.Equal((ManagerEntryRemoval.Kept, ManagerEntryRemoval.Removed, ManagerEntryRemoval.Removed), (kept.Value, movie.Value, series.Value));
        Assert.Equal(
            [
                "one GET /api/v3/movie/31", "one GET /api/v3/moviefile?movieId=31",
                "one GET /api/v3/movie/32", "one GET /api/v3/moviefile?movieId=32", "one DELETE /api/v3/movie/32?deleteFiles=false&addImportExclusion=true",
                "one GET /api/v3/series/41", "one GET /api/v3/episodefile?seriesId=41",
                "one DELETE /api/v3/series/41?deleteFiles=false&addImportListExclusion=true",
            ], arr.Arr.Requests);
    }

    [Fact]
    public async Task A_removal_answered_with_404_counts_as_removed_and_an_entry_already_gone_is_kept()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/movie/31", """{"id":31}""").On("one GET /api/v3/moviefile?movieId=31", "[]")
            .On("one GET /api/v3/series/41", """{"id":41}""").On("one GET /api/v3/episodefile?seriesId=41", "[]");

        var movie = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "31", Ct);
        var series = await arr.Sonarr.RemoveEntryAfterDeleteAsync(Sonarr(Removing), "41", Ct);
        var gone = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "99", Ct);

        Assert.Equal((ManagerEntryRemoval.Removed, ManagerEntryRemoval.Removed, ManagerEntryRemoval.Kept), (movie.Value, series.Value, gone.Value));
        Assert.Equal("one GET /api/v3/movie/99", arr.Arr.Requests[^1]);
    }

    [Fact]
    public async Task A_removal_whose_check_fails_is_unavailable_and_removes_nothing()
    {
        var arr = new ManagerFixture();
        arr.Arr.On("one GET /api/v3/movie/31", status: HttpStatusCode.Unauthorized)
            .On("one GET /api/v3/movie/32", """{"id":32}""").On("one GET /api/v3/moviefile?movieId=32", status: HttpStatusCode.InternalServerError);

        var entry = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "31", Ct);
        var files = await arr.Radarr.RemoveEntryAfterDeleteAsync(Radarr(Removing), "32", Ct);

        Assert.Equal((ManagerCallStatus.Unavailable, "arr.unauthorized"), (entry.Status, entry.Code));
        Assert.Equal((ManagerCallStatus.Unavailable, "arr.bad_response"), (files.Status, files.Code));
        Assert.DoesNotContain(arr.Arr.Requests, r => r.Contains("DELETE", StringComparison.Ordinal));
    }
}
