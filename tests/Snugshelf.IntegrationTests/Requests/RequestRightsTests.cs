using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Rights, effective role, quotas with an injected clock, the request options and who may read, cancel or decide a request
/// (D146, work package "Rights", "Quota", "Visibility"), on both providers.
/// </summary>
public sealed class RequestRightsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Movie(string tmdbId, bool is4K = false) => new { kind = "movie", catalogueId = "tmdb:" + tmdbId, is4K };

    private static object Show(params int[] seasons) => new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rights_follow_the_user_row_and_the_effective_role(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, target) = await rig.RadarrAsync();
        await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        var none = await rig.UserAsync("none", u => u.CanRequest = false);
        var standard = await rig.UserAsync("standard");
        var guest = await rig.UserAsync("guest", u => (u.IsGuest, u.CanRequest4K, u.AutoApprove) = (true, true, true));
        rig.Arr.Log.Clear();

        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden), await RequestRig.ProblemAsync(await rig.CreateAsync(none, Movie("603"))));
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden), await RequestRig.ProblemAsync(await rig.CreateAsync(standard, Movie("603", is4K: true))));
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden), await RequestRig.ProblemAsync(await rig.CreateAsync(guest, Movie("603"))));
        foreach (var advanced in new object[]
                 {
                     new { kind = "movie", catalogueId = "tmdb:603", is4K = false, targetId = target },
                     new { kind = "movie", catalogueId = "tmdb:603", is4K = false, qualityProfileId = 6 },
                     new { kind = "movie", catalogueId = "tmdb:603", is4K = false, rootFolderPath = "/movies" },
                     new { kind = "movie", catalogueId = "tmdb:603", is4K = false, tags = new[] { 3 } },
                 })
        {
            Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.AdvancedForbidden), await RequestRig.ProblemAsync(await rig.CreateAsync(standard, advanced)));
        }
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.AdvancedForbidden),
            await RequestRig.ProblemAsync(await rig.AsUserAsync(standard, HttpMethod.Get, "/requests/options?kind=movie")));
        Assert.Empty(await rig.RowsAsync());

        // An admin has every right and auto-approves, without any flag on the row.
        var admin = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, "/requests", Movie("603", is4K: true)));
        Assert.Equal((MediaRequestStatus.Sent, (Guid?)null), (admin.Status, (await rig.RowAsync(admin.Id)).DecidedByUserId));

        // An API key of the admin row is no admin (D138): it has that row's user rights.
        var apiKey = TestAuth.ApiKey(rig.AdminId);
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden), await RequestRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/requests", apiKey, Movie("550"))));
        await using (var db = await rig.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == rig.AdminId, Ct);
            row.CanRequest = true;
            await db.SaveChangesAsync(Ct);
        }
        var byKey = await RequestRig.ReadAsync<RequestView>(await rig.SendAsync(HttpMethod.Post, "/requests", apiKey, Movie("550")));
        Assert.Equal(MediaRequestStatus.Pending, byKey.Status);
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden),
            await RequestRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, "/requests?scope=all", apiKey)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Options_list_live_profiles_roots_and_tags_per_target_and_never_a_url_or_key(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, standard) = await rig.RadarrAsync();
        var other = await rig.TargetAsync(radarr, new { name = "Archive", qualityProfileId = 9, rootFolderPath = "/movies", tags = new[] { 5 } });
        var down = await rig.InstanceAsync(ArrKind.Radarr, "radarrdown.test");
        var offline = await rig.TargetAsync(down, new { name = "Offline", qualityProfileId = 6, rootFolderPath = "/movies" });
        await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        rig.Arr.DownHosts["radarrdown.test"] = true;
        var advanced = await rig.UserAsync("adv", u => u.CanRequestAdvanced = true);
        rig.Arr.Log.Clear();

        var response = await rig.AsUserAsync(advanced, HttpMethod.Get, "/requests/options?kind=movie&is4K=false");
        var text = await response.Content.ReadAsStringAsync(Ct);
        var options = await RequestRig.ReadAsync<RequestOptions>(response);

        Assert.DoesNotContain("http", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(FakeArrHandler.ApiKey, text, StringComparison.Ordinal);
        Assert.Equal([(standard, "HD", true, (string?)null), (other, "Archive", false, null), (offline, "Offline", false, "arr.unreachable")],
            options.Targets.Select(t => (t.TargetId, t.Name, t.IsDefault, t.Error)));
        var hd = options.Targets[0];
        Assert.Equal((6, "/movies", "[3]"), (hd.QualityProfileId, hd.RootFolderPath, System.Text.Json.JsonSerializer.Serialize(hd.Tags)));
        Assert.Equal([new ArrOption(6, "HD-1080p"), new ArrOption(9, "Ultra-HD")], hd.QualityProfiles);
        Assert.Equal(["/movies"], hd.RootFolders);
        Assert.Equal([new ArrOption(3, "family"), new ArrOption(5, "4k")], hd.AvailableTags);
        Assert.Equal(0, options.Targets[2].QualityProfiles.Count + options.Targets[2].RootFolders.Count + options.Targets[2].AvailableTags.Count);
        Assert.Equal(1, rig.Arr.Log.Count(r => r.Host == "radarr.test" && r.Path == "/api/v3/qualityprofile"));

        var uhd = await RequestRig.ReadAsync<RequestOptions>(await rig.AsUserAsync(advanced, HttpMethod.Get, "/requests/options?kind=movie&is4K=true"));
        Assert.Equal(["UHD"], uhd.Targets.Select(t => t.Name));
        Assert.Empty((await RequestRig.ReadAsync<RequestOptions>(await rig.AsUserAsync(advanced, HttpMethod.Get, "/requests/options?kind=show"))).Targets);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_show_quota_counts_requested_seasons_of_the_window_in_counted_statuses(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.SonarrAsync();
        var user = await rig.UserAsync("jane", u => (u.ShowQuotaLimit, u.ShowQuotaDays) = (3, 7));
        // Declined and failed requests and one older than the window never count.
        await rig.AddRowAsync(user, r => (r.Kind, r.CatalogueKey, r.Seasons, r.Status) = (DiscoverKind.Show, "77", [1, 2, 3], MediaRequestStatus.Declined));
        await rig.AddRowAsync(user, r => (r.Kind, r.CatalogueKey, r.Seasons, r.Status) = (DiscoverKind.Show, "78", [1, 2, 3], MediaRequestStatus.Failed));
        await rig.AddRowAsync(user, r => (r.Kind, r.CatalogueKey, r.Seasons, r.Status, r.CreatedAt) =
            (DiscoverKind.Show, "79", [1, 2, 3], MediaRequestStatus.Available, RequestRig.Start.AddDays(-7)));

        Assert.Equal([1, 2], (await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(1, 2)))).Seasons);
        var refused = await rig.CreateAsync(user, Show(3, 4));
        var problem = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(RequestErrors.QuotaExceeded, problem, StringComparison.Ordinal);
        Assert.Contains("leaves 1", problem, StringComparison.Ordinal);
        Assert.Equal([3], (await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(3)))).Seasons);
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.QuotaExceeded), await RequestRig.ProblemAsync(await rig.CreateAsync(user, Show(4))));

        // Seven days after the first two requests they leave the window.
        rig.Clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal([4], (await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Show(4)))).Seasons);
        var detail = await RequestRig.ReadAsync<DiscoverTitleView>(await rig.AsUserAsync(user, HttpMethod.Get, "/discover/show/tmdb:1399"));
        Assert.Equal(2, detail.Rights.ShowQuotaRemaining);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_requests_at_the_quota_boundary_give_one_success(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("jane", u => (u.MovieQuotaLimit, u.MovieQuotaDays) = (1, 30));

        var answers = await Task.WhenAll(rig.CreateAsync(user, Movie("603")), rig.CreateAsync(user, Movie("550")));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.QuotaExceeded), await RequestRig.ProblemAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict)));
        Assert.Single(await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_see_cancel_and_list_only_their_own_requests_and_admins_all(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var owner = await rig.UserAsync("owner");
        var stranger = await rig.UserAsync("stranger");
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(owner, Movie("603")));
        var sent = await rig.AddRowAsync(owner, r => (r.CatalogueKey, r.Status, r.CreatedAt) = ("550", MediaRequestStatus.Sent, RequestRig.Start.AddMinutes(-1)));

        Assert.Equal((HttpStatusCode.NotFound, RequestErrors.NotFound), await RequestRig.ProblemAsync(await rig.AsUserAsync(stranger, HttpMethod.Get, $"/requests/{pending.Id}")));
        Assert.Equal((HttpStatusCode.NotFound, RequestErrors.NotFound), await RequestRig.ProblemAsync(await rig.AsUserAsync(stranger, HttpMethod.Delete, $"/requests/{pending.Id}")));
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.AsUserAsync(stranger, HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.AsUserAsync(owner, HttpMethod.Post, $"/requests/{pending.Id}/decline", new { version = 0 })).StatusCode);
        Assert.Equal((HttpStatusCode.Forbidden, RequestErrors.Forbidden), await RequestRig.ProblemAsync(await rig.AsUserAsync(owner, HttpMethod.Get, "/requests?scope=all")));
        Assert.Empty((await RequestRig.ReadAsync<RequestPage>(await rig.AsUserAsync(stranger, HttpMethod.Get, "/requests"))).Items);
        var mine = await RequestRig.ReadAsync<RequestPage>(await rig.AsUserAsync(owner, HttpMethod.Get, "/requests?scope=mine"));
        Assert.Equal((string.Join(",", pending.Id, sent.Id), 2), (string.Join(",", mine.Items.Select(i => i.Id)), mine.Total));
        Assert.Equal((HttpStatusCode.NotFound, RequestErrors.NotFound), await RequestRig.ProblemAsync(await rig.AsUserAsync(owner, HttpMethod.Get, $"/requests/{Guid.CreateVersion7()}")));

        // The owner cancels a pending request but not a sent one; an admin cancels any, never touching *arr.
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.InvalidState), await RequestRig.ProblemAsync(await rig.AsUserAsync(owner, HttpMethod.Delete, $"/requests/{sent.Id}")));
        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsUserAsync(owner, HttpMethod.Delete, $"/requests/{pending.Id}")).StatusCode);
        rig.Arr.Log.Clear();
        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsAdminAsync(HttpMethod.Delete, $"/requests/{sent.Id}")).StatusCode);
        Assert.Empty(rig.Arr.Log);
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal([(pending.Id, "pending"), (pending.Id, "cancelled"), (sent.Id, "cancelled")], rig.Events.Select(e => (e.RequestId, e.Status)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_pages_by_50_newest_first_with_the_total_and_the_status_filter(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var user = await rig.UserAsync("jane");
        var rows = new List<Guid>();
        for (var i = 0; i < 51; i++)
        {
            var index = i;
            rows.Add((await rig.AddRowAsync(user, r => (r.CatalogueKey, r.CreatedAt, r.Status) =
                ((1000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture), RequestRig.Start.AddMinutes(index), index % 2 == 0 ? MediaRequestStatus.Pending : MediaRequestStatus.Declined))).Id);
        }

        var first = await RequestRig.ReadAsync<RequestPage>(await rig.AsAdminAsync(HttpMethod.Get, "/requests?scope=all"));
        var second = await RequestRig.ReadAsync<RequestPage>(await rig.AsAdminAsync(HttpMethod.Get, "/requests?scope=all&page=2"));
        var declined = await RequestRig.ReadAsync<RequestPage>(await rig.AsAdminAsync(HttpMethod.Get, "/requests?scope=all&status=declined"));

        Assert.Equal((50, 51, 1, rows[50]), (first.Items.Count, first.Total, first.Page, first.Items[0].Id));
        Assert.Equal((rows[0].ToString(), 51, 2), (string.Join(",", second.Items.Select(i => i.Id)), second.Total, second.Page));
        Assert.Equal((25, 25), (declined.Items.Count, declined.Total));
        Assert.All(declined.Items, i => Assert.Equal(MediaRequestStatus.Declined, i.Status));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Get, "/requests?page=0")));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Get, "/requests?status=lost")));
    }
}
