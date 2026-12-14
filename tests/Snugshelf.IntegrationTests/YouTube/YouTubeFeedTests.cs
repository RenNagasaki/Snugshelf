using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Job <c>youtube-feeds</c>, notifications and the retention step (D155 (i)) against recorded-shape feeds. Both providers.
/// </summary>
public sealed class YouTubeFeedTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Day = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static FakeYouTube Fake()
    {
        var fake = new FakeYouTube();
        fake.Feed(ChannelA, "Werkstatt", "\"a1\"", ("AAAAAAAAAA1", "Regal bauen", Day));
        return fake;
    }

    private static async Task<NotificationPage> BoxAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: user));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_304_changes_no_video_and_notifies_nobody(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA);

        var counters = await FetchFeedsAsync(host);

        Assert.Equal((1L, 1L, 0L, 0L), (counters["channels"], counters["not-modified"], counters["new-videos"], counters["notifications"]));
        Assert.Equal("\"a1\"", fake.FeedCalls[^1].Headers["If-None-Match"]);
        Assert.Equal(["AAAAAAAAAA1"], await VideoIdsAsync(host));
        await using var db = await host.ContextAsync();
        var channel = await db.YouTubeChannels.AsNoTracking().SingleAsync(Ct);
        var video = await db.YouTubeVideos.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("Werkstatt", "Regal bauen", 0), (channel.Title, video.Title, channel.FailedRuns));
        // The 304 confirms the listed rows, so their retention clock moves with the channel's.
        Assert.Equal(channel.LastFetchedAt, video.FetchedAt);
        Assert.Equal(0, await db.UserNotifications.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_entry_creates_one_video_and_one_notification_per_follower_with_access(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var second = await CreateLibraryAsync(host, "YouTube 2");
        var both = await UserAsync(host, library.Id, second.Id);
        var one = await UserAsync(host, library.Id);
        var lost = await UserAsync(host, library.Id);
        await FollowAsync(host, both, library.Id, ChannelA);
        await FollowAsync(host, both, second.Id, ChannelA);
        await FollowAsync(host, one, library.Id, ChannelA);
        await FollowAsync(host, lost, library.Id, ChannelA);
        await using (var db = await host.ContextAsync())
        {
            await db.UserLibraryAccess.Where(a => a.UserId == lost).ExecuteDeleteAsync(Ct);
        }
        host.Host.Services.GetRequiredService<Snugshelf.Core.Items.IItemVisibilityCache>().InvalidateUser(lost);
        fake.Feed(ChannelA, "Werkstatt neu", "\"a2\"", ("AAAAAAAAAA9", "Neues Video", Day.AddDays(1)), ("AAAAAAAAAA1", "Regal bauen (neu)", Day));

        var counters = await FetchFeedsAsync(host);
        var repeat = await FetchFeedsAsync(host);

        Assert.Equal((1L, 2L), (counters["new-videos"], counters["notifications"]));
        Assert.Equal((0L, 0L, 1L), (repeat["new-videos"], repeat["notifications"], repeat["not-modified"]));
        Assert.Equal(["AAAAAAAAAA1", "AAAAAAAAAA9"], await VideoIdsAsync(host));
        await using var check = await host.ContextAsync();
        var rows = await check.UserNotifications.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(new[] { both, one }.Order(), rows.Select(r => r.UserId).Order());
        Assert.All(rows, r => Assert.Equal((NotificationKinds.YouTubeVideo, "yt:AAAAAAAAAA9", (Guid?)library.Id), (r.Kind, r.DedupeKey, r.TargetLibraryId)));
        Assert.All(rows, r => Assert.Equal("""{"videoId":"AAAAAAAAAA9","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"}""", r.PayloadJson));
        Assert.Equal(("Werkstatt neu", "Regal bauen (neu)"),
            (await check.YouTubeChannels.Select(c => c.Title).SingleAsync(Ct), await check.YouTubeVideos.Where(v => v.VideoId == "AAAAAAAAAA1").Select(v => v.Title).SingleAsync(Ct)));

        var entry = Assert.Single((await BoxAsync(host, one)).Items);
        Assert.Equal(("Neues Video", "AAAAAAAAAA9", "Werkstatt neu", "https://i.ytimg.com/vi/AAAAAAAAAA9/hqdefault.jpg"),
            (entry.Title, entry.Details[YouTubeVideoDetails.VideoId], entry.Details[YouTubeVideoDetails.ChannelTitle], entry.Details[YouTubeVideoDetails.ThumbUrl]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Malformed_xml_and_404_three_times_raise_one_admin_notice_and_a_success_resets(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA);

        fake.Feeds[ChannelA] = new FakeYouTube.FeedAnswer(HttpStatusCode.OK, "<html>not a feed</html>");
        await FetchFeedsAsync(host);
        fake.Feeds[ChannelA] = new FakeYouTube.FeedAnswer(HttpStatusCode.NotFound);
        await FetchFeedsAsync(host);
        fake.Feeds[ChannelA] = new FakeYouTube.FeedAnswer(HttpStatusCode.ServiceUnavailable);
        var transient = await FetchFeedsAsync(host);
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(2, await db.YouTubeChannels.Select(c => c.FailedRuns).SingleAsync(Ct));
            Assert.False(await db.AdminNotices.AnyAsync(Ct));
        }
        fake.Feeds[ChannelA] = new FakeYouTube.FeedAnswer(HttpStatusCode.NotFound);
        await FetchFeedsAsync(host);
        await FetchFeedsAsync(host);

        await using (var db = await host.ContextAsync())
        {
            var notice = await db.AdminNotices.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((YouTubeErrors.FeedFailedNotice, "youtube-channel:" + ChannelA, 1), (notice.Code, notice.Scope, notice.Count));
            Assert.Equal(4, await db.YouTubeChannels.Select(c => c.FailedRuns).SingleAsync(Ct));
        }
        var failing = await host.ReadAsync<List<YouTubeChannelView>>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: user));
        Assert.True(Assert.Single(failing).FeedFailing);

        fake.Feed(ChannelA, "Werkstatt", "\"a3\"", ("AAAAAAAAAA1", "Regal bauen", Day));
        await FetchFeedsAsync(host);
        Assert.Equal(1L, transient["failed"]);
        await using var check = await host.ContextAsync();
        Assert.Equal(0, await check.YouTubeChannels.Select(c => c.FailedRuns).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rows_older_than_30_days_and_unfollowed_channels_go_and_their_notifications_leave_the_box(DatabaseKind kind)
    {
        var fake = Fake();
        fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB1", "Beete", Day));
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA, ChannelB);
        fake.Feed(ChannelA, "Werkstatt", "\"a2\"", ("AAAAAAAAAA9", "Neu", Day.AddDays(1)), ("AAAAAAAAAA1", "Regal bauen", Day));
        await FetchFeedsAsync(host);
        Assert.Single((await BoxAsync(host, user)).Items);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await host.ContextAsync())
        {
            await db.YouTubeVideos.Where(v => v.VideoId == "AAAAAAAAAA9").ExecuteUpdateAsync(u => u.SetProperty(v => v.FetchedAt, now.AddDays(-31)), Ct);
            await db.YouTubeVideos.Where(v => v.VideoId == "AAAAAAAAAA1").ExecuteUpdateAsync(u => u.SetProperty(v => v.FetchedAt, now.AddDays(-29)), Ct);
            db.YouTubeVideoStates.Add(new YouTubeVideoState { UserId = user, VideoId = "AAAAAAAAAA9", WatchedAt = now });
            await db.SaveChangesAsync(Ct);
        }
        var unfollow = await host.SendAsync(HttpMethod.Delete, $"/youtube/libraries/{library.Id}/channels/{ChannelB}", userId: user);
        Assert.Equal(HttpStatusCode.NoContent, unfollow.StatusCode);

        // The detail source already hides the entry whose video row is gone, before the step deletes it.
        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<YouTubeRetentionStep>().Single();
        var deleted = 0;
        HousekeepingStepResult result;
        do
        {
            await using var db = await host.ContextAsync();
            result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
            deleted += result.Deleted;
        }
        while (result.More);

        Assert.Equal(["AAAAAAAAAA1"], await VideoIdsAsync(host));
        await using var check = await host.ContextAsync();
        Assert.Equal([ChannelA], await check.YouTubeChannels.Select(c => c.ChannelId).ToListAsync(Ct));
        Assert.Equal(0, await check.UserNotifications.CountAsync(Ct));
        Assert.Equal(0, await check.YouTubeVideoStates.CountAsync(Ct));
        // Video A9, channel B (its video B1 by cascade), the notification, the state.
        Assert.Equal(4, deleted);
        Assert.Empty((await BoxAsync(host, user)).Items);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unfollowing_deletes_the_users_notifications_of_that_channel_in_that_library(DatabaseKind kind)
    {
        var fake = Fake();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);
        await FollowAsync(host, user, library.Id, ChannelA);
        await FollowAsync(host, other, library.Id, ChannelA);
        fake.Feed(ChannelA, "Werkstatt", "\"a2\"", ("AAAAAAAAAA9", "Neu", Day.AddDays(1)));
        await FetchFeedsAsync(host);

        var response = await host.SendAsync(HttpMethod.Delete, $"/youtube/libraries/{library.Id}/channels/{ChannelA}", userId: user);
        var twice = await host.SendAsync(HttpMethod.Delete, $"/youtube/libraries/{library.Id}/channels/{ChannelA}", userId: user);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.NotFollowing), (twice.StatusCode, await ItemHost.CodeAsync(twice)));
        await using var db = await host.ContextAsync();
        Assert.Equal([other], await db.UserNotifications.Select(n => n.UserId).ToListAsync(Ct));
        Assert.Equal([other], await db.YouTubeFollows.Select(f => f.UserId).ToListAsync(Ct));
    }
}
