using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>The Discover, request and recommendation rows of ADDONS.md 9.2 with <c>snugshelf.tmdb</c> off at the start. Both databases.</summary>
public sealed class TmdbOffDiscoverTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Discover_operations_answer_409_the_views_drop_their_entries_and_stored_entries_stay(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        await scene.RestartAsync(tmdb: false, nfo: true);

        await CatalogueOff.AssertOperationsAsync(scene);
        await CatalogueOff.AssertStoredEntriesAsync(scene);
        await CatalogueOff.AssertViewsAsync(scene);
        await CatalogueOff.AssertPosterIsDeliveredAsync(scene);

        Assert.Empty((await scene.RowsAsync()).ChangesSince(before));
        await CatalogueOff.AssertLibraryTitleCanBeRecommendedAsync(scene);
        Assert.Empty(scene.TmdbCalls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Approve_and_retry_go_on_from_the_stored_request_and_the_sync_keeps_it_without_a_title_lookup(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.RestartAsync(tmdb: false, nfo: true);
        scene.Arr.Log.Clear();

        foreach (var request in new[] { scene.PendingMovie, scene.PendingShow })
        {
            var version = (long)(await scene.JsonAsync($"/requests/{request}"))["version"]!;
            var approved = await scene.Host.ReadAsync<RequestView>(await scene.Host.SendAsync(HttpMethod.Post, $"/requests/{request}/approve", new { version }));
            Assert.Equal(MediaRequestStatus.Sent, approved.Status);
        }
        var retried = await scene.Host.ReadAsync<RequestView>(await scene.Host.SendAsync(HttpMethod.Post, $"/requests/{scene.FailedMovie}/retry"));

        Assert.Equal((MediaRequestStatus.Sent, null), (retried.Status, retried.FailureCode));
        Assert.Equal(["POST radarr.test/api/v3/movie", "POST sonarr.test/api/v3/series", "POST radarr.test/api/v3/movie"],
            scene.Arr.Log.Where(r => r.Method == HttpMethod.Post && r.Path is "/api/v3/movie" or "/api/v3/series").Select(r => $"{r.Method} {r.Host}{r.Path}"));

        var sent = await scene.RowsAsync();
        // The daily lookup of the unaired season is due from here on.
        await scene.RestartAsync(tmdb: false, nfo: true, () => scene.Clock.Advance(TimeSpan.FromDays(2)));
        await using (var db = await scene.Host.ContextAsync())
        {
            var show = await db.MediaRequests.AsNoTracking().SingleAsync(r => r.Id == scene.PendingShow, Ct);
            Assert.True(RequestSyncRules.NeedsAiredRefresh(show, scene.Clock.GetUtcNow(), TimeSpan.FromDays(1)));
        }
        var result = await scene.Host.Host.Services.GetRequiredService<RequestSync>().RunAsync(Ct);

        Assert.Equal((0, 0, 0), (result.Resent, result.Available, result.Failed));
        Assert.Empty(result.InstancesFailed);
        Assert.Empty((await scene.RowsAsync()).ChangesSince(sent));
        Assert.Empty(scene.TmdbCalls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_episode_air_check_only_moves_its_date(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.RestartAsync(tmdb: false, nfo: true);
        var (before, notifications) = (await scene.RowsAsync(), await NotificationsAsync(scene));

        Assert.Equal(new() { ["shows"] = 0, ["episodes"] = 0, ["notifications"] = 0, ["catalogue-missing"] = 1 }, await AirCheckAsync(scene));

        await using var db = await scene.Host.ContextAsync();
        Assert.Equal(DateOnly.FromDateTime(TmdbNfoScene.Start.UtcDateTime), await db.ServerSettings.Select(s => s.EpisodeAirCheckedThrough).SingleAsync(Ct));
        Assert.Equal(notifications, await NotificationsAsync(scene));
        Assert.Empty((await scene.RowsAsync()).ChangesSince(before, stamps: true));
        Assert.Empty(scene.TmdbCalls);
    }

    /// <summary>The control of the test above: with TMDB the two shows on the watchlist are asked and one has an episode in the same window.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_tmdb_the_same_air_check_reports_the_episode(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);

        Assert.Equal(new() { ["shows"] = 2, ["episodes"] = 1, ["notifications"] = 1 }, await AirCheckAsync(scene));
    }

    private static async Task<Dictionary<string, long>> AirCheckAsync(TmdbNfoScene scene)
    {
        var queued = await scene.Host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.EpisodeAirCheck), Ct);
        return JsonSerializer.Deserialize<Dictionary<string, long>>((await scene.Host.WaitForJobAsync(queued.JobId)).Result!)!;
    }

    private static async Task<List<Guid>> NotificationsAsync(TmdbNfoScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.UserNotifications.OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(Ct);
    }
}
