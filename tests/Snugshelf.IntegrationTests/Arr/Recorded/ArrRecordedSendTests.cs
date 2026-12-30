using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr.Recorded;

/// <summary>
/// The recorded request sequences (<see cref="ArrRecording"/>) of every kind of send: new and existing title, anime, the
/// 4K upgrade on a shared instance and the user tag, for Radarr and Sonarr.
/// </summary>
public sealed class ArrRecordedSendTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid UserId = Guid.Parse("01938a2b-0000-7000-8000-00000000c0de");

    private const string Radarr = "radarr.test";

    private const string Sonarr = "sonarr.test";

    private async Task<ArrTestHost> StartAsync(DatabaseKind kind)
    {
        var running = await ArrTestHost.StartAsync(kind, postgres);
        foreach (var host in new[] { Radarr, Sonarr })
            running.Arr.Scenarios[host] = new FakeArrScenario("requests");
        return running;
    }

    private static async Task<ExternalServiceTarget> TargetAsync(ArrTestHost running, Guid instance, object body)
    {
        var view = await running.ReadAsync<ArrTargetData>(
            await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instance}/targets", body), HttpStatusCode.Created);
        await using var context = await running.ContextAsync();
        return await context.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == view.Id, Ct);
    }

    private static async Task<ExternalServiceTarget> RadarrTargetAsync(ArrTestHost running, bool userTag = false) =>
        await TargetAsync(running, (await running.CreateInstanceAsync(ArrApp.Radarr)).Instance.Id, new
        {
            name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 },
            minimumAvailability = ArrAvailability.InCinemas, tagRequestsWithUser = userTag,
        });

    private static async Task<ExternalServiceTarget> SonarrTargetAsync(ArrTestHost running, bool userTag = false) =>
        await TargetAsync(running, (await running.CreateInstanceAsync(ArrApp.Sonarr)).Instance.Id, new
        {
            name = "HD", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv", tags = new[] { 7 }, seasonFolders = true,
            animeQualityProfileId = 8, animeRootFolderPath = "/anime", animeTags = new[] { 2 }, tagRequestsWithUser = userTag,
        });

    private static MediaRequest Movie(bool is4K = false) => new()
    {
        UserId = UserId, Kind = DiscoverKind.Movie, CatalogueProvider = "tmdb", CatalogueKey = "438631", Title = "Dune", Is4K = is4K,
        Status = MediaRequestStatus.Approved,
    };

    private static MediaRequest Show(bool is4K, params int[] seasons) => new()
    {
        UserId = UserId, Kind = DiscoverKind.Show, CatalogueProvider = "tmdb", CatalogueKey = "1396", Title = "Show", Is4K = is4K,
        AlternateIds = new Dictionary<string, string> { ["tvdb"] = "81189" }, Seasons = [.. seasons], Status = MediaRequestStatus.Approved,
    };

    private static JsonObject ExistingMovie() => new()
    {
        ["id"] = 77, ["title"] = "Dune", ["tmdbId"] = 438631, ["qualityProfileId"] = 6, ["monitored"] = false, ["hasFile"] = true, ["movieFileId"] = 0,
        ["rootFolderPath"] = "/movies", ["path"] = "/movies/Dune (2021)", ["tags"] = new JsonArray(5),
    };

    private static void AddExistingSeries(FakeArrScenario scenario)
    {
        scenario.Series.Add(new JsonObject
        {
            ["id"] = 41, ["title"] = "Show", ["tvdbId"] = 81189, ["qualityProfileId"] = 4, ["seriesType"] = "standard", ["monitored"] = false,
            ["path"] = "/tv/Show", ["tags"] = new JsonArray(),
            ["seasons"] = new JsonArray([.. new[] { 1, 2, 3 }.Select(n => (JsonNode)new JsonObject { ["seasonNumber"] = n, ["monitored"] = n == 1 })]),
        });
        foreach (var (id, season, number, monitored) in new[] { (4101, 1, 1, true), (4102, 1, 2, false), (4201, 2, 1, false), (4301, 3, 1, true), (4302, 3, 2, false) })
        {
            scenario.Episodes.Add(new JsonObject
            {
                ["id"] = id, ["seriesId"] = 41, ["seasonNumber"] = season, ["episodeNumber"] = number, ["monitored"] = monitored, ["episodeFileId"] = 0,
            });
        }
    }

    private static async Task RecordAsync(ArrTestHost running, string scenario, MediaRequest request, ExternalServiceTarget target, string entry, bool anime = false)
    {
        var app = request.Kind == DiscoverKind.Movie ? ArrApp.Radarr : ArrApp.Sonarr;
        var services = running.Host.Services;
        var context = await services.ArrSendContextAsync(request, target, "Jane Doe", anime);
        running.Arr.Log.Clear();

        var sent = await services.ArrBackend(app).SendAsync(context, Ct);

        Assert.Equal(RequestSendOutcome.Sent(entry), sent);
        await ArrRecording.AssertAsync(scenario, running.Arr.Log, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_title(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        await RecordAsync(running, "send-movie-new", Movie(), await RadarrTargetAsync(running), "9001");
        await RecordAsync(running, "send-series-new", Show(is4K: false, 2, 1), await SonarrTargetAsync(running), "9001");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_existing_title(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        running.Arr.Scenarios[Radarr].Movies.Add(ExistingMovie());
        AddExistingSeries(running.Arr.Scenarios[Sonarr]);

        await RecordAsync(running, "send-movie-existing", Movie(), await RadarrTargetAsync(running), "77");
        await RecordAsync(running, "send-series-existing", Show(is4K: false, 2, 3), await SonarrTargetAsync(running), "41");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_anime_series(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        await RecordAsync(running, "send-series-anime", Show(is4K: false, 1), await SonarrTargetAsync(running), "9001", anime: true);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_4K_request_for_a_standard_title_of_the_same_instance(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        running.Arr.Scenarios[Radarr].Movies.Add(ExistingMovie());
        AddExistingSeries(running.Arr.Scenarios[Sonarr]);
        var radarr = (await RadarrTargetAsync(running)).ServiceId;
        var sonarr = (await SonarrTargetAsync(running)).ServiceId;
        var movies4K = await TargetAsync(running, radarr, new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        var series4K = await TargetAsync(running, sonarr, new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 8, rootFolderPath = "/tv" });

        await RecordAsync(running, "send-movie-4k-upgrade", Movie(is4K: true), movies4K, "77");
        await RecordAsync(running, "send-series-4k-upgrade", Show(is4K: true, 1, 2), series4K, "41");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_tag_of_the_requesting_user(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        AddExistingSeries(running.Arr.Scenarios[Sonarr]);

        await RecordAsync(running, "send-movie-user-tag", Movie(), await RadarrTargetAsync(running, userTag: true), "9001");
        await RecordAsync(running, "send-series-user-tag", Show(is4K: false, 3), await SonarrTargetAsync(running, userTag: true), "41");
    }
}
