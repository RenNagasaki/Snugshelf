using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Kinds;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.Metadata.Items;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Triggers;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// ADDONS.md 9.2, row "Libraries of a disabled library type", with the bundled <c>snugshelf.video</c> disabled before the
/// start. Both providers.
/// </summary>
public sealed class VideoLibrariesUnavailableTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (HttpStatusCode, string) TypeUnavailable = (HttpStatusCode.Conflict, "library.type_unavailable");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_lose_the_video_libraries_and_items_and_admins_see_the_libraries_marked(DatabaseKind kind)
    {
        var (first, scene) = await VideoScene.StartAsync(kind, postgres);
        var before = await VideoScene.StoredAsync(first, scene.Reader);
        await using var host = await first.RestartWithVideoAsync(false, VideoScene.Services);

        var userList = await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries", userId: scene.Reader));
        var adminList = await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries"));
        Assert.Equal([("Films", true)], userList.Select(l => (l.Name, l.TypeAvailable)));
        Assert.Equal([("Clips", false), ("Films", true), ("Movies", false), ("Shows", false)], adminList.Select(l => (l.Name, l.TypeAvailable)));
        var types = await host.JsonAsync("/library-types");
        Assert.Equal(["youtube", TestLibraryTypes.Films, TestLibraryTypes.Serien, TestLibraryTypes.Schnipsel],
            types["types"]!.AsArray().Select(t => (string)t!["name"]!));

        foreach (var library in scene.VideoLibraries)
        {
            Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await host.ProblemAsync(HttpMethod.Get, $"/libraries/{library}", userId: scene.Reader));
            Assert.False((await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}"))).TypeAvailable);
        }
        foreach (var item in scene.VideoItems)
        {
            Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await host.ProblemAsync(HttpMethod.Get, $"/items/{item}", userId: scene.Reader));
            Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await host.ProblemAsync(HttpMethod.Get, $"/items/{item}"));
        }
        foreach (var user in new Guid?[] { scene.Reader, null })
        {
            var listed = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items", userId: user));
            Assert.Equal([scene.Film], listed.Items.Select(i => i.Id));
            var found = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=heat", userId: user));
            Assert.Empty(found.Items);
        }

        var after = await VideoScene.StoredAsync(host, scene.Reader);
        Assert.Equal(before.Items, after.Items);
        Assert.Equal(before.States, after.States);
        Assert.Equal(6, after.Items.Count);
        Assert.Equal(new[] { (scene.Movie, true, (int?)null), (scene.Episode, false, 80) }.OrderBy(s => s.Item1), after.States.OrderBy(s => s.Item));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_views_list_the_video_libraries_only_for_admins_with_an_empty_core_grid_and_no_sub_routes(DatabaseKind kind)
    {
        var (host, scene) = await VideoScene.StartDisabledAsync(kind, postgres);
        await using var _ = host;
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        var admin = new KitUser(host.AdminId, Admin: true);
        var reader = new KitUser(scene.Reader, Admin: false);

        Assert.Equal([$"library/{scene.Films}"], LibraryRoutes(await kit.GetAsync("root", KitCatalogue.Full, reader, "en")));
        Assert.Equal(new[] { $"library/{scene.Films}", $"library/{scene.Movies}", $"library/{scene.Shows}" }.Order(StringComparer.Ordinal),
            LibraryRoutes(await kit.GetAsync("root", KitCatalogue.Full, admin, "en")).Where(r => r != $"library/{scene.Clips}").Order(StringComparer.Ordinal));

        foreach (var (library, name) in new[] { (scene.Movies, "Movies"), (scene.Shows, "Shows") })
        {
            var document = (await kit.AssertRouteAsync($"library/{library}", admin, "en"))[KitCatalogue.Full];
            Assert.Equal(name, (string)document["title"]!);
            var grid = Assert.Single(document["sections"]!.AsArray())!;
            Assert.Equal("grid", (string)grid["id"]!);
            Assert.Empty(grid["data"]!["items"]!.AsArray());
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(kit, $"library/{library}/shelf", admin));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(kit, $"library/{library}", reader));
        }
        foreach (var item in scene.VideoItems)
            Assert.Equal((item, HttpStatusCode.NotFound), (item, await StatusAsync(kit, $"item/{item}", admin)));
    }

    private static List<string> LibraryRoutes(JsonObject root)
    {
        var routes = new List<string>();
        Collect(root["sections"], routes);
        return [.. routes.Where(r => r.StartsWith("library/", StringComparison.Ordinal)).Distinct()];
    }

    private static void Collect(JsonNode? node, List<string> routes)
    {
        if (node is JsonObject item)
        {
            if (item["route"] is JsonValue value && value.TryGetValue<string>(out var route))
                routes.Add(route);
            foreach (var (_, child) in item)
                Collect(child, routes);
        }
        else if (node is JsonArray list)
        {
            foreach (var child in list)
                Collect(child, routes);
        }
    }

    private static async Task<HttpStatusCode> StatusAsync(ViewTestKit kit, string route, KitUser user)
    {
        using var response = await kit.SendAsync(route, KitCatalogue.Full, user.Auth);
        return response.StatusCode;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_refresh_preview_and_edit_of_every_video_library_answer_409_and_enqueue_nothing(DatabaseKind kind)
    {
        var (host, scene) = await VideoScene.StartDisabledAsync(kind, postgres);
        await using var _ = host;
        var jobsBefore = await JobsAsync(host, scene);

        foreach (var library in scene.VideoLibraries)
        {
            foreach (var action in new[] { "scan", "refresh", "trickplay" })
                Assert.Equal((action, TypeUnavailable), (action, await host.ProblemAsync(HttpMethod.Post, $"/libraries/{library}/{action}")));
            Assert.Equal(TypeUnavailable, await host.ProblemAsync(HttpMethod.Post, "/jobs", new { kind = JobKinds.Scan, libraryId = library }));
            Assert.Equal(TypeUnavailable, await host.ProblemAsync(HttpMethod.Put, $"/libraries/{library}", new { name = "Renamed" }));
        }

        Assert.Equal(jobsBefore, await JobsAsync(host, scene));
        using var films = await host.SendAsync(HttpMethod.Post, $"/libraries/{scene.Films}/scan");
        Assert.Equal(HttpStatusCode.Accepted, films.StatusCode);
    }

    private static async Task<int> JobsAsync(ItemHost host, VideoScene scene)
    {
        await using var db = await host.ContextAsync();
        var libraries = scene.VideoLibraries;
        return await db.Jobs.CountAsync(j => j.TargetId != null && libraries.Contains(j.TargetId.Value), Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Queued_jobs_on_a_video_library_succeed_without_work_and_the_scan_schedule_skips_it(DatabaseKind kind)
    {
        var (host, scene) = await VideoScene.StartDisabledAsync(kind, postgres);
        await using var _ = host;
        var before = await VideoScene.StoredAsync(host, scene.Reader);
        // With its files gone a scan that did work would mark the items missing.
        Directory.Delete(Path.Combine(host.Db.Root, "media", "movies"), recursive: true);
        var scheduler = host.Host.Services.GetRequiredService<IJobScheduler>();

        foreach (var library in scene.VideoLibraries)
        {
            foreach (var request in (JobRequest[])
            [
                JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, library, new ScanJobParameters(null, ScanTriggers.Manual)),
                new JobRequest(JobKinds.MetadataRefresh, JobTargetTypes.Library, library),
                JobRequest.Create(JobKinds.Trickplay, JobTargetTypes.Library, library, new TrickplayJobParameters()),
            ])
            {
                var enqueued = await scheduler.EnqueueAsync(request, Ct);
                Assert.Equal((request.Kind, """{"typeUnavailable":1}"""), (request.Kind, (await host.WaitForJobAsync(enqueued.JobId)).Result));
            }
        }
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(0, await db.MediaFiles.CountAsync(f => f.MissingSince != null, Ct));
            await db.Jobs.ExecuteDeleteAsync(Ct);
            await db.Libraries.ExecuteUpdateAsync(s => s.SetProperty(l => l.ScanSchedule, "* * * * *"), Ct);
        }
        var now = DateTimeOffset.UtcNow;
        await host.Host.Services.GetRequiredService<ScanTriggerService>()
            .SyncAsync(host.Host.Services.GetRequiredService<SnugshelfSettings>(), TimeZoneInfo.Utc, now.AddMinutes(-5), now, Ct);

        await using (var db = await host.ContextAsync())
            Assert.Equal([(Guid?)scene.Films], await db.Jobs.Where(j => j.Kind == JobKinds.Scan).Select(j => j.TargetId).ToListAsync(Ct));
        Assert.Equal(before.Items, (await VideoScene.StoredAsync(host, scene.Reader)).Items);
    }
}
