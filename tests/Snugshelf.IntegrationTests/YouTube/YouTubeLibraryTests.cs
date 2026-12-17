using System.Net;
using Snugshelf.Core.Data;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The library endpoints over the caller's link (D164 (3), (6)): live reads with bearer only, the memory caches, the
/// quota gate, subscriptions and bell, the feed cursor and inline feed fetches, uploads, playlists and the next video.
/// Both providers, fake clock.
/// </summary>
public sealed class YouTubeLibraryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, FakeYouTube Fake, Microsoft.Extensions.Time.Testing.FakeTimeProvider Clock, Guid Library, Guid User) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public string Path(string rest) => $"/youtube/libraries/{Library}{rest}";

        public async Task<T> GetAsync<T>(string rest) => await Host.ReadAsync<T>(await Host.SendAsync(HttpMethod.Get, Path(rest), userId: User));

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string rest, object? body = null) => Host.SendAsync(method, Path(rest), body, User);
    }

    private async Task<Scene> StartSceneAsync(DatabaseKind kind, FakeYouTube fake)
    {
        var clock = Clock();
        var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start.AddDays(-1));
        return new Scene(host, fake, clock, library.Id, user);
    }

    private static FakeYouTube Subscribed(params string[] channels) =>
        new() { Subscriptions = [.. channels.Select((c, i) => new FakeYouTube.Subscription(c, $"Kanal {i}", Start.AddYears(-1)))] };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Subscriptions_are_read_with_the_bearer_token_only_and_cached_for_ten_minutes(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelB, "Zebra", Start), new(ChannelA, "anker", Start)] };
        await using var scene = await StartSceneAsync(kind, fake);

        var first = await scene.GetAsync<YouTubeSubscriptionPage>("/channels");
        scene.Clock.Advance(TimeSpan.FromMinutes(9));
        await scene.GetAsync<YouTubeSubscriptionPage>("/channels");
        var cached = fake.DataCallsTo("subscriptions");
        scene.Clock.Advance(TimeSpan.FromMinutes(1));
        await scene.GetAsync<YouTubeSubscriptionPage>("/channels");

        Assert.Equal(
        [
            new YouTubeSubscriptionView(ChannelA, "anker", $"https://yt3.ggpht.com/{ChannelA}=s800", true),
            new YouTubeSubscriptionView(ChannelB, "Zebra", $"https://yt3.ggpht.com/{ChannelB}=s800", true),
        ], first.Items);
        Assert.False(first.Truncated);
        Assert.Equal((1, 2), (cached, fake.DataCallsTo("subscriptions")));
        Assert.All(fake.DataCalls, c => Assert.Equal("Bearer " + fake.AccessToken, c.Headers["Authorization"]));
        Assert.All(fake.DataCalls, c => Assert.False(c.Headers.ContainsKey("X-Goog-Api-Key")));
        Assert.Single(fake.Calls, c => c.Url == YouTubeApi.TokenUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_quota_stop_answers_409_and_sends_nothing_until_the_reset(DatabaseKind kind)
    {
        var fake = Subscribed(ChannelA);
        fake.QuotaExceeded = true;
        await using var scene = await StartSceneAsync(kind, fake);

        var stopped = await scene.SendAsync(HttpMethod.Get, "/playlists");
        var calls = fake.DataCalls.Count;
        fake.QuotaExceeded = false;
        var still = await scene.SendAsync(HttpMethod.Get, "/channels");
        var blocked = fake.DataCalls.Count;
        scene.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        var after = await scene.SendAsync(HttpMethod.Get, "/channels");

        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.QuotaExceeded), (stopped.StatusCode, await ItemHost.CodeAsync(stopped)));
        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.QuotaExceeded), (still.StatusCode, await ItemHost.CodeAsync(still)));
        Assert.Equal((1, 1, HttpStatusCode.OK), (calls, blocked, after.StatusCode));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_bell_works_only_for_a_subscribed_channel_and_shows_in_the_list(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind, Subscribed(ChannelA));

        var off = await scene.Host.ReadAsync<YouTubeSubscriptionView>(await scene.SendAsync(HttpMethod.Put, $"/channels/{ChannelA}/bell", new { on = false }));
        var twice = await scene.SendAsync(HttpMethod.Put, $"/channels/{ChannelA}/bell", new { on = false });
        var foreign = await scene.SendAsync(HttpMethod.Put, $"/channels/{ChannelB}/bell", new { on = false });
        var list = await scene.GetAsync<YouTubeSubscriptionPage>("/channels");

        Assert.Equal((ChannelA, false), (off.ChannelId, off.Bell));
        Assert.Equal(HttpStatusCode.OK, twice.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.NotSubscribed), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.False(Assert.Single(list.Items).Bell);
        Assert.Equal(1, await CountAsync(scene.Host, db => db.YouTubeChannelMutes));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feed_cursor_survives_a_feed_refresh_and_a_cold_cache_reads_twenty_feeds_inline(DatabaseKind kind)
    {
        var channels = Enumerable.Range(0, 30).Select(i => $"UC{i:D22}").ToArray();
        var fake = Subscribed([ChannelA, .. channels]);
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Eins", Start.AddHours(-3)), ("AAAAAAAAAA2", "Zwei", Start.AddHours(-2)), ("AAAAAAAAAA3", "Drei", Start.AddHours(-1)));
        foreach (var channel in channels)
            fake.Feed(channel, "K", null);
        await using var scene = await StartSceneAsync(kind, fake);

        var cold = await scene.GetAsync<YouTubeFeedPage>("/videos?limit=2");
        var inline = fake.FeedCalls.Count;
        var warm = await scene.GetAsync<YouTubeFeedPage>("/videos?limit=2");
        scene.Clock.Advance(TimeSpan.FromMinutes(31));
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA4", "Vier", Start), ("AAAAAAAAAA3", "Drei", Start.AddHours(-1)), ("AAAAAAAAAA2", "Zwei", Start.AddHours(-2)),
            ("AAAAAAAAAA1", "Eins", Start.AddHours(-3)));
        await scene.GetAsync<YouTubeFeedPage>("/videos?limit=2");
        var next = await scene.GetAsync<YouTubeFeedPage>($"/videos?limit=2&before={Uri.EscapeDataString(warm.NextBefore!)}");
        var invalid = await scene.SendAsync(HttpMethod.Get, "/videos?before=garbage");

        Assert.Equal((YouTubeLibraryService.InlineFeedFetches, true), (inline, cold.Partial));
        Assert.Equal(["AAAAAAAAAA3", "AAAAAAAAAA2"], warm.Items.Select(v => v.VideoId));
        Assert.False(warm.Partial);
        Assert.Equal(["AAAAAAAAAA1"], next.Items.Select(v => v.VideoId));
        Assert.Null(next.NextBefore);
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.CursorInvalid), (invalid.StatusCode, await ItemHost.CodeAsync(invalid)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playlists_skip_private_and_deleted_entries_and_uploads_are_newest_first_and_cached(DatabaseKind kind)
    {
        var fake = Subscribed(ChannelA);
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Später",
        [
            new("vid00000001", "Eins", Start.AddDays(-3)),
            new("vid00000002", "Privat", Start.AddDays(-2), "private"),
            new("vid00000003", "Gelöscht", null),
            new("vid00000004", "Zwei", Start.AddDays(-1)),
        ]);
        fake.Uploads[ChannelA] = [new("vid00000011", "Alt", Start.AddDays(-9)), new("vid00000012", "Neu", Start.AddDays(-1)), new("vid00000013", "Mitte", Start.AddDays(-5))];
        await using var scene = await StartSceneAsync(kind, fake);

        var playlists = await scene.GetAsync<YouTubePlaylistSummaryPage>("/playlists");
        var playlist = await scene.GetAsync<YouTubePlaylistDetail>("/playlists/PLmine");
        var foreign = await scene.SendAsync(HttpMethod.Get, "/playlists/PLforeign");
        var uploads = await scene.GetAsync<YouTubeChannelUploads>($"/channels/{ChannelA}/videos");
        scene.Clock.Advance(TimeSpan.FromMinutes(59));
        await scene.GetAsync<YouTubeChannelUploads>($"/channels/{ChannelA}/videos");
        var cachedItems = fake.DataCallsTo("playlistItems");
        scene.Clock.Advance(TimeSpan.FromMinutes(1));
        await scene.GetAsync<YouTubeChannelUploads>($"/channels/{ChannelA}/videos");
        var notSubscribed = await scene.SendAsync(HttpMethod.Get, $"/channels/{ChannelB}/videos");

        Assert.Equal([("PLmine", "Später", 4)], playlists.Items.Select(p => (p.PlaylistId, p.Title, p.ItemCount)));
        Assert.Equal([("vid00000001", 0), ("vid00000004", 1)], playlist.Items.Select(v => (v.VideoId, v.Position!.Value)));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.PlaylistNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal(["vid00000012", "vid00000013", "vid00000011"], uploads.Items.Select(v => v.VideoId));
        Assert.Equal(("Kanal 0", true, null), (uploads.Title, uploads.Bell, uploads.NextPage));
        Assert.Equal((2, 3), (cachedItems, fake.DataCallsTo("playlistItems")));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.NotSubscribed), (notSubscribed.StatusCode, await ItemHost.CodeAsync(notSubscribed)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Next_skips_watched_videos_follows_playlist_positions_and_ends_with_204(DatabaseKind kind)
    {
        var fake = Subscribed(ChannelA);
        fake.Feed(ChannelA, "Werkstatt", null, ("vid00000005", "Fünf", Start.AddHours(-1)), ("vid00000004", "Vier", Start.AddHours(-2)), ("vid00000003", "Drei", Start.AddHours(-3)));
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Liste", [new("vid00000001", "Eins", Start), new("vid00000002", "Zwei", Start), new("vid00000001", "Eins", Start)]);
        await using var scene = await StartSceneAsync(kind, fake);
        Assert.Equal(HttpStatusCode.OK, (await scene.SendAsync(HttpMethod.Put, "/videos/vid00000004/state", new { watched = true })).StatusCode);

        var fromFeed = await scene.GetAsync<YouTubeVideoView>("/videos/vid00000005/next?from=feed");
        var feedEnd = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000003/next?from=feed");
        var notInFeed = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000009/next?from=feed");
        var fromPlaylist = await scene.GetAsync<YouTubeVideoView>("/videos/vid00000001/next?from=playlist:PLmine&position=0");
        var playlistEnd = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000001/next?from=playlist:PLmine&position=2");
        var unsubscribed = await scene.SendAsync(HttpMethod.Get, $"/videos/vid00000005/next?from=channel:{ChannelB}");
        var foreignPlaylist = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000005/next?from=playlist:PLforeign");
        var invalid = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000005/next?from=elsewhere");

        Assert.Equal(("vid00000003", false), (fromFeed.VideoId, fromFeed.Watched));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (feedEnd.StatusCode, notInFeed.StatusCode));
        Assert.Equal(("vid00000002", 1), (fromPlaylist.VideoId, fromPlaylist.Position));
        Assert.Equal(HttpStatusCode.NoContent, playlistEnd.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.SourceNotFound), (unsubscribed.StatusCode, await ItemHost.CodeAsync(unsubscribed)));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.SourceNotFound), (foreignPlaylist.StatusCode, await ItemHost.CodeAsync(foreignPlaylist)));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.SourceInvalid), (invalid.StatusCode, await ItemHost.CodeAsync(invalid)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Next_in_a_channel_reads_the_uploads_and_a_video_needs_a_reachable_source(DatabaseKind kind)
    {
        var fake = Subscribed(ChannelA);
        fake.Uploads[ChannelA] = [new("vid00000013", "Neu", Start.AddDays(-1)), new("vid00000012", "Mitte", Start.AddDays(-2)), new("vid00000011", "Alt", Start.AddDays(-3))];
        fake.Videos["vid00000013"] = new FakeYouTube.Video("Neu", ChannelA, "Werkstatt", Start.AddDays(-1));
        fake.Videos["vid00000099"] = new FakeYouTube.Video("Fremd", ChannelB, "Fremd", Start);
        await using var scene = await StartSceneAsync(kind, fake);
        Assert.Equal(HttpStatusCode.OK, (await scene.SendAsync(HttpMethod.Put, "/videos/vid00000012/state", new { watched = true, positionSeconds = 30 })).StatusCode);

        var next = await scene.GetAsync<YouTubeVideoView>($"/videos/vid00000013/next?from=channel:{ChannelA}");
        var video = await scene.GetAsync<YouTubeVideoView>("/videos/vid00000013");
        var foreign = await scene.SendAsync(HttpMethod.Get, "/videos/vid00000099");
        var badState = await scene.SendAsync(HttpMethod.Put, "/videos/vid00000013/state", new { positionSeconds = -1 });

        Assert.Equal("vid00000011", next.VideoId);
        Assert.Equal(("Neu", "Werkstatt", false, null), (video.Title, video.ChannelTitle, video.Watched, video.PositionSeconds));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.VideoNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.StateInvalid), (badState.StatusCode, await ItemHost.CodeAsync(badState)));
        await using var db = await scene.Host.ContextAsync();
        var state = await db.YouTubeVideoStates.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("vid00000012", 30, Start), (state.VideoId, state.PositionSeconds, state.UpdatedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_link_the_library_answers_its_state_and_the_reads_409(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake, Clock());
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var stranger = await UserAsync(host);

        var view = await host.ReadAsync<YouTubeLibraryView>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}", userId: user));
        var videos = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/videos", userId: user);
        var hidden = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}", userId: stranger);

        Assert.Equal(new YouTubeLibraryView(library.Id, "YouTube", false, "none", null, null), view);
        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.NotLinked), (videos.StatusCode, await ItemHost.CodeAsync(videos)));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.LibraryNotFound), (hidden.StatusCode, await ItemHost.CodeAsync(hidden)));
        Assert.Empty(fake.Calls);
    }
}
