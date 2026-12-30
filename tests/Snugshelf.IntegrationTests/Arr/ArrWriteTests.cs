using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// The writing calls of the *arr media managers against <c>tests/fixtures/arr/cleanup</c>: paths and queries as in the
/// <c>openapi.json</c>, PUT bodies are the read resource with only <c>monitored</c> changed, never <c>moveFiles=true</c>
/// or <c>deleteFiles=true</c>, and the codes of a failing instance.
/// </summary>
public sealed class ArrWriteTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject FixtureEntry(string file, int id) =>
        FakeArrScenario.Fixture(file).AsArray().Single(e => (int)e!["id"]! == id)!.DeepClone().AsObject();

    private static JsonNode Body(ArrDeleteHost h, string path) => JsonNode.Parse(h.Arr.Log.Single(r => r.Method == HttpMethod.Put && r.Path == path).Body!)!;

    [Fact]
    public async Task Writes_use_the_spec_paths_and_put_the_whole_resource_back()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var services = h.Host.Host.Services;
        var (radarr, sonarr) = (await services.ArrServiceAsync(h.RadarrId), await services.ArrServiceAsync(h.SonarrId));
        var (movies, series) = (services.ArrManager(ArrApp.Radarr), services.ArrManager(ArrApp.Sonarr));
        var done = ManagerCallResult<bool>.Ok(true);

        Assert.Equal(done, await movies.DeleteFileAsync(radarr, "31", "311", Ct));
        Assert.Equal(done, await series.DeleteFileAsync(sonarr, "41", "421", Ct));
        Assert.Equal(done, await movies.RunActionAsync(radarr, ArrRows.UnmonitorMovie, """{"movieId":31}""", Ct));
        Assert.Equal(done, await series.RunActionAsync(sonarr, ArrRows.UnmonitorEpisode, """{"seriesId":41,"episodeIds":[4101,4102]}""", Ct));
        Assert.Equal(
        [
            "radarr DELETE /api/v3/moviefile/311", "sonarr DELETE /api/v3/episodefile/421", "radarr GET /api/v3/movie/31",
            "radarr PUT /api/v3/movie/31?moveFiles=false", "sonarr PUT /api/v3/episode/monitor",
        ], h.Arr.Log.Select(r => r.ToString()));
        Assert.Equal("""{"episodeIds":[4101,4102],"monitored":false}""", Body(h, "/api/v3/episode/monitor").ToJsonString());
        // Unknown fields (collection, statistics, ratings) stay, only monitored changes.
        var movie = FixtureEntry("radarr-movie.json", 31);
        movie["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(movie, Body(h, "/api/v3/movie/31")));

        h.Arr.Log.Clear();
        Assert.Equal(done, await series.RunActionAsync(sonarr, ArrRows.UnmonitorSeason, """{"seriesId":41,"seasonNumber":2,"episodeIds":[4201,4202]}""", Ct));
        Assert.Equal(["sonarr PUT /api/v3/episode/monitor", "sonarr GET /api/v3/series/41", "sonarr PUT /api/v3/series/41?moveFiles=false"],
            h.Arr.Log.Select(r => r.ToString()));
        var show = FixtureEntry("sonarr-series.json", 41);
        show["seasons"]![1]!["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(show, Body(h, "/api/v3/series/41")));
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Fact]
    public async Task Unmonitoring_a_series_changes_only_the_flag_and_keeps_all_seasons()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var services = h.Host.Host.Services;

        Assert.True((await services.ArrManager(ArrApp.Sonarr).RunActionAsync(await services.ArrServiceAsync(h.SonarrId), ArrRows.UnmonitorSeries, """{"seriesId":41}""", Ct)).IsOk);

        var expected = FixtureEntry("sonarr-series.json", 41);
        expected["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(expected, Body(h, "/api/v3/series/41")));
    }

    [Fact]
    public async Task Unknown_files_are_entry_not_found_and_unknown_entries_count_as_unmonitored_without_a_put()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var services = h.Host.Host.Services;
        var (radarr, sonarr) = (await services.ArrServiceAsync(h.RadarrId), await services.ArrServiceAsync(h.SonarrId));
        var (movies, series) = (services.ArrManager(ArrApp.Radarr), services.ArrManager(ArrApp.Sonarr));

        var notFound = ManagerCallResult<bool>.EntryNotFound(ArrCodes.EntryNotFound);
        Assert.Equal(notFound, await movies.DeleteFileAsync(radarr, "31", "999", Ct));
        Assert.Equal(notFound, await series.DeleteFileAsync(sonarr, "41", "999", Ct));
        Assert.Equal(ManagerCallResult<bool>.Ok(true), await movies.RunActionAsync(radarr, ArrRows.UnmonitorMovie, """{"movieId":99}""", Ct));
        Assert.Equal(ManagerCallResult<bool>.Ok(true), await series.RunActionAsync(sonarr, ArrRows.UnmonitorSeries, """{"seriesId":99}""", Ct));

        Assert.DoesNotContain(h.Arr.Log, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task Failures_of_the_instance_answer_as_unavailable_with_their_code_and_delete_nothing()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var services = h.Host.Host.Services;
        var (radarr, sonarr) = (await services.ArrServiceAsync(h.RadarrId), await services.ArrServiceAsync(h.SonarrId));
        var (movies, series) = (services.ArrManager(ArrApp.Radarr), services.ArrManager(ArrApp.Sonarr));

        h.Scenario.Intercept = r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;
        Assert.Equal(ManagerCallResult<bool>.Unavailable(ArrCodes.Unauthorized), await movies.RunActionAsync(radarr, ArrRows.UnmonitorMovie, """{"movieId":31}""", Ct));
        h.Scenario.Intercept = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Equal(ManagerCallResult<bool>.Unavailable(ArrCodes.BadResponse), await series.DeleteFileAsync(sonarr, "41", "411", Ct));
        h.Scenario.Intercept = null;
        h.Arr.Down = true;
        Assert.Equal(ManagerCallResult<bool>.Unavailable(ArrCodes.Unreachable), await movies.DeleteFileAsync(radarr, "31", "311", Ct));

        Assert.Equal(3, h.Scenario.MovieFiles.Count);
        Assert.Equal(3, h.Scenario.EpisodeFiles.Count);
        Assert.Equal(2, h.Scenario.Movies.Count);
    }
}
