using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>Following (D155 (i), (q)): ids and channel URLs, handles only with the API key, the feed page, state and access. Both providers.</summary>
public sealed class YouTubeFollowTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Day = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static FakeYouTube Fake()
    {
        var fake = new FakeYouTube();
        fake.Feed(ChannelA, "Werkstatt", "\"a1\"", ("AAAAAAAAAA1", "Regal bauen", Day), ("AAAAAAAAAA2", "Hobel", Day.AddDays(-1)));
        fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB1", "Beete", Day.AddHours(-5)));
        return fake;
    }

    private static async Task SetApiKeyAsync(ItemHost host, string key)
    {
        var response = await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { apiKey = key });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_ids_and_urls_follow_and_a_new_channel_is_fetched_once_without_notifications(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var first = await UserAsync(host, library.Id);
        var second = await UserAsync(host, library.Id);

        var followed = await FollowAsync(host, first, library.Id, ChannelA, $"https://www.youtube.com/channel/{ChannelB}/videos");
        var again = await FollowAsync(host, second, library.Id, $"youtube.com/channel/{ChannelA}");

        Assert.Equal([(ChannelA, "Werkstatt", (string?)null), (ChannelB, "Garten", null)],
            followed.Results.Select(r => (r.Channel!.ChannelId, r.Channel.Title, r.Code)));
        Assert.Equal(ChannelA, Assert.Single(again.Results).Channel!.ChannelId);
        // The second user's follow found the stored channel: one feed call per channel in total.
        Assert.Equal(2, fake.FeedCalls.Count);
        Assert.Equal(["AAAAAAAAAA1", "AAAAAAAAAA2", "BBBBBBBBBB1"], await VideoIdsAsync(host));
        await using var db = await host.ContextAsync();
        Assert.Equal(0, await db.UserNotifications.CountAsync(Ct));
        var channels = await host.ReadAsync<List<YouTubeChannelView>>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: first));
        Assert.Equal(["Garten", "Werkstatt"], channels.Select(c => c.Title));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_handle_needs_the_api_key_and_resolves_through_the_data_api_header(DatabaseKind kind)
    {
        var fake = Fake();
        fake.Handles["@werkstatt"] = (ChannelA, "Werkstatt");
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);

        var withoutKey = await FollowAsync(host, user, library.Id, "@werkstatt", "https://www.youtube.com/@werkstatt");
        Assert.Equal([YouTubeErrors.HandleNeedsKey, YouTubeErrors.HandleNeedsKey], withoutKey.Results.Select(r => r.Code));
        Assert.Empty(fake.Calls);

        await SetApiKeyAsync(host, "AIzaSyTestKey000000000000000000000000000");
        var library2 = await host.ReadAsync<YouTubeLibraryView>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}", userId: user));
        var withKey = await FollowAsync(host, user, library.Id, "https://www.youtube.com/@Werkstatt", "@nobody-here");

        Assert.True(library2.HandlesSupported);
        Assert.Equal([(ChannelA, (string?)null), (null, YouTubeErrors.ChannelNotFound)], withKey.Results.Select(r => (r.Channel?.ChannelId, r.Code)));
        var lookups = fake.Calls.Where(c => c.Url.StartsWith(YouTubeApi.DataApiUrl, StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lookups.Count);
        Assert.All(lookups, c =>
        {
            Assert.Equal("AIzaSyTestKey000000000000000000000000000", c.Headers[YouTubeApi.ApiKeyHeader]);
            Assert.DoesNotContain("AIzaSy", c.Url, StringComparison.Ordinal);
        });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Bad_input_unknown_channels_and_a_foreign_library_are_refused(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var other = await CreateLibraryAsync(host, "Other");
        var user = await UserAsync(host, library.Id);

        var results = await FollowAsync(host, user, library.Id, "https://www.youtube.com/c/legacy", "UCzzzzzzzzzzzzzzzzzzzzzz", "kein kanal");
        var foreign = await host.SendAsync(HttpMethod.Post, $"/youtube/libraries/{other.Id}/channels", new { channels = new[] { ChannelA } }, user);
        var empty = await host.SendAsync(HttpMethod.Post, $"/youtube/libraries/{library.Id}/channels", new { channels = Array.Empty<string>() }, user);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var notYouTube = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{movies.Id}/channels");

        Assert.Equal([YouTubeErrors.ChannelInvalid, YouTubeErrors.ChannelNotFound, YouTubeErrors.ChannelInvalid], results.Results.Select(r => r.Code));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.LibraryNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.ChannelInvalid), (empty.StatusCode, await ItemHost.CodeAsync(empty)));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.LibraryNotFound), (notYouTube.StatusCode, await ItemHost.CodeAsync(notYouTube)));
        await using var db = await host.ContextAsync();
        Assert.Equal(0, await db.YouTubeFollows.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feed_pages_newest_first_and_carries_the_callers_state(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA, ChannelB);
        await FollowAsync(host, other, library.Id, ChannelB);
        var basePath = $"/youtube/libraries/{library.Id}/videos";

        var watched = await host.ReadAsync<YouTubeVideoView>(await host.SendAsync(HttpMethod.Put, $"{basePath}/AAAAAAAAAA2/state", new { watched = true }, user));
        var positioned = await host.ReadAsync<YouTubeVideoView>(await host.SendAsync(HttpMethod.Put, $"{basePath}/BBBBBBBBBB1/state", new { positionSeconds = 95 }, user));
        var first = await host.ReadAsync<YouTubeFeedPage>(await host.SendAsync(HttpMethod.Get, $"{basePath}?limit=2", userId: user));
        var second = await host.ReadAsync<YouTubeFeedPage>(await host.SendAsync(HttpMethod.Get, $"{basePath}?limit=2&before={first.NextBefore}", userId: user));
        var ofB = await host.ReadAsync<YouTubeFeedPage>(await host.SendAsync(HttpMethod.Get, $"{basePath}?channel={ChannelB}", userId: other));
        var hidden = await host.SendAsync(HttpMethod.Get, $"{basePath}/AAAAAAAAAA1", userId: other);
        var badCursor = await host.SendAsync(HttpMethod.Get, $"{basePath}?before=nope", userId: user);
        var badState = await host.SendAsync(HttpMethod.Put, $"{basePath}/AAAAAAAAAA1/state", new { positionSeconds = -1 }, user);

        Assert.Equal((true, (int?)null), (watched.Watched, watched.PositionSeconds));
        Assert.Equal((false, (int?)95), (positioned.Watched, positioned.PositionSeconds));
        // A1 (12:00), B1 (07:00), A2 (the day before).
        Assert.Equal([("AAAAAAAAAA1", false), ("BBBBBBBBBB1", false)], first.Items.Select(v => (v.VideoId, v.Watched)));
        Assert.Equal([("AAAAAAAAAA2", true)], second.Items.Select(v => (v.VideoId, v.Watched)));
        Assert.Null(second.NextBefore);
        Assert.Equal(("Garten", "https://i.ytimg.com/vi/BBBBBBBBBB1/hqdefault.jpg"), (first.Items[1].ChannelTitle, first.Items[1].ThumbUrl));
        // The other user follows only B and has no state of the first user.
        Assert.Equal([("BBBBBBBBBB1", (int?)null)], ofB.Items.Select(v => (v.VideoId, v.PositionSeconds)));
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.VideoNotFound), (hidden.StatusCode, await ItemHost.CodeAsync(hidden)));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.CursorInvalid), (badCursor.StatusCode, await ItemHost.CodeAsync(badCursor)));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.StateInvalid), (badState.StatusCode, await ItemHost.CodeAsync(badState)));

        var unwatched = await host.ReadAsync<YouTubeVideoView>(await host.SendAsync(HttpMethod.Put, $"{basePath}/AAAAAAAAAA2/state", new { watched = false }, user));
        Assert.False(unwatched.Watched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_player_report_marks_the_video_unavailable_for_everyone(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA);
        await FollowAsync(host, other, library.Id, ChannelA);

        var marked = await host.SendAsync(HttpMethod.Post, $"/youtube/libraries/{library.Id}/videos/AAAAAAAAAA1/unavailable", userId: user);
        var unknown = await host.SendAsync(HttpMethod.Post, $"/youtube/libraries/{library.Id}/videos/BBBBBBBBBB1/unavailable", userId: user);
        var seen = await host.ReadAsync<YouTubeVideoView>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/videos/AAAAAAAAAA1", userId: other));

        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.True(seen.Unavailable);
    }
}
