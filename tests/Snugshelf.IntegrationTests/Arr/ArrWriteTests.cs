using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Schreibende <see cref="IArrClient"/>-Methoden (<c>m4-arr-delete</c>, Review N-3, N-8) gegen <c>tests/fixtures/arr/cleanup</c>:
/// Pfade und Queries wie in der <c>openapi.json</c>, PUT-Bodies = gelesenes Objekt mit nur geändertem <c>monitored</c>, nie
/// <c>moveFiles=true</c> oder <c>deleteFiles=true</c>, Status wie bei den lesenden Methoden.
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
        var client = h.Host.Host.Services.GetRequiredService<IArrClient>();

        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.DeleteMovieFileAsync(h.RadarrId, 311, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.DeleteEpisodeFileAsync(h.SonarrId, 421, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.SetMovieMonitoredAsync(h.RadarrId, 31, false, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.SetEpisodesMonitoredAsync(h.SonarrId, [4101, 4102], false, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.SetSeasonMonitoredAsync(h.SonarrId, 41, 2, false, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.RemoveMovieAsync(h.RadarrId, 32, Ct));
        Assert.Equal(ArrCallResult<bool>.Ok(true), await client.RemoveSeriesAsync(h.SonarrId, 41, Ct));

        Assert.Equal(
        [
            "radarr DELETE /api/v3/moviefile/311", "sonarr DELETE /api/v3/episodefile/421", "radarr GET /api/v3/movie/31",
            "radarr PUT /api/v3/movie/31?moveFiles=false", "sonarr PUT /api/v3/episode/monitor", "sonarr GET /api/v3/series/41",
            "sonarr PUT /api/v3/series/41?moveFiles=false", "radarr DELETE /api/v3/movie/32?deleteFiles=false&addImportExclusion=true",
            "sonarr DELETE /api/v3/series/41?deleteFiles=false&addImportListExclusion=true",
        ], h.Arr.Log.Select(r => r.ToString()));
        // Unbekannte Felder (collection, statistics, ratings) bleiben, nur monitored ändert sich.
        var movie = FixtureEntry("radarr-movie.json", 31);
        movie["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(movie, Body(h, "/api/v3/movie/31")));
        Assert.Equal("""{"episodeIds":[4101,4102],"monitored":false}""", Body(h, "/api/v3/episode/monitor").ToJsonString());
        var series = FixtureEntry("sonarr-series.json", 41);
        series["seasons"]![1]!["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(series, Body(h, "/api/v3/series/41")));
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Fact]
    public async Task Series_monitored_changes_only_the_flag_and_keeps_all_seasons()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var client = h.Host.Host.Services.GetRequiredService<IArrClient>();

        Assert.True((await client.SetSeriesMonitoredAsync(h.SonarrId, 41, false, Ct)).IsOk);

        var expected = FixtureEntry("sonarr-series.json", 41);
        expected["monitored"] = false;
        Assert.True(JsonNode.DeepEquals(expected, Body(h, "/api/v3/series/41")));
    }

    [Fact]
    public async Task Unknown_entries_files_and_seasons_are_entry_not_found_without_a_put()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var client = h.Host.Host.Services.GetRequiredService<IArrClient>();

        var notFound = ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrErrors.EntryNotFound);
        Assert.Equal(notFound, await client.DeleteMovieFileAsync(h.RadarrId, 999, Ct));
        Assert.Equal(notFound, await client.DeleteEpisodeFileAsync(h.SonarrId, 999, Ct));
        Assert.Equal(notFound, await client.SetMovieMonitoredAsync(h.RadarrId, 99, false, Ct));
        Assert.Equal(notFound, await client.SetSeasonMonitoredAsync(h.SonarrId, 41, 9, false, Ct));
        Assert.Equal(notFound, await client.SetSeriesMonitoredAsync(h.SonarrId, 99, false, Ct));
        Assert.Equal(notFound, await client.RemoveMovieAsync(h.RadarrId, 99, Ct));

        Assert.DoesNotContain(h.Arr.Log, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task Failures_of_the_instance_map_to_the_same_statuses_as_reads()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var client = h.Host.Host.Services.GetRequiredService<IArrClient>();

        // Falsche Art und unbekannte Instanz ohne jede Anfrage.
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, ArrErrors.KindMismatch), await client.DeleteMovieFileAsync(h.SonarrId, 311, Ct));
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, ArrErrors.KindMismatch), await client.RemoveSeriesAsync(h.RadarrId, 41, Ct));
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.NotFound, ArrErrors.NotFound),
            await client.SetEpisodesMonitoredAsync(Guid.CreateVersion7(), [4101], false, Ct));
        Assert.Empty(h.Arr.Log);

        h.Scenario.Intercept = r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.Unauthorized, ArrErrors.Unauthorized), await client.SetMovieMonitoredAsync(h.RadarrId, 31, false, Ct));
        h.Scenario.Intercept = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, ArrErrors.BadResponse), await client.DeleteEpisodeFileAsync(h.SonarrId, 411, Ct));
        h.Scenario.Intercept = null;
        h.Arr.Down = true;
        Assert.Equal(ArrCallResult<bool>.Fail(ArrCallStatus.Unreachable, ArrErrors.Unreachable), await client.RemoveMovieAsync(h.RadarrId, 31, Ct));

        // Nichts davon hat etwas gelöscht.
        Assert.Equal(3, h.Scenario.MovieFiles.Count);
        Assert.Equal(3, h.Scenario.EpisodeFiles.Count);
        Assert.Equal(2, h.Scenario.Movies.Count);
    }

    [Fact]
    public async Task An_empty_episode_list_sends_nothing()
    {
        await using var h = await ArrDeleteHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var client = h.Host.Host.Services.GetRequiredService<IArrClient>();

        Assert.True((await client.SetEpisodesMonitoredAsync(h.SonarrId, [], false, Ct)).IsOk);

        Assert.Empty(h.Arr.Log);
    }
}
