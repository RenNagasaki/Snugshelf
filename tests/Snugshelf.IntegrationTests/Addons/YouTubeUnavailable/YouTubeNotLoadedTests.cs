using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Addons.VideoUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Server.Tests;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;

/// <summary>
/// ADDONS.md 9.2, row "YouTube (D164)", with the bundled <c>snugshelf.youtube</c> not loaded at the start, and the server
/// after enabling it again. Both providers.
/// </summary>
public sealed class YouTubeNotLoadedTests(PostgresFixture postgres)
{
    private const string Prefs = "/users/me/notification-prefs";

    private static readonly (HttpStatusCode, string?) TypeUnavailable = (HttpStatusCode.Conflict, "library.type_unavailable");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, NotLoaded> Reasons()
    {
        var data = new TheoryData<DatabaseKind, NotLoaded>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            foreach (var reason in Enum.GetValues<NotLoaded>())
                data.Add(kind, reason);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Every_operation_answers_404_the_callback_redirects_and_no_row_changes(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var before = await scene.StoredAsync();

        await scene.RestartWithoutAsync(reason);

        foreach (var (name, method, url) in scene.Operations())
        {
            var admin = await scene.AnswerAsync(method, url);
            Assert.Equal((name, HttpStatusCode.NotFound, "addon.not_found"), (name, admin.Status, admin.Code));
            if (url == "/youtube/settings")
                continue;
            var user = await scene.AnswerAsync(method, url, user: scene.User);
            Assert.Equal((name, HttpStatusCode.NotFound, "addon.not_found"), (name, user.Status, user.Code));
        }
        var callback = await scene.CallbackAsync();
        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube?linkError=youtube.oauth_failed"), (callback.Status, callback.Location));
        Assert.Equal(before, await scene.StoredAsync());
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Timers_and_housekeeping_pass_without_a_call_a_job_or_a_changed_row(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var before = await scene.StoredAsync();
        var store = await scene.StoreRowsAsync();
        var jobs = await scene.JobsAsync();
        await scene.RestartWithoutAsync();

        // Past the first run of both timers (1 and 15 minutes) and the second of the feed timer.
        scene.Clock.Advance(TimeSpan.FromMinutes(32));
        var first = await YouTubeBackend.RunRetentionAsync(scene.Host);
        var after = await scene.StoredAsync();
        var jobsAfter = await scene.JobsAsync();
        // Far past the 30 and 180 days of the addon's own retention, which pauses with it.
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(200));
        var late = await YouTubeBackend.RunRetentionAsync(scene.Host);

        Assert.Equal(before, after);
        Assert.Equal((0L, 0L), (first, late));
        Assert.Equal(store, await scene.StoreRowsAsync());
        Assert.Equal(jobs, jobsAfter);
        Assert.Empty((await scene.JobsAsync()).Except(jobs));
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_feed_job_queued_before_the_start_fails_without_a_handler_and_without_a_call(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var before = await scene.StoredAsync();
        var job = new Job { Kind = YouTubeBackend.FeedsJobKind, State = JobState.Queued, CreatedAt = scene.Clock.GetUtcNow().AddSeconds(1) };

        await scene.RestartWithoutAsync(whileStopped: db => db.Jobs.Add(job));
        var ended = await scene.WaitForFeedJobsAsync(2);

        Assert.Equal((job.Id, JobState.Failed, "jobs.no_handler"), (ended.Id, ended.State, ended.Error));
        Assert.Equal(before, await scene.StoredAsync());
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_library_is_gone_for_users_and_an_admin_sees_it_marked_with_an_empty_core_grid(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var kit = await ViewTestKit.CreateAsync(scene.Host.Host, scene.Host.Client, TestAuth.Admin(scene.Host.AdminId));
        var reader = new KitUser(scene.User, Admin: false);
        var route = $"library/{scene.Library}";
        Assert.Contains(route, (await kit.GetAsync("root", KitCatalogue.Full, reader, "en")).ToJsonString(), StringComparison.Ordinal);

        await scene.RestartWithoutAsync();
        var admin = new KitUser(scene.Host.AdminId, Admin: true);
        kit = kit.On(scene.Host.Host, scene.Host.Client);

        Assert.Empty((await scene.GetAsync("/libraries", scene.User)).AsArray());
        var listed = Assert.Single((await scene.GetAsync("/libraries")).AsArray())!;
        Assert.Equal((scene.Library, "youtube", false), ((Guid)listed["id"]!, (string)listed["type"]!, (bool)listed["typeAvailable"]!));
        Assert.Equal(["movies", "shows", "clips"], (await scene.GetAsync("/library-types"))["types"]!.AsArray().Select(t => (string)t!["name"]!));
        var hidden = await scene.AnswerAsync(HttpMethod.Get, $"/libraries/{scene.Library}", user: scene.User);
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), (hidden.Status, hidden.Code));
        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, $"/libraries/{scene.Library}/scan", null), (HttpMethod.Post, $"/libraries/{scene.Library}/refresh", null),
            (HttpMethod.Put, $"/libraries/{scene.Library}", new { name = "Renamed" }),
        })
        {
            var refused = await scene.AnswerAsync(method, url, body);
            Assert.Equal((url, TypeUnavailable), (url, (refused.Status, refused.Code)));
        }

        Assert.DoesNotContain(route, (await kit.GetAsync("root", KitCatalogue.Full, reader, "en")).ToJsonString(), StringComparison.Ordinal);
        var document = (await kit.AssertRouteAsync(route, admin, "en"))[KitCatalogue.Full];
        Assert.Equal("YouTube", (string)document["title"]!);
        var grid = Assert.Single(document["sections"]!.AsArray())!;
        Assert.Equal("grid", (string)grid["id"]!);
        Assert.Empty(grid["data"]!["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(kit, route, reader));
        var addon = $"addon/{AddonFixtures.YouTubeId}/";
        foreach (var gone in new[]
        {
            route + "/shelf", $"{addon}library/{scene.Library}/videos", $"{addon}library/{scene.Library}/channel/{YouTubeHosts.ChannelA}",
            $"{addon}library/{scene.Library}/playlist/{YouTubeOffScene.OwnPlaylist}", addon + "settings/youtube",
        })
            Assert.Equal((gone, HttpStatusCode.NotFound), (gone, await StatusAsync(kit, gone, admin)));
        Assert.DoesNotContain("settings/youtube", (await kit.GetAsync("settings", KitCatalogue.Full, admin, "en")).ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }

    private static async Task<HttpStatusCode> StatusAsync(ViewTestKit kit, string route, KitUser user)
    {
        using var response = await kit.SendAsync(route, KitCatalogue.Full, user.Auth);
        return response.StatusCode;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stored_notifications_and_their_switch_are_left_out_and_kept_for_later(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        await scene.AnswerAsync(HttpMethod.Put, Prefs, new { off = new[] { YouTubeBackend.NotificationKind } }, scene.User, HttpStatusCode.OK);
        var kit = await ViewTestKit.CreateAsync(scene.Host.Host, scene.Host.Client, TestAuth.Admin(scene.Host.AdminId));

        await scene.RestartWithoutAsync();
        var box = await scene.GetAsync("/notifications", scene.User);
        var prefs = await scene.GetAsync(Prefs, scene.User);
        var changed = (await scene.AnswerAsync(HttpMethod.Put, Prefs, new { off = new[] { NotificationKinds.EpisodeAired } }, scene.User, HttpStatusCode.OK)).Json;
        await kit.On(scene.Host.Host, scene.Host.Client).AssertRouteAsync("notifications", new KitUser(scene.User, Admin: false), "en");
        await scene.RestartEnabledAsync();
        var boxAgain = await scene.GetAsync("/notifications", scene.User);
        var prefsAgain = await scene.GetAsync(Prefs, scene.User);

        Assert.Equal((0, 0), (box["items"]!.AsArray().Count, (int)box["unread"]!));
        Assert.DoesNotContain(YouTubeBackend.NotificationKind, Strings(prefs["kinds"]));
        Assert.Empty(Strings(prefs["off"]));
        Assert.Equal([NotificationKinds.EpisodeAired], Strings(changed["off"]));
        var entry = Assert.Single(boxAgain["items"]!.AsArray())!;
        Assert.Equal((YouTubeBackend.NotificationKind, "Regal bauen", 1), ((string)entry["kind"]!, (string?)entry["title"], (int)boxAgain["unread"]!));
        Assert.Equal([NotificationKinds.EpisodeAired, YouTubeBackend.NotificationKind], Strings(prefsAgain["off"]));
    }

    private static List<string> Strings(JsonNode? array) => [.. array!.AsArray().Select(e => (string)e!)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_export_still_holds_the_account_rows_and_states_without_a_token(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        const string url = "/users/me/export?scope=full";
        var before = await scene.GetAsync(url, scene.User);

        await scene.RestartWithoutAsync();
        var export = await scene.GetAsync(url, scene.User);

        var rows = export["addons"]![AddonFixtures.YouTubeId]!["user"]!.AsObject();
        Assert.Equal("Mein Kanal", (string)rows["link"]!["title"]!);
        Assert.Equal([YouTubeHosts.ChannelB], rows["mutes"]!.AsObject().Select(m => m.Key));
        Assert.Equal(before["addons"]!.ToJsonString(), export["addons"]!.ToJsonString());
        Assert.Equal([YouTubeOffScene.VideoB], YouTubeBackend.ExportedStates(export).Select(s => (string)s!["videoId"]!));
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Enabled_again_the_same_rows_serve_the_account_and_the_library_without_a_new_consent(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var before = await scene.StoredAsync();
        var libraryUrl = $"/youtube/libraries/{scene.Library}";
        var account = await scene.GetAsync("/youtube/account", scene.User);
        await scene.RestartWithoutAsync();

        await scene.RestartEnabledAsync();

        Assert.Equal(before, await scene.StoredAsync());
        Assert.Equal((LinkStates.Active, "Mein Kanal"), ((string)account["state"]!, (string)account["channelTitle"]!));
        Assert.Equal(account.ToJsonString(), (await scene.GetAsync("/youtube/account", scene.User)).ToJsonString());
        var library = Assert.Single((await scene.GetAsync("/libraries", scene.User)).AsArray())!;
        Assert.Equal((scene.Library, true), ((Guid)library["id"]!, (bool)library["typeAvailable"]!));
        Assert.Empty(scene.Fake.Calls);

        var channels = (await scene.GetAsync(libraryUrl + "/channels", scene.User))["items"]!.AsArray();
        Assert.Equal([("Garten", false), ("Werkstatt", true)], channels.Select(c => ((string)c!["title"]!, (bool)c["bell"]!)));
        var videos = (await scene.GetAsync(libraryUrl + "/videos", scene.User))["items"]!.AsArray();
        Assert.Equal([(YouTubeOffScene.VideoA, false), (YouTubeOffScene.VideoB, true)],
            videos.Select(v => ((string)v!["videoId"]!, (bool)v["watched"]!)).Order());
        var token = Assert.Single(scene.Fake.Calls, c => c.Url == FakeYouTube.TokenUrl);
        Assert.Contains("grant_type=refresh_token", token.Body, StringComparison.Ordinal);
        var run = await YouTubeBackend.RunFeedsAsync(scene.Host);
        Assert.Equal((1L, 0L, 0L, 0L), (run["links"], run["failed"], run["new-videos"], run["notifications"]));
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_server_with_an_empty_bundle_starts_and_offers_no_library_type(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await AddonFixtures.StartAsync(db, s => s.UseFirstPartyBundle(TestFirstPartyBundle.Empty));

        var types = await host.JsonAsync("/library-types");
        var created = await host.ProblemAsync(HttpMethod.Post, "/libraries", new { name = "YouTube", type = "youtube", folders = Array.Empty<string>() });
        var libraries = await host.JsonAsync("/libraries");
        await host.StopAsync();

        Assert.Empty(types["types"]!.AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, created.Status);
        Assert.Empty(libraries.AsArray());
    }
}
