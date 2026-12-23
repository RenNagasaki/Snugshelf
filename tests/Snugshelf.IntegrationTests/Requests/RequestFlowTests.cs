using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.Metadata.Discover;
using Snugshelf.IntegrationTests.Arr;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// The request flow end to end over the API (D146, work package "Acceptance criteria"): the exit criterion, 4K, series,
/// failures, the user tag, the auto watchlist and the sync up to Discover. Real request service, sender, sync, TMDB titles
/// and availability against <see cref="Arr.FakeArrHandler"/> and a fake TMDB.
/// </summary>
public sealed class RequestFlowTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (int? W, int? H) Hd = (1920, 1080);
    private static readonly (int? W, int? H) Uhd = (3840, 1600);

    private static object Movie(string tmdbId, bool is4K = false) => new { kind = "movie", catalogueId = "tmdb:" + tmdbId, is4K };

    private static object Show(bool is4K, params int[] seasons) => new { kind = "show", catalogueId = "tmdb:1399", is4K, seasons };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Exit_criterion_auto_approve_sends_one_post_and_without_it_the_admin_approval_sends_the_same_way(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, target) = await rig.RadarrAsync();
        var jane = await rig.UserAsync("jane", u => u.AutoApprove = true);
        var joe = await rig.UserAsync("joe");
        rig.Arr.Log.Clear();

        var sent = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(jane, Movie("603")));

        Assert.Equal((MediaRequestStatus.Sent, target, "HD", false, "The Matrix", 1999), (sent.Status, sent.TargetId, sent.TargetName, sent.TargetFallback, sent.Title, sent.Year));
        Assert.StartsWith("api/v1/images/tmdb/matrix.jpg?st=", sent.PosterUrl, StringComparison.Ordinal);
        Assert.Equal(
            ["GET radarr.test/api/v3/movie?tmdbId=603", "GET radarr.test/api/v3/movie/lookup/tmdb?tmdbId=603", "POST radarr.test/api/v3/movie"],
            rig.Calls());
        var body = rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/movie");
        Assert.Equal(
            (603, 6, "/movies", "[3]", "inCinemas", true, """{"searchForMovie":true}"""),
            ((int)body["tmdbId"]!, (int)body["qualityProfileId"]!, (string?)body["rootFolderPath"], body["tags"]!.ToJsonString(),
                (string?)body["minimumAvailability"], (bool)body["monitored"]!, body["addOptions"]!.ToJsonString()));
        var row = await rig.RowAsync(sent.Id);
        Assert.Equal((radarr, 9001, (Guid?)null, RequestRig.Start, RequestRig.Start), (row.ServiceId!.Value, ArrRows.EntryOf(row)!.Value, row.DecidedByUserId, row.DecidedAt, row.SentAt));
        Assert.Equal([(sent.Id, "sent")], rig.Events.Select(e => (e.RequestId, e.Status)));

        // Without auto-approve nothing reaches *arr until an admin approves.
        rig.Arr.Log.Clear();
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(joe, Movie("550")));
        Assert.Equal(MediaRequestStatus.Pending, pending.Status);
        Assert.Empty(rig.Arr.Log);
        var queue = await RequestRig.ReadAsync<RequestPage>(await rig.AsAdminAsync(HttpMethod.Get, "/requests?scope=all&status=pending"));
        Assert.Equal((pending.Id.ToString(), 1, 1), (string.Join(",", queue.Items.Select(i => i.Id)), queue.Total, queue.Page));
        Assert.Equal("joe", queue.Items[0].UserName);

        var approved = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }));
        Assert.Equal((MediaRequestStatus.Sent, (Guid?)rig.AdminId), (approved.Status, approved.DecidedByUserId));
        Assert.Equal(["POST radarr.test/api/v3/movie"], rig.Writes());
        var second = rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/movie");
        Assert.Equal((550, 6, "/movies", "[3]", "inCinemas"),
            ((int)second["tmdbId"]!, (int)second["qualityProfileId"]!, (string?)second["rootFolderPath"], second["tags"]!.ToJsonString(), (string?)second["minimumAvailability"]));
        Assert.Equal((radarr, 9002), ((await rig.RowAsync(pending.Id)).ServiceId!.Value, ArrRows.EntryOf(await rig.RowAsync(pending.Id))!.Value));
        Assert.Equal([(pending.Id, "pending"), (pending.Id, "sent")], rig.Events.Skip(1).Select(e => (e.RequestId, e.Status)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_4K_movie_goes_to_the_4K_default_and_a_shared_instance_is_moved_up_through_the_editor(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var uhdUser = await rig.UserAsync("ultra", u => (u.CanRequest4K, u.AutoApprove4K) = (true, true), movies);

        // Separate 4K instance: the 4K request target decides.
        var (radarr, _) = await rig.RadarrAsync();
        var radarr4K = await rig.InstanceAsync(ArrKind.Radarr, "radarr4k.test");
        var uhdTarget = await rig.TargetAsync(radarr4K, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies", searchOnAdd = false });
        rig.Arr.Log.Clear();
        var separate = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(uhdUser, Movie("550", is4K: true)));
        Assert.Equal((MediaRequestStatus.Sent, uhdTarget, true), (separate.Status, separate.TargetId, separate.Is4K));
        Assert.Equal(["POST radarr4k.test/api/v3/movie"], rig.Writes());
        var body = rig.Body(HttpMethod.Post, "radarr4k.test", "/api/v3/movie");
        Assert.Equal((9, """{"searchForMovie":false}"""), ((int)body["qualityProfileId"]!, body["addOptions"]!.ToJsonString()));

        // Shared instance: the 4K target sits on the instance that holds the movie in standard.
        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsAdminAsync(HttpMethod.Delete, $"/integrations/arr/targets/{uhdTarget}")).StatusCode);
        var shared4K = await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies", searchOnAdd = true });
        rig.Scenario("radarr.test").Movies.Add(new JsonObject
        {
            ["id"] = 31, ["title"] = "The Matrix", ["tmdbId"] = 603, ["hasFile"] = true, ["monitored"] = true, ["qualityProfileId"] = 6, ["movieFileId"] = 0, ["path"] = "/movies/The Matrix",
        });
        await rig.MovieItemAsync(movies, "603", Hd);
        rig.Arr.Log.Clear();

        var raised = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(uhdUser, Movie("603", is4K: true)));

        Assert.Equal((MediaRequestStatus.Sent, shared4K), (raised.Status, raised.TargetId));
        Assert.Equal(["PUT radarr.test/api/v3/movie/editor", "POST radarr.test/api/v3/command"], rig.Writes());
        Assert.Equal("""{"movieIds":[31],"monitored":true,"qualityProfileId":9,"moveFiles":false}""", rig.Body(HttpMethod.Put, "radarr.test", "/api/v3/movie/editor").ToJsonString());
        Assert.Equal("""{"name":"MoviesSearch","movieIds":[31]}""", rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/command").ToJsonString());
        rig.Tmdb.Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}]}""");
        var discover = await RequestRig.ReadAsync<DiscoverView>(await rig.AsUserAsync(uhdUser, HttpMethod.Get, "/discover?category=movies&list=popular"));
        Assert.Equal((QualityState.Available, QualityState.Requested), (discover.Items[0].Availability!.Standard.State, discover.Items[0].Availability!.Uhd.State));

        // A standard request for a title the shared instance holds in 4K is already available; nothing is stored or sent.
        var standard = await rig.UserAsync("standard");
        await rig.AddRowAsync(uhdUser, r => (r.CatalogueKey, r.Title, r.Is4K, r.Status, r.ServiceId, r.ExternalEntryKey) = ("550", "Fight Club", true, MediaRequestStatus.Sent, radarr, "32"));
        rig.Arr.Log.Clear();
        var before = (await rig.RowsAsync()).Count;
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable), await RequestRig.ProblemAsync(await rig.CreateAsync(standard, Movie("550"))));
        Assert.Equal(before, (await rig.RowsAsync()).Count);
        Assert.Empty(rig.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_4K_series_request_over_1080p_seasons_is_sent_and_available_only_with_every_aired_4K_episode(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var shows = await rig.LibraryAsync(RequestRig.Shows);
        var showItem = await rig.ShowItemAsync(shows, "1399", (1, 1, [Hd]), (1, 2, [Hd]), (2, 1, [Hd]), (2, 2, [Hd]), (3, 1, [Hd]), (3, 2, [Hd]));
        var user = await rig.UserAsync("ultra", u => (u.CanRequest4K, u.AutoApprove4K) = (true, true), shows);
        await rig.SonarrAsync();
        var (sonarr4K, uhd) = await rig.SonarrAsync("sonarr4k.test", is4K: true);
        rig.Scenario("sonarr4k.test").Lookups.Add(RequestRig.SeriesLookup(0, 1, 2, 3, 4));

        var standard = await rig.UserAsync("standard");
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable),
            await RequestRig.ProblemAsync(await rig.CreateAsync(standard, Show(false, 1, 2))));
        rig.Arr.Log.Clear();

        var request = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(true, 1, 2)));

        Assert.Equal((MediaRequestStatus.Sent, uhd, "1,2"), (request.Status, request.TargetId, string.Join(",", request.Seasons!)));
        Assert.Equal(["POST sonarr4k.test/api/v3/series"], rig.Writes());
        Assert.Equal(8, (int)rig.Body(HttpMethod.Post, "sonarr4k.test", "/api/v3/series")["qualityProfileId"]!);
        var row = await rig.RowAsync(request.Id);
        Assert.Equal((sonarr4K, """{"1":[1,2],"2":[1,2]}"""), (row.ServiceId!.Value, System.Text.Json.JsonSerializer.Serialize(row.AiredEpisodes)));

        // *arr reports both seasons complete; locally only 1080p exists, then 4K arrives episode by episode.
        foreach (var season in rig.Scenario("sonarr4k.test").Series.Single()!["seasons"]!.AsArray())
            season!["statistics"] = new JsonObject { ["episodeCount"] = 2, ["episodeFileCount"] = 2, ["totalEpisodeCount"] = 2 };
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.RowAsync(request.Id)).Status);
        foreach (var (season, episode) in new[] { (1, 1), (1, 2), (2, 1) })
            await rig.AddEpisodeVersionAsync(showItem, season, episode, Uhd);
        rig.Clock.Advance(TimeSpan.FromHours(1));
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.RowAsync(request.Id)).Status);
        await rig.AddEpisodeVersionAsync(showItem, 2, 2, Uhd);
        rig.Clock.Advance(TimeSpan.FromHours(1));
        await rig.Sync.RunAsync(Ct);
        var available = await rig.RowAsync(request.Id);
        Assert.Equal((MediaRequestStatus.Available, rig.Clock.GetUtcNow()), (available.Status, available.AvailableAt!.Value));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Series_requests_post_only_the_requested_seasons_then_change_the_series_field_by_field(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.SonarrAsync();
        var scenario = rig.Scenario("sonarr.test");
        scenario.Lookups.Add(RequestRig.SeriesLookup(0, 1, 2, 3));
        var ann = await rig.UserAsync("ann", u => u.AutoApprove = true);
        var ben = await rig.UserAsync("ben", u => u.AutoApprove = true);
        rig.Arr.Log.Clear();

        var first = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(ann, Show(false, 3, 1, 3)));

        Assert.Equal((MediaRequestStatus.Sent, "1,3"), (first.Status, string.Join(",", first.Seasons!)));
        Assert.Equal(["POST sonarr.test/api/v3/series"], rig.Writes());
        var posted = rig.Body(HttpMethod.Post, "sonarr.test", "/api/v3/series");
        Assert.Equal("""[{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false},{"seasonNumber":3,"monitored":true}]""",
            posted["seasons"]!.ToJsonString());
        Assert.False(posted["addOptions"]!.AsObject().ContainsKey("monitor"));
        Assert.Equal((4, "/tv", "standard", true), ((int)posted["qualityProfileId"]!, (string?)posted["rootFolderPath"], (string?)posted["seriesType"], (bool)posted["seasonFolder"]!));

        // Season 1 again while it is open: duplicate, nothing stored.
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(await rig.CreateAsync(ben, Show(false, 1))));

        // A cleanup unmonitored season 3 meanwhile; seasons 1 and 2 of which 1 is open: only season 2 is requested.
        var series = scenario.Series.Single()!;
        series["seasons"]!.AsArray().Single(s => (int)s!["seasonNumber"]! == 3)!["monitored"] = false;
        rig.Arr.Log.Clear();
        var second = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(ben, Show(false, 1, 2)));

        Assert.Equal((MediaRequestStatus.Sent, "2"), (second.Status, string.Join(",", second.Seasons!)));
        Assert.Equal(["POST sonarr.test/api/v3/seasonpass", "POST sonarr.test/api/v3/command"], rig.Writes());
        Assert.Equal("""{"series":[{"id":9001,"monitored":true,"seasons":[{"seasonNumber":2,"monitored":true}]}]}""",
            rig.Body(HttpMethod.Post, "sonarr.test", "/api/v3/seasonpass").ToJsonString());
        Assert.Equal("""{"name":"SeasonSearch","seriesId":9001,"seasonNumber":2}""", rig.Body(HttpMethod.Post, "sonarr.test", "/api/v3/command").ToJsonString());
        Assert.Equal([false, true, true, false],
            series["seasons"]!.AsArray().OrderBy(s => (int)s!["seasonNumber"]!).Select(s => (bool)s!["monitored"]!));
        Assert.Equal(2, (await rig.RowsAsync()).Count);

        // Season 4 exists at TMDB but not in Sonarr (TVDB numbering): the request fails and raises the admin notice.
        rig.Arr.Log.Clear();
        var unknown = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(ben, Show(false, 4)));
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.SeasonUnknown), (unknown.Status, unknown.FailureCode));
        Assert.Empty(rig.Writes());
        Assert.Equal([unknown.Id.ToString("D")], await rig.NoticeScopesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failures_no_target_unreachable_with_retry_and_a_deleted_instance(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var user = await rig.UserAsync("jane", u => (u.AutoApprove, u.CanRequest4K) = (true, true));
        var noTvdb = new { kind = "show", catalogueId = "tmdb:2000", is4K = false, seasons = new[] { 1 } };

        // Without any *arr service no request backend is active (decision 15).
        Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, noTvdb)));
        Assert.Empty(await rig.RowsAsync());

        // Sonarr serves shows only: a movie has no backend serving it, a 4K show no default target, a show without tvdb id lacks the required alternate.
        await rig.SonarrAsync();
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTarget), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTarget), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(true, 1))));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTvdb), await RequestRig.ProblemAsync(await rig.CreateAsync(user, noTvdb)));
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.SeasonInvalid), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(false, 7))));
        Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.SeasonInvalid), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(false))));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("42"))));
        rig.Tmdb.Down = true;
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "metadata.provider_unavailable"), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("550"))));
        rig.Tmdb.Down = false;

        var (radarr, _) = await rig.RadarrAsync();
        rig.Arr.DownHosts["radarr.test"] = true;
        var failed = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.ArrUnreachable), (failed.Status, failed.FailureCode));
        Assert.Equal([failed.Id.ToString("D")], await rig.NoticeScopesAsync());
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.InvalidState),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{(await rig.AddRowAsync(user, r => r.CatalogueKey = "550")).Id}/retry")));

        rig.Arr.DownHosts.Clear();
        rig.Arr.Log.Clear();
        var retried = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/retry"));
        Assert.Equal((MediaRequestStatus.Sent, (string?)null), (retried.Status, retried.FailureCode));
        Assert.Equal(["POST radarr.test/api/v3/movie"], rig.Writes());

        // Deleting the instance leaves the request without instance; the next sync fails it.
        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsAdminAsync(HttpMethod.Delete, $"/integrations/arr/{radarr}")).StatusCode);
        await rig.Sync.RunAsync(Ct);
        var gone = await rig.RowAsync(failed.Id);
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.ArrInstanceGone, (Guid?)null), (gone.Status, gone.FailureCode, gone.ServiceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_catalogue_provider_approve_and_retry_go_on_from_the_stored_request_and_requests_stay_listed(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        await rig.SonarrAsync();
        rig.Scenario("sonarr.test").Lookups.Add(RequestRig.SeriesLookup(0, 1, 2, 3));
        var user = await rig.UserAsync("ann");
        void Show(MediaRequest r, int season, MediaRequestStatus status) =>
            (r.Kind, r.CatalogueKey, r.Title, r.AlternateIds, r.Seasons, r.Status) =
            (DiscoverKind.Show, "1399", "Game of Thrones", new() { [TransitionalCatalogue.TvdbProviderId] = "121361" }, [season], status);
        var pending = await rig.AddRowAsync(user, r => Show(r, 1, MediaRequestStatus.Pending));
        var failed = await rig.AddRowAsync(user, r =>
        {
            Show(r, 2, MediaRequestStatus.Failed);
            r.FailureCode = RequestErrors.ArrUnreachable;
        });
        rig.Arr.Log.Clear();

        var approved = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }));

        Assert.Equal((MediaRequestStatus.Sent, "1"), (approved.Status, string.Join(",", approved.Seasons!)));
        Assert.Equal(["POST sonarr.test/api/v3/series"], rig.Writes());
        Assert.Equal("""[{"seasonNumber":0,"monitored":false},{"seasonNumber":1,"monitored":true},{"seasonNumber":2,"monitored":false},{"seasonNumber":3,"monitored":false}]""",
            rig.Body(HttpMethod.Post, "sonarr.test", "/api/v3/series")["seasons"]!.ToJsonString());

        rig.Arr.Log.Clear();
        var retried = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/retry"));

        Assert.Equal((MediaRequestStatus.Sent, (string?)null, "2"), (retried.Status, retried.FailureCode, string.Join(",", retried.Seasons!)));
        Assert.Equal(["POST sonarr.test/api/v3/seasonpass", "POST sonarr.test/api/v3/command"], rig.Writes());
        var listed = await RequestRig.ReadAsync<RequestPage>(await rig.AsAdminAsync(HttpMethod.Get, "/requests?scope=all"));
        Assert.Equal(new[] { pending.Id, failed.Id }.Order(), listed.Items.Select(i => i.Id).Order());
        Assert.All(listed.Items, i => Assert.Equal(MediaRequestStatus.Sent, i.Status));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_request_whose_target_was_deleted_goes_to_the_default_without_its_overrides(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var chosen = await rig.TargetAsync(radarr, new { name = "Other", qualityProfileId = 9, rootFolderPath = "/movies", tags = new[] { 5 } });
        var advanced = await rig.UserAsync("adv", u => u.CanRequestAdvanced = true);
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(advanced,
            new { kind = "movie", catalogueId = "tmdb:603", is4K = false, targetId = chosen, qualityProfileId = 9, tags = new[] { 5 } }));
        Assert.Equal((MediaRequestStatus.Pending, chosen, "Other", false, 9, "[5]"),
            (pending.Status, pending.TargetId, pending.TargetName, pending.TargetFallback, pending.QualityProfileId, System.Text.Json.JsonSerializer.Serialize(pending.Tags)));

        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsAdminAsync(HttpMethod.Delete, $"/integrations/arr/targets/{chosen}")).StatusCode);
        var orphan = await RequestRig.ReadAsync<RequestView>(await rig.AsUserAsync(advanced, HttpMethod.Get, $"/requests/{pending.Id}"));
        Assert.Equal(((Guid?)null, "HD", true), (orphan.TargetId, orphan.TargetName, orphan.TargetFallback));
        rig.Arr.Log.Clear();

        var approved = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = orphan.Version }));

        Assert.Equal((MediaRequestStatus.Sent, true, (int?)null, (IReadOnlyList<int>?)null), (approved.Status, approved.TargetFallback, approved.QualityProfileId, approved.Tags));
        var body = rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/movie");
        Assert.Equal((6, "[3]"), ((int)body["qualityProfileId"]!, body["tags"]!.ToJsonString()));
        Assert.Equal([(pending.Id, (Guid?)null)], (await rig.RowsAsync()).Select(r => (r.Id, r.TargetId)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_user_tag_is_created_once_and_reused(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync(tagUser: true);
        var user = await rig.UserAsync("Jürgen Müller", u => u.AutoApprove = true);
        var label = "snugshelf-jurgen-muller-" + user.ToString("N")[^8..];
        rig.Arr.Log.Clear();

        await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));

        Assert.Equal(["POST radarr.test/api/v3/tag", "POST radarr.test/api/v3/movie"], rig.Writes());
        Assert.Equal($$"""{"label":"{{label}}"}""", rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/tag").ToJsonString());
        Assert.Equal("[3,6]", rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/movie")["tags"]!.ToJsonString());

        rig.Arr.Log.Clear();
        await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("550")));
        Assert.Equal(["POST radarr.test/api/v3/movie"], rig.Writes());
        Assert.Equal("[3,6]", rig.Body(HttpMethod.Post, "radarr.test", "/api/v3/movie")["tags"]!.ToJsonString());
        Assert.Equal(["family", "4k", label], rig.Arr.TagsOf("radarr.test", "radarr").Labels);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_request_puts_the_title_on_the_watchlist_and_keeps_an_existing_entry(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        await rig.SonarrAsync();
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var visible = await rig.MovieItemAsync(movies, "550", Hd);
        var user = await rig.UserAsync("jane", u => u.CanRequest4K = true, movies);
        var added = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        await using (var db = await rig.ContextAsync())
        {
            db.WatchlistWishes.Add(new WatchlistWish { UserId = user, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1399", Title = "Old title", AddedAt = added });
            await db.SaveChangesAsync(Ct);
        }

        await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("550", is4K: true)));
        await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(false, 1)));

        await using var check = await rig.ContextAsync();
        var wishes = await check.WatchlistWishes.AsNoTracking().Where(w => w.UserId == user).OrderBy(w => w.CatalogueKey).ToListAsync(Ct);
        Assert.Equal([("1399", "Old title", added), ("603", "The Matrix", RequestRig.Start)], wishes.Select(w => (w.CatalogueKey, w.Title, w.AddedAt)));
        var state = await check.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user && s.ItemId == visible, Ct);
        Assert.Equal(RequestRig.Start, state.WatchlistAddedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_queue_record_shows_as_downloading_on_discover_and_arr_complete_with_a_local_version_turns_it_available(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var hidden = await rig.LibraryAsync(RequestRig.Movies);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true, movies);
        var other = await rig.UserAsync("other", u => u.AutoApprove = true);
        rig.Tmdb.Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}, {"id": 550, "title": "Fight Club"}]}""");
        var request = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        var foreign = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(other, Movie("550")));
        var scenario = rig.Scenario("radarr.test");
        scenario.Queue.Add(new JsonObject { ["id"] = 1, ["movieId"] = 9001, ["size"] = 1000, ["sizeleft"] = 580 });

        await rig.Sync.RunAsync(Ct);

        var discover = await RequestRig.ReadAsync<DiscoverView>(await rig.AsUserAsync(user, HttpMethod.Get, "/discover?category=movies&list=popular"));
        Assert.Equal((QualityState.Downloading, 0.42, QualityState.None), (discover.Items[0].Availability!.Standard.State, discover.Items[0].Availability!.Standard.Progress!.Value, discover.Items[0].Availability!.Uhd.State));
        Assert.Equal(QualityState.Requested, discover.Items[1].Availability!.Standard.State);
        var mine = await RequestRig.ReadAsync<RequestPage>(await rig.AsUserAsync(user, HttpMethod.Get, "/requests"));
        Assert.Equal([(request.Id, MediaRequestStatus.Sent, (double?)0.42)], mine.Items.Select(i => (i.Id, i.Status, i.Progress)));

        // *arr has the file and the movie is on the shelf: available, visible to the requester; the other title lies in a
        // library its requester cannot see.
        scenario.Queue.Clear();
        foreach (var movie in scenario.Movies)
            movie!["hasFile"] = true;
        await rig.MovieItemAsync(movies, "603", Hd);
        await rig.MovieItemAsync(hidden, "550", Hd);
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        var result = await rig.Sync.RunAsync(Ct);

        Assert.Equal(2, result.Available);
        var done = await RequestRig.ReadAsync<RequestView>(await rig.AsUserAsync(user, HttpMethod.Get, $"/requests/{request.Id}"));
        Assert.Equal((MediaRequestStatus.Available, (double?)null, true, rig.Clock.GetUtcNow()), (done.Status, done.Progress, done.VisibleToYou, done.AvailableAt!.Value));
        var notVisible = await RequestRig.ReadAsync<RequestView>(await rig.AsUserAsync(other, HttpMethod.Get, $"/requests/{foreign.Id}"));
        Assert.Equal((MediaRequestStatus.Available, false), (notVisible.Status, notVisible.VisibleToYou));
        Assert.Equal(radarr, (await rig.RowAsync(request.Id)).ServiceId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Requestable_titles_and_default_targets_count_only_active_request_backends(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var user = await rig.UserAsync("jane", u => u.CanRequest4K = true);
        async Task<(bool Requestable, bool Default, bool Default4K)> TitleAsync(string titleKind, string tmdbId)
        {
            var view = await RequestRig.ReadAsync<DiscoverTitleView>(await rig.AsUserAsync(user, HttpMethod.Get, $"/discover/{titleKind}/tmdb:{tmdbId}"));
            return (view.Requestable, view.Rights.HasDefaultTarget, view.Rights.HasDefault4KTarget);
        }

        Assert.Equal((false, false, false), await TitleAsync("movie", "603"));

        // A service without a target keeps the *arr backend inactive (decision 15); a 4K target of Radarr activates movies only.
        var radarr = await rig.InstanceAsync(ArrKind.Radarr, "radarr.test");
        await rig.InstanceAsync(ArrKind.Sonarr, "sonarr.test");
        Assert.Equal((false, false, false), await TitleAsync("movie", "603"));
        Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });

        Assert.Equal((true, false, true), await TitleAsync("movie", "603"));
        Assert.Equal((false, false, false), await TitleAsync("show", "1399"));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTarget), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(false, 1))));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTarget), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal(MediaRequestStatus.Pending, (await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603", is4K: true)))).Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_backend_without_advanced_options_sends_through_the_contract_and_an_inactive_one_changes_nothing(DatabaseKind kind)
    {
        var shop = new FakeRequestBackend();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => FakeRequestBackend.Register(s, shop));
        var (service, targets) = await rig.ShopServiceAsync(ExternalContentKinds.Movie, ExternalContentKinds.Series);
        var user = await rig.UserAsync("jane");

        Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.AdvancedUnsupported), await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:603", is4K = false, qualityProfileId = 6 })));
        // The series support requires an imdb id, TMDB gives the show a tvdb id only.
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTvdb), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(false, 1))));
        Assert.Empty(await rig.RowsAsync());
        var options = await RequestRig.ReadAsync<RequestOptions>(await rig.AsAdminAsync(HttpMethod.Get, "/requests/options?kind=movie&is4K=false"));
        var option = Assert.Single(options.Targets);
        Assert.Equal((targets[0], true, 0, 0, 0, (string?)null),
            (option.TargetId, option.IsDefault, option.QualityProfiles.Count, option.RootFolders.Count, option.AvailableTags.Count, option.Error));

        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        var sent = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }));
        Assert.Equal(MediaRequestStatus.Sent, sent.Status);
        var row = await rig.RowAsync(pending.Id);
        Assert.Equal(((Guid?)service, "entry-1"), (row.ServiceId, row.ExternalEntryKey));
        var context = Assert.Single(shop.Sent);
        Assert.Equal((pending.Id, "movie", "tmdb", "603", "standard", service, """{"shelf":"main"}""", (string?)null, user, "jane", false),
            (context.RequestId, context.ContentKind, context.CatalogueProviderId, context.CatalogueKey, context.Quality, context.Service.Id,
                context.TargetSettingsJson, context.OverridesJson, context.UserId, context.UserName, context.IsAnime));
        Assert.Equal(((IReadOnlyList<RequestSendSeason>?)null, 0, "Shop", "request-backend"),
            (context.Seasons, context.AlternateIds.Count, context.Service.Name, string.Join(',', context.Service.Points)));

        // A failure code of the backend is stored as it comes and raises the notice.
        shop.Outcome = RequestSendOutcome.Failed("shop_down", "The shop is closed.");
        var second = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("550")));
        var failed = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{second.Id}/approve", new { version = second.Version }));
        Assert.Equal((MediaRequestStatus.Failed, "shop_down"), (failed.Status, failed.FailureCode));
        Assert.Equal([second.Id.ToString("D")], await rig.NoticeScopesAsync());

        // Inactive: create, retry, approve and the resend answer or change nothing (decision 10).
        shop.Active = false;
        var approved = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Status, r.TargetId) = ("680", MediaRequestStatus.Approved, targets[0]));
        var waiting = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.TargetId) = ("13", targets[0]));
        var before = await rig.RowsAsync();
        var unavailable = (HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable);
        Assert.Equal(unavailable, await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal(unavailable, await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{second.Id}/retry")));
        Assert.Equal(unavailable, await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{waiting.Id}/approve", new { version = waiting.Version })));
        var requests = rig.Running.Host.Services.GetRequiredService<IRequestService>();
        Assert.Equal(MediaRequestStatus.Approved, await requests.ResendAsync(approved.Id, Ct));
        Assert.Equal(
            before.Select(r => (r.Id, r.Status, r.Version, r.FailureCode)),
            (await rig.RowsAsync()).Select(r => (r.Id, r.Status, r.Version, r.FailureCode)));
        Assert.Equal(2, shop.Sent.Count);
        var title = await RequestRig.ReadAsync<DiscoverTitleView>(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/movie/tmdb:603"));
        Assert.Equal((false, false), (title.Requestable, title.Rights.HasDefaultTarget));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Advanced_fields_are_packed_and_validated_by_the_target_backend(DatabaseKind kind)
    {
        var shop = new FakeRequestBackend { Advanced = true };
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => FakeRequestBackend.Register(s, shop));
        var (_, targets) = await rig.ShopServiceAsync(ExternalContentKinds.Movie);

        // A built-in backend's refusal code passes as it comes (only addon codes get the addon id prefix).
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:603", is4K = false, qualityProfileId = 13 })));
        var created = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, "/requests",
            new { kind = "movie", catalogueId = "tmdb:603", is4K = false, rootFolderPath = "/shelf", tags = new[] { 4 } }));

        Assert.Equal(["""{"qualityProfileId":13}""", """{"rootFolderPath":"/shelf","tags":[4]}"""], shop.Validated);
        Assert.Equal((MediaRequestStatus.Sent, (Guid?)targets[0], "/shelf", "[4]"),
            (created.Status, created.TargetId, created.RootFolderPath, System.Text.Json.JsonSerializer.Serialize(created.Tags)));
        Assert.Equal("""{"rootFolderPath":"/shelf","tags":[4]}""", Assert.Single(shop.Sent).OverridesJson);
        var option = Assert.Single((await RequestRig.ReadAsync<RequestOptions>(await rig.AsAdminAsync(HttpMethod.Get, "/requests/options?kind=movie"))).Targets);
        Assert.Equal([new ArrOption(1, "Any")], option.QualityProfiles);
        Assert.Equal(["/shelf"], option.RootFolders);
    }
}
