using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// <see cref="IArrRequestSender"/> against <see cref="FakeArrHandler"/> (D146): the exact method, host, path and body of every
/// call. Fixture values: Radarr profiles 6/9, tags 3/5, root <c>/movies</c>; Sonarr profiles 4/8, tags 2/7, roots <c>/tv</c>
/// and <c>/anime</c>. Each host gets an empty <see cref="FakeArrScenario"/>; tests add the entries they need.
/// </summary>
public sealed class ArrRequestSenderTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid UserId = Guid.Parse("01938a2b-0000-7000-8000-00000000c0de");

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(ArrTestHost running) => Running = running;

        public ArrTestHost Running { get; }

        public FakeArrHandler Arr => Running.Arr;

        public IArrRequestSender Sender => Running.Host.Services.GetRequiredService<IArrRequestSender>();

        public static async Task<Rig> StartAsync(PostgresFixture postgres, params string[] hosts)
        {
            var running = await ArrTestHost.StartAsync(DatabaseKind.Sqlite, postgres);
            foreach (var host in hosts)
                running.Arr.Scenarios[host] = new FakeArrScenario("requests");
            return new Rig(running);
        }

        public FakeArrScenario Scenario(string host) => Arr.Scenarios[host];

        public async Task<Guid> InstanceAsync(ArrKind kind, string host) => (await Running.CreateInstanceAtAsync(kind, host)).Instance.Id;

        public async Task<ExternalServiceTarget> TargetAsync(Guid instance, object body)
        {
            var view = await Running.ReadAsync<ArrRequestTargetView>(
                await Running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instance}/targets", body), HttpStatusCode.Created);
            await using var context = await Running.ContextAsync();
            return await context.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == view.Id, Ct);
        }

        /// <summary>Sends with the target's own values, as the request service resolves them without overrides.</summary>
        public async Task<RequestSendResult> SendAsync(MediaRequest request, ExternalServiceTarget target, bool anime = false, string user = "jane")
        {
            Arr.Log.Clear();
            var settings = ArrInstanceService.TargetSettingsOf(target);
            return await Sender.SendAsync(new RequestSendInput(request, target, user, anime, settings.QualityProfileId, settings.RootFolderPath, settings.Tags), Ct);
        }

        public List<string> Calls() => [.. Arr.Log.Select(r => r.WithHost)];

        public JsonObject Body(HttpMethod method, string path) =>
            JsonNode.Parse(Arr.Log.Single(r => r.Method == method && r.Path == path).Body!)!.AsObject();

        public ValueTask DisposeAsync() => Running.DisposeAsync();
    }

    private static MediaRequest Movie(string tmdbId, bool is4K = false) =>
        new() { UserId = UserId, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = tmdbId, Title = "Movie " + tmdbId, Is4K = is4K, Status = MediaRequestStatus.Approved };

    private static MediaRequest Show(string tvdbId, params int[] seasons) => new()
    {
        UserId = UserId, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1" + tvdbId, AlternateIds = new Dictionary<string, string> { ["tvdb"] = tvdbId }, Title = "Show " + tvdbId, Seasons = [.. seasons],
        Status = MediaRequestStatus.Approved,
    };

    private static JsonObject SeriesEntry(int id, int tvdbId, int profile, params (int Number, bool Monitored)[] seasons) => new()
    {
        ["id"] = id,
        ["title"] = "Show",
        ["tvdbId"] = tvdbId,
        ["qualityProfileId"] = profile,
        ["seriesType"] = "standard",
        ["monitored"] = true,
        ["path"] = "/tv/Show",
        ["tags"] = new JsonArray(),
        ["seasons"] = new JsonArray([.. seasons.Select(s => (JsonNode)new JsonObject { ["seasonNumber"] = s.Number, ["monitored"] = s.Monitored })]),
    };

    private static JsonObject Episode(int id, int seriesId, int season, int number, bool monitored) => new()
    {
        ["id"] = id, ["seriesId"] = seriesId, ["seasonNumber"] = season, ["episodeNumber"] = number, ["monitored"] = monitored, ["episodeFileId"] = 0,
    };

    private static JsonObject SeriesLookup(int tvdbId, int seasons) => new()
    {
        ["title"] = "Show " + tvdbId,
        ["tvdbId"] = tvdbId,
        ["year"] = 2021,
        ["titleSlug"] = "show-" + tvdbId,
        ["images"] = new JsonArray(),
        ["seasons"] = new JsonArray([.. Enumerable.Range(0, seasons + 1).Select(n => (JsonNode)new JsonObject { ["seasonNumber"] = n, ["monitored"] = false })]),
    };

    [Fact]
    public async Task A_new_movie_is_looked_up_and_posted_once_with_the_request_target_values()
    {
        await using var rig = await Rig.StartAsync(postgres, "radarr.test");
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var target = await rig.TargetAsync(radarr, new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 }, minimumAvailability = ArrMinimumAvailability.InCinemas });

        var result = await rig.SendAsync(Movie("603"), target);

        Assert.Equal(RequestSendResult.Sent(radarr, 9001), result);
        Assert.Equal(
            ["GET radarr.test/api/v3/movie?tmdbId=603", "GET radarr.test/api/v3/movie/lookup/tmdb?tmdbId=603", "POST radarr.test/api/v3/movie"],
            rig.Calls());
        var body = rig.Body(HttpMethod.Post, "/api/v3/movie");
        Assert.Equal(
            (603, "Movie 603", 6, "/movies", "[3]", "inCinemas", true, """{"searchForMovie":true}"""),
            ((int)body["tmdbId"]!, (string?)body["title"], (int)body["qualityProfileId"]!, (string?)body["rootFolderPath"], body["tags"]!.ToJsonString(),
                (string?)body["minimumAvailability"], (bool)body["monitored"]!, body["addOptions"]!.ToJsonString()));
        Assert.False(body.ContainsKey("id"));

        // A repeat finds the entry first and never posts twice.
        var again = await rig.SendAsync(Movie("603"), target);
        Assert.Equal(RequestSendResult.Sent(radarr, 9001), again);
        Assert.Equal(["GET radarr.test/api/v3/movie?tmdbId=603", "PUT radarr.test/api/v3/movie/editor", "POST radarr.test/api/v3/command"], rig.Calls());
        Assert.Equal("""{"movieIds":[9001],"monitored":true}""", rig.Body(HttpMethod.Put, "/api/v3/movie/editor").ToJsonString());
        Assert.Equal("""{"name":"MoviesSearch","movieIds":[9001]}""", rig.Body(HttpMethod.Post, "/api/v3/command").ToJsonString());
    }

    [Fact]
    public async Task A_4K_request_on_a_shared_instance_moves_the_standard_entry_up_through_the_editor_only()
    {
        await using var rig = await Rig.StartAsync(postgres, "radarr.test");
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        await rig.TargetAsync(radarr, new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies" });
        var uhd = await rig.TargetAsync(radarr, new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies", searchOnAdd = true });
        rig.Scenario("radarr.test").Movies.Add(new JsonObject
        {
            ["id"] = 77, ["title"] = "Dune", ["tmdbId"] = 438631, ["qualityProfileId"] = 6, ["monitored"] = false, ["hasFile"] = true, ["movieFileId"] = 0,
            ["rootFolderPath"] = "/movies", ["path"] = "/movies/Dune (2021)", ["tags"] = new JsonArray(3),
        });

        var result = await rig.SendAsync(Movie("438631", is4K: true), uhd);

        Assert.Equal(RequestSendResult.Sent(radarr, 77), result);
        Assert.Equal(["GET radarr.test/api/v3/movie?tmdbId=438631", "PUT radarr.test/api/v3/movie/editor", "POST radarr.test/api/v3/command"], rig.Calls());
        Assert.Equal("""{"movieIds":[77],"monitored":true,"qualityProfileId":9,"moveFiles":false}""", rig.Body(HttpMethod.Put, "/api/v3/movie/editor").ToJsonString());
        Assert.Equal("""{"name":"MoviesSearch","movieIds":[77]}""", rig.Body(HttpMethod.Post, "/api/v3/command").ToJsonString());
        var movie = rig.Scenario("radarr.test").Movies.Single(m => (int)m!["id"]! == 77)!;
        Assert.Equal((9, true, "/movies/Dune (2021)", "[3]"), ((int)movie["qualityProfileId"]!, (bool)movie["monitored"]!, (string?)movie["path"], movie["tags"]!.ToJsonString()));

        // A 4K profile is never moved down, and a profile of no standard target stays as it is.
        var again = await rig.SendAsync(Movie("438631"), uhd);
        Assert.Equal(RequestSendResult.Sent(radarr, 77), again);
        Assert.Equal("""{"movieIds":[77],"monitored":true}""", rig.Body(HttpMethod.Put, "/api/v3/movie/editor").ToJsonString());
    }

    [Fact]
    public async Task Refused_unreachable_and_a_timeout_after_create_give_their_results()
    {
        await using var rig = await Rig.StartAsync(postgres, "radarr.test");
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var target = await rig.TargetAsync(radarr, new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", searchOnAdd = false });
        var scenario = rig.Scenario("radarr.test");

        scenario.RefuseCreate = true;
        var refused = await rig.SendAsync(Movie("11"), target);
        Assert.Equal((false, RequestErrors.ArrRefused), (refused.Success, refused.FailureCode));
        Assert.Contains("Invalid Path", refused.Message, StringComparison.Ordinal);
        Assert.Empty(scenario.Movies);

        scenario.RefuseCreate = false;
        rig.Arr.DownHosts["radarr.test"] = true;
        var down = await rig.SendAsync(Movie("11"), target);
        Assert.Equal((false, RequestErrors.ArrUnreachable, (Guid?)null), (down.Success, down.FailureCode, down.InstanceId));
        Assert.Equal(["GET radarr.test/api/v3/movie?tmdbId=11"], rig.Calls());

        rig.Arr.DownHosts.Clear();
        scenario.TimeoutAfterCreate = true;
        var timedOut = await rig.SendAsync(Movie("11"), target);
        Assert.Equal(RequestSendResult.Sent(radarr, 9001), timedOut);
        Assert.Equal(
            ["GET radarr.test/api/v3/movie?tmdbId=11", "GET radarr.test/api/v3/movie/lookup/tmdb?tmdbId=11", "POST radarr.test/api/v3/movie", "GET radarr.test/api/v3/movie?tmdbId=11"],
            rig.Calls());

        // A retry after the timeout finds the entry: still one entry, no second POST, no search (searchOnAdd off).
        var retry = await rig.SendAsync(Movie("11"), target);
        Assert.Equal(RequestSendResult.Sent(radarr, 9001), retry);
        Assert.Equal(["GET radarr.test/api/v3/movie?tmdbId=11", "PUT radarr.test/api/v3/movie/editor"], rig.Calls());
        Assert.Single(scenario.Movies);
    }

    [Fact]
    public async Task The_user_tag_is_created_once_and_sent_with_the_entry()
    {
        await using var rig = await Rig.StartAsync(postgres, "radarr.test");
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        var target = await rig.TargetAsync(radarr, new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 5 }, tagRequestsWithUser = true });
        var label = "snugshelf-jurgen-muller-0000c0de";

        var first = await rig.SendAsync(Movie("21"), target, user: "Jürgen Müller");
        Assert.True(first.Success);
        Assert.Equal(
        [
            "GET radarr.test/api/v3/movie?tmdbId=21", "GET radarr.test/api/v3/tag", "POST radarr.test/api/v3/tag",
            "GET radarr.test/api/v3/movie/lookup/tmdb?tmdbId=21", "POST radarr.test/api/v3/movie",
        ], rig.Calls());
        Assert.Equal($$"""{"label":"{{label}}"}""", rig.Body(HttpMethod.Post, "/api/v3/tag").ToJsonString());
        Assert.Equal("[5,6]", rig.Body(HttpMethod.Post, "/api/v3/movie")["tags"]!.ToJsonString());

        var second = await rig.SendAsync(Movie("22"), target, user: "Jürgen Müller");
        Assert.True(second.Success);
        Assert.DoesNotContain(rig.Arr.Log, r => r.Method == HttpMethod.Post && r.Path == "/api/v3/tag");
        Assert.Equal("[5,6]", rig.Body(HttpMethod.Post, "/api/v3/movie")["tags"]!.ToJsonString());
        Assert.Equal(["family", "4k", label], rig.Arr.TagsOf("radarr.test", "radarr").Labels);

        // An existing entry gets the tag added, its other tags stay.
        var existing = await rig.SendAsync(Movie("21"), target, user: "Jürgen Müller");
        Assert.True(existing.Success);
        Assert.Equal("""{"movieIds":[9001],"monitored":true,"tags":[6],"applyTags":"add"}""", rig.Body(HttpMethod.Put, "/api/v3/movie/editor").ToJsonString());
    }

    [Theory]
    [InlineData("Bad Label", HttpStatusCode.BadRequest)]
    [InlineData("snugshelf-a_b-0000c0de", HttpStatusCode.BadRequest)]
    [InlineData("snugshelf-jane-0000c0de", HttpStatusCode.Created)]
    public async Task The_fake_refuses_tag_labels_both_apps_refuse(string label, HttpStatusCode expected)
    {
        await using var rig = await Rig.StartAsync(postgres, "radarr.test");
        var client = rig.Running.Host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ArrApi.HttpClientName);

        using var post = new HttpRequestMessage(HttpMethod.Post, "http://radarr.test/api/v3/tag")
        {
            Content = new StringContent($$"""{"label":"{{label}}"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        post.Headers.Add("X-Api-Key", FakeArrHandler.ApiKey);

        using var response = await client.SendAsync(post, Ct);

        Assert.Equal(expected, response.StatusCode);
        string[] stored = expected == HttpStatusCode.Created ? ["family", "4k", label] : ["family", "4k"];
        Assert.Equal(stored, rig.Arr.TagsOf("radarr.test", "radarr").Labels);
    }

    [Fact]
    public async Task A_new_series_is_posted_with_exactly_the_requested_seasons_monitored_and_no_monitor_option()
    {
        await using var rig = await Rig.StartAsync(postgres, "sonarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var target = await rig.TargetAsync(sonarr, new { name = "HD", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv", tags = new[] { 7 }, seasonFolders = false, animeQualityProfileId = 8, animeRootFolderPath = "/anime", animeTags = new[] { 2 } });
        rig.Scenario("sonarr.test").Lookups.Add(SeriesLookup(121361, 3));

        var result = await rig.SendAsync(Show("121361", 3, 1), target);

        Assert.Equal(RequestSendResult.Sent(sonarr, 9001), result);
        Assert.Equal(
            ["GET sonarr.test/api/v3/series?tvdbId=121361", "GET sonarr.test/api/v3/series/lookup?term=tvdb:121361", "POST sonarr.test/api/v3/series"],
            rig.Calls());
        var body = rig.Body(HttpMethod.Post, "/api/v3/series");
        Assert.Equal(121361, (int)body["tvdbId"]!);
        Assert.Equal("""[{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false},{"seasonNumber":3,"monitored":true}]""",
            body["seasons"]!.ToJsonString());
        Assert.Equal((4, "/tv", "[7]", false, "standard", true), ((int)body["qualityProfileId"]!, (string?)body["rootFolderPath"], body["tags"]!.ToJsonString(),
            (bool)body["seasonFolder"]!, (string?)body["seriesType"], (bool)body["monitored"]!));
        Assert.Equal("""{"ignoreEpisodesWithFiles":true,"ignoreEpisodesWithoutFiles":false,"searchForMissingEpisodes":true,"searchForCutoffUnmetEpisodes":false}""",
            body["addOptions"]!.ToJsonString());
        Assert.Empty(rig.Scenario("sonarr.test").Commands);

        // Anime: the anime profile, root and tags, and the series type anime.
        rig.Scenario("sonarr.test").Lookups.Add(SeriesLookup(300000, 1));
        Assert.True((await rig.SendAsync(Show("300000", 1), target, anime: true)).Success);
        var anime = rig.Body(HttpMethod.Post, "/api/v3/series");
        Assert.Equal((8, "/anime", "[2]", "anime"), ((int)anime["qualityProfileId"]!, (string?)anime["rootFolderPath"], anime["tags"]!.ToJsonString(), (string?)anime["seriesType"]));

        // Without the tvdb alternate id Sonarr cannot add the show: refused before any call, nothing stored.
        var stored = rig.Scenario("sonarr.test").Series.Count;
        var bare = Show("121361", 1);
        bare.AlternateIds = null;
        var withoutTvdb = await rig.SendAsync(bare, target);
        Assert.Equal((false, RequestErrors.ArrRefused, "The request has no valid TVDB id."), (withoutTvdb.Success, withoutTvdb.FailureCode, withoutTvdb.Message));
        Assert.Empty(rig.Calls());
        Assert.Equal(stored, rig.Scenario("sonarr.test").Series.Count);
    }

    [Fact]
    public async Task A_later_season_of_an_existing_series_changes_only_the_named_fields()
    {
        await using var rig = await Rig.StartAsync(postgres, "sonarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        var target = await rig.TargetAsync(sonarr, new { name = "HD", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv" });
        var scenario = rig.Scenario("sonarr.test");
        scenario.Series.Add(SeriesEntry(41, 81189, 4, (1, true), (2, false), (3, false)));
        // Season 1 episode 2 was unmonitored by a cleanup run; season 3 episode 1 is already monitored.
        scenario.Episodes.Add(Episode(4101, 41, 1, 1, true));
        scenario.Episodes.Add(Episode(4102, 41, 1, 2, false));
        scenario.Episodes.Add(Episode(4201, 41, 2, 1, false));
        scenario.Episodes.Add(Episode(4301, 41, 3, 1, true));
        scenario.Episodes.Add(Episode(4302, 41, 3, 2, false));

        var result = await rig.SendAsync(Show("81189", 3), target);

        Assert.Equal(RequestSendResult.Sent(sonarr, 41), result);
        Assert.Equal(
        [
            "GET sonarr.test/api/v3/series?tvdbId=81189", "POST sonarr.test/api/v3/seasonpass", "GET sonarr.test/api/v3/episode?seriesId=41",
            "PUT sonarr.test/api/v3/episode/monitor", "POST sonarr.test/api/v3/command",
        ], rig.Calls());
        Assert.Equal("""{"series":[{"id":41,"monitored":true,"seasons":[{"seasonNumber":3,"monitored":true}]}]}""",
            rig.Body(HttpMethod.Post, "/api/v3/seasonpass").ToJsonString());
        Assert.Equal("""{"episodeIds":[4302],"monitored":true}""", rig.Body(HttpMethod.Put, "/api/v3/episode/monitor").ToJsonString());
        Assert.Equal("""{"name":"SeasonSearch","seriesId":41,"seasonNumber":3}""", rig.Body(HttpMethod.Post, "/api/v3/command").ToJsonString());
        Assert.DoesNotContain(rig.Arr.Log, r => r.Method == HttpMethod.Put && r.Path.StartsWith("/api/v3/series/", StringComparison.Ordinal) && r.Path != "/api/v3/series/editor");
        var series = scenario.Series.Single()!;
        Assert.Equal("""[{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false},{"seasonNumber":3,"monitored":true}]""", series["seasons"]!.ToJsonString());
        Assert.Equal([true, false, false, true, true], scenario.Episodes.Select(e => (bool)e!["monitored"]!));

        // An unknown season fails before any write.
        var unknown = await rig.SendAsync(Show("81189", 2, 5), target);
        Assert.Equal((false, RequestErrors.SeasonUnknown), (unknown.Success, unknown.FailureCode));
        Assert.Equal(["GET sonarr.test/api/v3/series?tvdbId=81189"], rig.Calls());
    }

    [Fact]
    public async Task A_4K_series_request_on_a_shared_instance_raises_the_profile_and_searches_every_requested_season()
    {
        await using var rig = await Rig.StartAsync(postgres, "sonarr.test");
        var sonarr = await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        await rig.TargetAsync(sonarr, new { name = "HD", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv" });
        var uhd = await rig.TargetAsync(sonarr, new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 8, rootFolderPath = "/tv" });
        var scenario = rig.Scenario("sonarr.test");
        scenario.Series.Add(SeriesEntry(41, 81189, 4, (1, true), (2, true)));

        var request = Show("81189", 1, 2);
        request.Is4K = true;
        var result = await rig.SendAsync(request, uhd);

        Assert.Equal(RequestSendResult.Sent(sonarr, 41), result);
        Assert.Equal("""{"seriesIds":[41],"qualityProfileId":8,"moveFiles":false}""", rig.Body(HttpMethod.Put, "/api/v3/series/editor").ToJsonString());
        Assert.Equal(
            ["""{"name":"SeasonSearch","seriesId":41,"seasonNumber":1}""", """{"name":"SeasonSearch","seriesId":41,"seasonNumber":2}"""],
            rig.Arr.Log.Where(r => r.Path == "/api/v3/command").Select(r => r.Body));
        Assert.Equal((8, "standard"), ((int)scenario.Series.Single()!["qualityProfileId"]!, (string?)scenario.Series.Single()!["seriesType"]));
        Assert.DoesNotContain(rig.Arr.Log, r => r.Method == HttpMethod.Post && r.Path == "/api/v3/series");
    }
}
