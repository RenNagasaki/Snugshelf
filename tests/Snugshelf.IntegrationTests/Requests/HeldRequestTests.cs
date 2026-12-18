using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// <c>POST /requests</c>, approve and retry against titles a Sonarr/Radarr instance already holds (D148, work package
/// "Acceptance criteria"), with held rows seeded directly while the library sync stays frozen, on both providers.
/// </summary>
public sealed class HeldRequestTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (int? W, int? H) Hd = (1920, 1080);

    private static object Movie(string tmdbId, bool is4K = false) => new { kind = "movie", catalogueId = "tmdb:" + tmdbId, is4K };

    private static object Show(params int[] seasons) => new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons };

    private static ArrLibraryEntry Held(Guid instance, int entryId, DiscoverKind kind, string? tmdbId, int profile, string? tvdbId = null, List<int>? seasons = null) => new()
    {
        ArrInstanceId = instance, EntryId = entryId, Kind = kind, TmdbId = tmdbId, TvdbId = tvdbId, QualityProfileId = profile, HeldSeasons = seasons,
        SyncedAt = RequestRig.Start,
    };

    private static async Task HoldAsync(RequestRig rig, params ArrLibraryEntry[] rows)
    {
        await using var db = await rig.ContextAsync();
        db.ArrLibraryEntries.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_movie_is_a_duplicate_without_an_arr_call_unless_it_is_present_and_does_not_block_4K(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var (radarr, _) = await rig.RadarrAsync();
        var radarr4K = await rig.InstanceAsync(ArrKind.Radarr, "radarr4k.test");
        var uhd = await rig.TargetAsync(radarr4K, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies", searchOnAdd = false });
        var user = await rig.UserAsync("jane", u => (u.AutoApprove, u.CanRequest4K, u.AutoApprove4K) = (true, true, true));
        await rig.MovieItemAsync(movies, "603", Hd);
        await HoldAsync(rig, Held(radarr, 31, DiscoverKind.Movie, "603", 6), Held(radarr, 32, DiscoverKind.Movie, "550", 6));
        rig.Arr.Log.Clear();

        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("550"))));
        Assert.Empty(rig.Arr.Log);
        Assert.Empty(await rig.RowsAsync());

        var uhdRequest = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("550", is4K: true)));

        Assert.Equal((MediaRequestStatus.Sent, uhd, true), (uhdRequest.Status, uhdRequest.TargetId, uhdRequest.Is4K));
        Assert.Equal(["POST radarr4k.test/api/v3/movie"], rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Held_seasons_drop_after_present_seasons_and_a_show_held_completely_is_a_duplicate(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var shows = await rig.LibraryAsync(RequestRig.Shows);
        var (sonarr, _) = await rig.SonarrAsync();
        var user = await rig.UserAsync("joe");
        await HoldAsync(rig, Held(sonarr, 41, DiscoverKind.Show, "1399", 4, tvdbId: "121361", seasons: [1]));
        rig.Arr.Log.Clear();

        var created = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(1, 2)));

        Assert.Equal((MediaRequestStatus.Pending, "2"), (created.Status, string.Join(",", created.Seasons!)));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(1))));
        Assert.Empty(rig.Arr.Log);

        // A season present locally drops first, so present and held answers already available.
        await rig.ShowItemAsync(shows, "1399", (1, 1, [Hd]), (1, 2, [Hd]));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(1))));

        // A row Sonarr has without a TMDB id is matched by the TVDB id.
        await HoldAsync(rig, Held(sonarr, 42, DiscoverKind.Show, null, 4, tvdbId: "121361", seasons: [3]));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(2, 3))));
        Assert.Equal([created.Id], (await rig.RowsAsync()).Select(r => r.Id));
        Assert.Empty(rig.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_title_the_shared_instance_holds_in_4K_makes_standard_create_approve_and_retry_already_available(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, standardTarget) = await rig.RadarrAsync();
        await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        await HoldAsync(rig, Held(radarr, 31, DiscoverKind.Movie, "603", 9), Held(radarr, 32, DiscoverKind.Movie, "550", 9));
        var pending = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Title, r.TargetId) = ("550", "Fight Club", standardTarget));
        var failed = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Title, r.TargetId, r.Status) = ("550", "Fight Club", standardTarget, MediaRequestStatus.Failed));
        rig.Arr.Log.Clear();

        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Movie("603"))));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version })));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.AlreadyAvailable),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/retry")));

        Assert.Empty(rig.Arr.Log);
        Assert.Equal(
            [(pending.Id, MediaRequestStatus.Pending), (failed.Id, MediaRequestStatus.Failed)],
            (await rig.RowsAsync()).OrderBy(r => r.Status).Select(r => (r.Id, r.Status)));
    }
}
