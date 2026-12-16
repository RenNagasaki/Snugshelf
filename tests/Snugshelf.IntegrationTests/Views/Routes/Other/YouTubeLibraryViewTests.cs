using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.IntegrationTests.YouTube;
using static Snugshelf.IntegrationTests.Views.Routes.Other.OtherJson;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary>
/// The YouTube library page (VIEWS.md 8.2, plans T11 and T14): follow form, channels, the videos over
/// <c>listYouTubeVideos</c> with the watched toggle on <c>view.actions</c>, the embed hand-over and, without the engine, the
/// hand-off to the video's YouTube page bound to <c>view.webUrl</c> (plan T15). Both providers.
/// </summary>
public sealed class YouTubeLibraryViewTests(PostgresFixture postgres)
{
    private static async Task<(ViewScene Scene, Guid Library)> StartAsync(DatabaseKind kind, PostgresFixture postgres, FakeYouTube fake)
    {
        var scene = await ViewScene.StartAsync(kind, postgres,
            s => s.AddHttpClient(YouTubeApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => fake));
        var library = await YouTubeHosts.CreateLibraryAsync(scene.Host);
        return (scene, library.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_page_lists_followed_channels_and_videos_toggles_watched_and_plays_through_the_embed(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        fake.Feed(YouTubeHosts.ChannelA, "Kochkanal", null,
            ("vidAAAAAAA1", "Pasta", ViewScene.Start.AddDays(-1)),
            ("vidAAAAAAA2", "Brot", ViewScene.Start.AddDays(-2)));
        var (scene, library) = await StartAsync(kind, postgres, fake);
        await using var _ = scene;
        await YouTubeHosts.FollowAsync(scene.Host, scene.Host.AdminId, library, YouTubeHosts.ChannelA);
        await YouTubeHosts.FetchFeedsAsync(scene.Host);

        var documents = await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin);
        var full = documents[KitCatalogue.Full];
        Assert.Equal(["follow", "channels", "videos"], SectionIds(full));
        Assert.Equal("YouTube", Text(full["title"]));

        var follow = Section(full, "follow")["block"]!["action"]!;
        Assert.Equal(("followYouTubeChannels", "POST", $"/api/v1/youtube/libraries/{library}/channels"),
            (Text(follow["operation"]), Text(follow["method"]), Text(follow["url"])));

        var channels = Section(full, "channels");
        Assert.Equal(("YouTubeChannelView", "listYouTubeChannels", $"/api/v1/youtube/libraries/{library}/channels"),
            (Text(channels["data"]!["model"]), Text(channels["data"]!["source"]!["operation"]), Text(channels["data"]!["source"]!["url"])));
        var followed = Assert.Single(channels["data"]!["items"]!.AsArray())!;
        Assert.Equal(("Kochkanal", $"/api/v1/youtube/libraries/{library}/channels/{YouTubeHosts.ChannelA}"),
            (Text(followed["title"]), Text(followed["view"]!["actions"]!["unfollow"]!["url"])));
        var unfollow = Assert.Single(Blocks(channels["block"]), b => b["action"]?["operation"]?.ToString() == "unfollowYouTubeChannel")["action"]!;
        Assert.Equal(("DELETE", "view.actions.unfollow.url"), (Text(unfollow["method"]), Text(unfollow["url"]!["$bind"])));
        Assert.Equal(("Nicht mehr folgen", "Seine Videos erscheinen hier dann nicht mehr, auch die Benachrichtigungen dazu fallen weg.", "Nicht mehr folgen", true),
            (Text(unfollow["confirm"]!["title"]), Text(unfollow["confirm"]!["message"]), Text(unfollow["confirm"]!["confirmLabel"]),
             unfollow["confirm"]!["destructive"]!.GetValue<bool>()));

        var videos = Section(full, "videos");
        Assert.Equal(("listYouTubeVideos", $"/api/v1/youtube/libraries/{library}/videos?limit=30"),
            (Text(videos["data"]!["source"]!["operation"]), Text(videos["data"]!["source"]!["url"])));
        var entries = videos["data"]!["items"]!.AsArray();
        Assert.Equal(["Pasta", "Brot"], entries.Select(e => Text(e!["title"])));
        Assert.Equal("Kochkanal", Text(entries[0]!["labels"]!["subtitle"]).Split(" · ")[0]);
        var state = $"/api/v1/youtube/libraries/{library}/videos/vidAAAAAAA1/state";
        var actions = entries[0]!["view"]!["actions"]!;
        Assert.Equal((state, true, state, false),
            (Text(actions["watched"]!["url"]), actions["watched"]!["body"]!["watched"]!.GetValue<bool>(),
             Text(actions["unwatched"]!["url"]), actions["unwatched"]!["body"]!["watched"]!.GetValue<bool>()));

        var template = videos["block"]!["item"]!;
        var card = template["children"]![0]!;
        Assert.Equal(("itemCard", "title", "labels.subtitle", "view.poster", "watched", "labels.unavailable"),
            (Text(card["type"]), Text(card["props"]!["title"]!["$bind"]), Text(card["props"]!["subtitle"]!["$bind"]), Text(card["props"]!["image"]!["$bind"]),
             Text(card["props"]!["watched"]!["$bind"]), Text(card["props"]!["badge"]!["$bind"])));
        var play = card["action"]!;
        Assert.Equal(("engine", "youtube-embed", "videoId", library.ToString()),
            (Text(play["type"]), Text(play["engine"]), Text(play["params"]!["videoId"]!["$bind"]), Text(play["params"]!["libraryId"])));
        var toggle = template["children"]![1]!["action"]!;
        Assert.Equal(("toggle", "watched"), (Text(toggle["type"]), Text(toggle["bind"])));
        Assert.Equal(("setYouTubeVideoState", "PUT", "view.actions.watched.url", "view.actions.watched.body.watched"),
            (Text(toggle["on"]!["operation"]), Text(toggle["on"]!["method"]), Text(toggle["on"]!["url"]!["$bind"]), Text(toggle["on"]!["body"]!["watched"]!["$bind"])));
        Assert.Equal(("setYouTubeVideoState", "PUT", "view.actions.unwatched.url", "view.actions.unwatched.body.watched"),
            (Text(toggle["off"]!["operation"]), Text(toggle["off"]!["method"]), Text(toggle["off"]!["url"]!["$bind"]), Text(toggle["off"]!["body"]!["watched"]!["$bind"])));

        Assert.Equal(["https://www.youtube.com/watch?v=vidAAAAAAA1", "https://www.youtube.com/watch?v=vidAAAAAAA2"],
            entries.Select(e => Text(e!["view"]!["webUrl"])));
        var tvVideos = Section(documents[KitCatalogue.Tv], "videos");
        var tv = tvVideos["block"]!["item"]!["children"]![0]!["action"]!;
        Assert.Equal(("handoff", "view.webUrl", "Abspielen"), (Text(tv["type"]), Text(tv["url"]!["$bind"]), Text(tv["label"])));
        Assert.Equal(["https://www.youtube.com/watch?v=vidAAAAAAA1", "https://www.youtube.com/watch?v=vidAAAAAAA2"],
            tvVideos["data"]!["items"]!.AsArray().Select(e => Text(e!["view"]!["webUrl"])));
        Assert.Empty(Actions(documents[KitCatalogue.Tv], "engine"));
        Assert.Equal("engine", Text(Section(documents[KitCatalogue.Apple], "videos")["block"]!["item"]!["children"]![0]!["action"]!["type"]));

        using (var watched = await scene.Host.SendAsync(HttpMethod.Put, state["/api/v1".Length..], actions["watched"]!["body"], scene.Host.AdminId))
            Assert.Equal(HttpStatusCode.OK, watched.StatusCode);
        var after = Section(await scene.Kit.GetAsync($"library/{library}", KitCatalogue.Full, scene.Admin), "videos")["data"]!["items"]!.AsArray();
        Assert.Equal([true, false], after.Select(e => e!["watched"]!.GetValue<bool>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_channels_the_page_shows_empty_states_and_unknown_sub_routes_are_404(DatabaseKind kind)
    {
        var (scene, library) = await StartAsync(kind, postgres, new FakeYouTube());
        await using var _ = scene;

        var full = (await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin))[KitCatalogue.Full];
        Assert.Equal("Du folgst hier noch keinem Kanal.", Text(Section(full, "channels")["empty"]!["props"]!["title"]));
        Assert.Empty(Section(full, "channels")["data"]!["items"]!.AsArray());
        Assert.Equal("Noch keine Videos.", Text(Section(full, "videos")["empty"]!["props"]!["title"]));

        var older = (await scene.Kit.AssertRouteAsync($"library/{library}/videos", scene.Admin))[KitCatalogue.Full];
        Assert.Equal(["videos"], SectionIds(older));

        using var unknown = await scene.Kit.SendAsync($"library/{library}/other", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
}
