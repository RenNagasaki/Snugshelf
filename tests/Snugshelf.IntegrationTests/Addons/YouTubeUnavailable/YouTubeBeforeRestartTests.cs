using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;

/// <summary>
/// ADDONS.md 4.3 for <c>snugshelf.youtube</c> between disabling it and the restart: operations, library type, timers and
/// jobs go on, everything that reads the availability follows at once. Both providers.
/// </summary>
public sealed class YouTubeBeforeRestartTests(PostgresFixture postgres)
{
    private const string NewVideo = "AAAAAAAAAA2";

    private static async Task<List<string>> ReadsAsync(YouTubeOffScene scene)
    {
        var answers = new List<string>();
        foreach (var (name, _, url) in scene.Operations().Where(o => o.Method == HttpMethod.Get))
        {
            var query = name == "getNextYouTubeVideo" ? "?from=feed" : "";
            var answer = await scene.AnswerAsync(HttpMethod.Get, url + query, user: url == "/youtube/settings" ? null : scene.User);
            Assert.True(answer.Status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"{name}: {answer.Status} {answer.Body}");
            answers.Add($"{name} {answer.Status} {answer.Body}");
        }
        return answers;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_operations_answer_and_write_as_before(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var before = await ReadsAsync(scene);
        Assert.Equal(10, before.Count);

        await scene.SetEnabledAsync(false);

        Assert.True((bool)(await scene.GetAsync("/addons"))["restartPending"]!);
        Assert.Equal(before, await ReadsAsync(scene));
        await scene.AnswerAsync(HttpMethod.Put, $"/youtube/libraries/{scene.Library}/channels/{ChannelB}/bell", new { on = true }, scene.User, HttpStatusCode.OK);
        await scene.AnswerAsync(HttpMethod.Put, $"/youtube/libraries/{scene.Library}/videos/{YouTubeOffScene.VideoA}/state", new { watched = true }, scene.User,
            HttpStatusCode.OK);
        Assert.Empty(await YouTubeBackend.MutesAsync(scene.Host));
        Assert.Equal([YouTubeOffScene.VideoA, YouTubeOffScene.VideoB], (await StatesAsync(scene.Host)).Select(s => s.ExternalId));
        Assert.Equal("/account/youtube", await LinkAsync(scene.Host, scene.User));
        await scene.AnswerAsync(HttpMethod.Delete, "/youtube/account", user: scene.User, expected: HttpStatusCode.NoContent);
        Assert.Empty(await scene.TablesAsync(scene.User));
        Assert.Single(scene.Fake.Calls, c => c.Url == FakeYouTube.RevokeUrl);
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_library_stays_its_page_is_the_core_default_and_notifications_are_hidden_until_enabled_again(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var kit = await ViewTestKit.CreateAsync(scene.Host.Host, scene.Host.Client, TestAuth.Admin(scene.Host.AdminId));
        var reader = new KitUser(scene.User, Admin: false);
        var route = $"library/{scene.Library}";
        var videos = $"addon/{AddonFixtures.YouTubeId}/library/{scene.Library}/videos";
        var own = await SectionsAsync(kit, route, reader);
        Assert.DoesNotContain("grid", own);
        Assert.Equal(1, (await BoxAsync(scene.Host, scene.User)).Unread);

        await scene.SetEnabledAsync(false);

        var library = Assert.Single((await scene.GetAsync("/libraries", scene.User)).AsArray())!;
        Assert.Equal((scene.Library, true), ((Guid)library["id"]!, (bool)library["typeAvailable"]!));
        Assert.Equal(["movies", "shows", "clips", "youtube"], (await scene.GetAsync("/library-types"))["types"]!.AsArray().Select(t => (string)t!["name"]!));
        Assert.Equal(["grid"], await SectionsAsync(kit, route, reader));
        foreach (var gone in new[] { videos, $"addon/{AddonFixtures.YouTubeId}/settings/youtube" })
            Assert.Equal((gone, HttpStatusCode.NotFound), (gone, await StatusAsync(kit, gone, reader)));
        var hidden = await BoxAsync(scene.Host, scene.User);
        Assert.Equal((0, 0), (hidden.Items.Count, hidden.Unread));

        await scene.SetEnabledAsync(true);

        Assert.Equal(own, await SectionsAsync(kit, route, reader));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(kit, videos, reader));
        Assert.Equal(1, (await BoxAsync(scene.Host, scene.User)).Unread);
        scene.AssertNoSecretLogged();
    }

    private static async Task<List<string>> SectionsAsync(ViewTestKit kit, string route, KitUser user) =>
        [.. (await kit.AssertRouteAsync(route, user, "en"))[KitCatalogue.Full]["sections"]!.AsArray().Select(s => (string)s!["id"]!)];

    private static async Task<HttpStatusCode> StatusAsync(ViewTestKit kit, string route, KitUser user)
    {
        using var response = await kit.SendAsync(route, KitCatalogue.Full, user.Auth);
        return response.StatusCode;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feed_timer_still_queues_the_job_which_records_new_videos_without_a_notification(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        await scene.SetEnabledAsync(false);
        // Past the 30 minutes a feed stays cached, so the run has to ask for it again.
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(31));
        scene.Fake.Feed(ChannelA, "Werkstatt", null, (NewVideo, "Neu", Start.AddMinutes(10)), (YouTubeOffScene.VideoA, "Regal bauen", Start.AddHours(-1)));
        scene.Fake.ClearCalls();

        scene.Clock.Advance(TimeSpan.FromMinutes(1));
        var job = await scene.WaitForFeedJobsAsync(2);

        Assert.Equal((JobState.Succeeded, null), (job.State, job.Error));
        Assert.Equal(2, scene.Fake.FeedCalls.Count);
        Assert.Contains(NewVideo, (await YouTubeBackend.SeenAsync(scene.Host)).Select(v => v.VideoId));
        Assert.Equal([(scene.User, "yt:" + YouTubeOffScene.VideoA)], await NotifiedAsync(scene.Host));
        scene.AssertNoSecretLogged();
    }
}
