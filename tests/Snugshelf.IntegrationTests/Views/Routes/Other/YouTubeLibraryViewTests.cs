using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.IntegrationTests.YouTube;
using static Snugshelf.IntegrationTests.Views.Routes.Other.OtherJson;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary>
/// The YouTube library page, its pages and settings tab below <c>addon/snugshelf.youtube/</c> (VIEWS.md 8.2 and 8.3, D164): the
/// link prompt without a link, subscriptions with the bell toggle, the feed with the embed hand-over carrying <c>from</c>,
/// playlists, the pages of a channel and a playlist, the routes from before the addon and a YouTube that does not answer, all
/// live through <see cref="FakeYouTube"/>. Both providers.
/// </summary>
public sealed class YouTubeLibraryViewTests(PostgresFixture postgres)
{
    private const string ChannelA = YouTubeHosts.ChannelA;
    private const string AddonRoot = "addon/snugshelf.youtube/";
    private const string Unreachable = "YouTube antwortet gerade nicht. Versuch es später noch einmal.";

    private static readonly TimeSpan RealTimeGuard = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ViewScene Scene, Guid Library)> StartAsync(DatabaseKind kind, PostgresFixture postgres, FakeYouTube fake, bool client = true,
        Line? line = null)
    {
        var scene = await ViewScene.StartAsync(kind, postgres, s =>
        {
            YouTubeHosts.Configure(s, fake);
            if (line is not null)
                s.AddHttpClient(YouTubeBackend.HttpClientName).AddHttpMessageHandler(line.Handler);
        });
        var library = await YouTubeHosts.CreateLibraryAsync(scene.Host);
        if (client)
            await YouTubeHosts.ConfigureClientAsync(scene.Host);
        return (scene, library.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_link_the_page_hands_over_to_the_account_page_and_without_a_client_shows_the_admin_hint(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        var (scene, library) = await StartAsync(kind, postgres, fake, client: false);
        await using var _ = scene;

        var hint = (await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin))[KitCatalogue.Full];
        await YouTubeHosts.ConfigureClientAsync(scene.Host);
        var prompt = (await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin))[KitCatalogue.Full];
        var settings = (await scene.Kit.AssertRouteAsync(AddonRoot + "settings/youtube", scene.Admin))[KitCatalogue.Full];

        Assert.Equal(["link"], SectionIds(hint));
        Assert.Equal(("YouTube ist noch nicht eingerichtet", null), (Text(Section(hint, "link")["block"]!["props"]!["title"]), Section(hint, "link")["block"]!["action"]));
        var link = Section(prompt, "link")["block"]!;
        Assert.Equal(("YouTube-Konto verknüpfen", "handoff", "http://localhost/account/youtube"),
            (Text(link["props"]!["title"]), Text(link["action"]!["type"]), Text(link["action"]!["url"])));
        Assert.Equal(["Kein YouTube-Konto verknüpft.", "YouTube-Konto verknüpfen"], Texts(Section(settings, "account")));
        Assert.DoesNotContain(fake.Calls, c => !c.Url.Contains("oauth2", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_page_lists_subscriptions_with_the_bell_the_feed_with_from_and_the_playlists(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Kochkanal", ViewScene.Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Kochkanal", null, ("vidAAAAAAA1", "Pasta", ViewScene.Start.AddDays(-1)), ("vidAAAAAAA2", "Brot", ViewScene.Start.AddDays(-2)));
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Später", [new("vidAAAAAAA1", "Pasta", ViewScene.Start)]);
        var (scene, library) = await StartAsync(kind, postgres, fake);
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        var documents = await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin);
        var full = documents[KitCatalogue.Full];
        Assert.Equal(["subscriptions", "videos", "playlists"], SectionIds(full));

        var subscriptions = Section(full, "subscriptions");
        var channel = Assert.Single(subscriptions["data"]!["items"]!.AsArray())!;
        var bellUrl = $"/api/v1/youtube/libraries/{library}/channels/{ChannelA}/bell";
        Assert.Equal(("Kochkanal", true, $"{AddonRoot}library/{library}/channel/{ChannelA}", bellUrl, true, false),
            (Text(channel["title"]), channel["bell"]!.GetValue<bool>(), Text(channel["view"]!["route"]), Text(channel["view"]!["actions"]!["bellOn"]!["url"]),
             channel["view"]!["actions"]!["bellOn"]!["body"]!["on"]!.GetValue<bool>(), channel["view"]!["actions"]!["bellOff"]!["body"]!["on"]!.GetValue<bool>()));
        var bell = Assert.Single(Blocks(subscriptions["block"]), b => b["action"]?["type"]?.ToString() == "toggle")["action"]!;
        Assert.Equal(("bell", "setYouTubeChannelBell", "PUT", "view.actions.bellOn.url", "view.actions.bellOff.body.on"),
            (Text(bell["bind"]), Text(bell["on"]!["operation"]), Text(bell["on"]!["method"]), Text(bell["on"]!["url"]!["$bind"]), Text(bell["off"]!["body"]!["on"]!["$bind"])));

        var videos = Section(full, "videos");
        Assert.Equal(["Pasta", "Brot"], videos["data"]!["items"]!.AsArray().Select(e => Text(e!["title"])));
        var play = videos["block"]!["item"]!["children"]![0]!["action"]!;
        Assert.Equal(("youtube-embed", "videoId", library.ToString(), "feed"),
            (Text(play["engine"]), Text(play["params"]!["videoId"]!["$bind"]), Text(play["params"]!["libraryId"]), Text(play["params"]!["from"])));
        Assert.Equal("https://www.youtube.com/watch?v=vidAAAAAAA1", Text(videos["data"]!["items"]![0]!["view"]!["webUrl"]));
        var tv = Section(documents[KitCatalogue.Tv], "videos")["block"]!["item"]!["children"]![0]!["action"]!;
        Assert.Equal(("handoff", "view.webUrl"), (Text(tv["type"]), Text(tv["url"]!["$bind"])));

        var playlist = Assert.Single(Section(full, "playlists")["data"]!["items"]!.AsArray())!;
        Assert.Equal(("Später", $"{AddonRoot}library/{library}/playlist/PLmine"), (Text(playlist["title"]), Text(playlist["view"]!["route"])));

        using (var off = await scene.Host.SendAsync(HttpMethod.Put, bellUrl["/api/v1".Length..], channel["view"]!["actions"]!["bellOff"]!["body"], scene.Host.AdminId))
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var after = Section(await scene.Kit.GetAsync($"library/{library}", KitCatalogue.Full, scene.Admin), "subscriptions")["data"]!["items"]![0]!;
        Assert.False(after["bell"]!.GetValue<bool>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_and_playlist_sub_routes_carry_their_source_and_unknown_ones_are_404(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Kochkanal", ViewScene.Start.AddYears(-1))] };
        fake.Uploads[ChannelA] = [new("vidAAAAAAA1", "Pasta", ViewScene.Start.AddDays(-1))];
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Später", [new("vidAAAAAAA2", "Brot", ViewScene.Start), new("vidAAAAAAA3", "Weg", null)]);
        var (scene, library) = await StartAsync(kind, postgres, fake);
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        var channel = (await scene.Kit.AssertRouteAsync($"{AddonRoot}library/{library}/channel/{ChannelA}", scene.Admin))[KitCatalogue.Full];
        var playlist = (await scene.Kit.AssertRouteAsync($"{AddonRoot}library/{library}/playlist/PLmine", scene.Admin))[KitCatalogue.Full];
        var settings = (await scene.Kit.AssertRouteAsync(AddonRoot + "settings/youtube", scene.Admin))[KitCatalogue.Full];

        Assert.Equal("Kochkanal", Text(channel["title"]));
        Assert.Equal(["uploads"], SectionIds(channel));
        Assert.Equal($"channel:{ChannelA}", Text(Section(channel, "uploads")["block"]!["item"]!["children"]![0]!["action"]!["params"]!["from"]));
        Assert.Equal(["Pasta"], Section(channel, "uploads")["data"]!["items"]!.AsArray().Select(e => Text(e!["title"])));
        Assert.Equal("Später", Text(playlist["title"]));
        Assert.Equal(["entries"], SectionIds(playlist));
        Assert.Equal("playlist:PLmine", Text(Section(playlist, "entries")["block"]!["item"]!["children"]![0]!["action"]!["params"]!["from"]));
        Assert.Equal(["Brot"], Section(playlist, "entries")["data"]!["items"]!.AsArray().Select(e => Text(e!["title"])));
        Assert.Equal(["Verknüpft mit Mein Kanal.", "Verknüpfung lösen", "Zugriffe im Google-Konto verwalten"], Texts(Section(settings, "account")));

        foreach (var unknown in new[] { "other", $"channel/{YouTubeHosts.ChannelB}", "channel/nochannel", "playlist/PLforeign" })
        {
            using var response = await scene.Kit.SendAsync($"{AddonRoot}library/{library}/{unknown}", KitCatalogue.Full, scene.Admin.Auth);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_quota_stop_shows_the_quota_text_in_every_list(DatabaseKind kind)
    {
        var fake = new FakeYouTube { QuotaExceeded = true };
        var (scene, library) = await StartAsync(kind, postgres, fake);
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        var full = (await scene.Kit.AssertRouteAsync($"library/{library}", scene.Admin))[KitCatalogue.Full];

        const string quota = "Das tägliche YouTube-Kontingent dieses Servers ist aufgebraucht. Es wird um Mitternacht pazifischer Zeit zurückgesetzt.";
        Assert.All(["subscriptions", "videos", "playlists"], id => Assert.Equal(quota, Text(Section(full, id)["empty"]!["props"]!["title"])));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_routes_from_before_the_addon_are_not_found(DatabaseKind kind)
    {
        var (scene, library) = await StartAsync(kind, postgres, Filled());
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        foreach (var old in new[] { $"library/{library}/videos", $"library/{library}/channel/{ChannelA}", $"library/{library}/playlist/PLmine", "settings/youtube" })
        {
            using var response = await scene.Kit.SendAsync(old, KitCatalogue.Full, scene.Admin.Auth);
            var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
            Assert.Equal((old, HttpStatusCode.NotFound, "view.not_found"), (old, response.StatusCode, Text(problem["code"])));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_route_the_library_page_names_and_the_videos_page_resolve(DatabaseKind kind)
    {
        var (scene, library) = await StartAsync(kind, postgres, Filled());
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var page = await scene.Kit.GetAsync($"library/{library}", catalogue, scene.Admin);
            var named = Routes(page["sections"]).ToList();
            Assert.Equal([$"{AddonRoot}library/{library}/channel/{ChannelA}", $"{AddonRoot}library/{library}/playlist/PLmine"], named);
            foreach (var route in named.Append($"{AddonRoot}library/{library}/videos"))
                Assert.Equal(route, Text((await scene.Kit.GetAsync(route, catalogue, scene.Admin))["route"]));
        }
        var videos = (await scene.Kit.AssertRouteAsync($"{AddonRoot}library/{library}/videos", scene.Admin))[KitCatalogue.Full];
        Assert.Equal(["videos"], SectionIds(videos));
        Assert.Equal(["Pasta", "Brot"], Titles(videos, "videos"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_youtube_that_does_not_answer_shows_the_unreachable_text_and_the_lists_come_back_with_it(DatabaseKind kind)
    {
        var line = new Line();
        var (scene, library) = await StartAsync(kind, postgres, Filled(), line: line);
        await using var _ = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));

        var silence = line.Cut();
        var waiting = scene.Kit.GetAsync($"library/{library}", KitCatalogue.Full, scene.Admin);
        await silence.Arrived.WaitAsync(RealTimeGuard, Ct);
        // The addon's limit and the host's 5 second cut run on this clock, so the page has to come before the cut.
        scene.Time.Advance(TimeSpan.FromSeconds(4));
        var silent = await waiting.WaitAsync(RealTimeGuard, Ct);
        line.Restore();
        var back = await scene.Kit.GetAsync($"library/{library}", KitCatalogue.Full, scene.Admin);

        string[] lists = ["subscriptions", "videos", "playlists"];
        Assert.Equal(lists, SectionIds(silent));
        Assert.All(lists, id => Assert.Equal((Unreachable, 0),
            (Text(Section(silent, id)["empty"]!["props"]!["title"]), Section(silent, id)["data"]!["items"]!.AsArray().Count)));
        Assert.Equal(["Kochkanal"], Titles(back, "subscriptions"));
        Assert.Equal(["Pasta", "Brot"], Titles(back, "videos"));
        Assert.Equal(["Später"], Titles(back, "playlists"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_notifications_show_the_generic_line_while_youtube_does_not_answer(DatabaseKind kind)
    {
        var line = new Line();
        var fake = Filled();
        fake.Videos["vidAAAAAAA1"] = new FakeYouTube.Video("Pasta", ChannelA, "Kochkanal", ViewScene.Start.AddHours(-1));
        fake.Feed(ChannelA, "Kochkanal", null, ("vidAAAAAAA1", "Pasta", ViewScene.Start.AddHours(-1)));
        var (scene, _) = await StartAsync(kind, postgres, fake, line: line);
        await using var disposed = scene;
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));
        await YouTubeBackend.RunFeedsAsync(scene.Host);

        var silence = line.Cut();
        var waiting = scene.Kit.GetAsync("notifications", KitCatalogue.Full, scene.Admin);
        await silence.Arrived.WaitAsync(RealTimeGuard, Ct);
        scene.Time.Advance(TimeSpan.FromSeconds(3));
        var silent = await waiting.WaitAsync(RealTimeGuard, Ct);
        line.Restore();
        var back = await scene.Kit.GetAsync("notifications", KitCatalogue.Full, scene.Admin);

        Assert.Equal(["Neues Video von einem abonnierten Kanal"], Lines(silent));
        Assert.Equal(["Neues Video von Kochkanal: Pasta"], Lines(back));

        static IEnumerable<string> Lines(JsonObject document) =>
            Section(document, "notifications")["data"]!["items"]!.AsArray().Select(e => Text(e!["labels"]!["text"]));
    }

    /// <summary>One subscribed channel with two videos and one own playlist.</summary>
    private static FakeYouTube Filled()
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Kochkanal", ViewScene.Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Kochkanal", null, ("vidAAAAAAA1", "Pasta", ViewScene.Start.AddDays(-1)), ("vidAAAAAAA2", "Brot", ViewScene.Start.AddDays(-2)));
        fake.Uploads[ChannelA] = [new("vidAAAAAAA1", "Pasta", ViewScene.Start.AddDays(-1))];
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Später", [new("vidAAAAAAA1", "Pasta", ViewScene.Start)]);
        return fake;
    }

    private static IEnumerable<string> Titles(JsonObject document, string section) =>
        Section(document, section)["data"]!["items"]!.AsArray().Select(e => Text(e!["title"]));

    /// <summary>Every literal value of a property <c>route</c> below <paramref name="node"/>, in document order.</summary>
    private static IEnumerable<string> Routes(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => p is { Key: "route", Value: JsonValue route } ? [Text(route)] : Routes(p.Value)),
        JsonArray a => a.SelectMany(Routes),
        _ => [],
    };

    /// <summary>The line to YouTube and Google; while it is cut every request waits without an answer.</summary>
    private sealed class Line
    {
        private volatile FakeYouTube.Hold? _silence;

        public FakeYouTube.Hold Cut() => _silence = new FakeYouTube.Hold();

        public void Restore()
        {
            var silence = _silence;
            _silence = null;
            silence?.Release();
        }

        public DelegatingHandler Handler() => new Waiting(this);

        private sealed class Waiting(Line line) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (line._silence is { } silence)
                    await silence.PassAsync(cancellationToken);
                return await base.SendAsync(request, cancellationToken);
            }
        }
    }

    /// <summary>The visible texts of a settings section: text blocks and button labels in order.</summary>
    private static List<string> Texts(JsonNode section) =>
        [.. Blocks(section["block"]).Where(b => b["type"]?.ToString() is "text" or "button")
            .Select(b => Text(b["type"]!.ToString() == "text" ? b["props"]!["text"] : b["props"]!["label"]))];
}
