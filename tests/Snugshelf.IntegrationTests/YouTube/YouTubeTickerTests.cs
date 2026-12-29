using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Events;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The feed job (D164 (4)): first sightings, the bell, the dedupe rules, the subscription snapshot, mute
/// cleanup and the notification text at read time with its retention. Both providers, fake clock.
/// </summary>
public sealed class YouTubeTickerTests(PostgresFixture postgres)
{
    /// <summary>The server reads at most this many pages of subscriptions.</summary>
    private const int SubscriptionPageCap = 40;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A user linked a day before <see cref="YouTubeHosts.Start"/> with subscriptions A and B (a year old).</summary>
    private Task<YouTubeScene> StartSceneAsync(DatabaseKind kind, bool access = true) =>
        LinkedSceneAsync(kind, postgres,
            new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1)), new(ChannelB, "Garten", Start.AddYears(-1))] }, access: access);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_run_only_records_and_later_new_videos_notify_once_unless_the_bell_is_off(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Alt", Start.AddDays(-2)));
        scene.Fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB1", "Alt", Start.AddDays(-2)));
        await scene.BellAsync(ChannelB, on: false);

        var first = await YouTubeBackend.RunFeedsAsync(scene.Host);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(31));
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA2", "Neu", Start.AddMinutes(10)), ("AAAAAAAAAA1", "Alt", Start.AddDays(-2)));
        scene.Fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB2", "Neu", Start.AddMinutes(10)), ("BBBBBBBBBB1", "Alt", Start.AddDays(-2)));
        var second = await YouTubeBackend.RunFeedsAsync(scene.Host);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(31));
        var third = await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Equal((2L, 0L), (first["new-videos"], first["notifications"]));
        Assert.Equal((2L, 1L), (second["new-videos"], second["notifications"]));
        Assert.Equal((0L, 0L), (third["new-videos"], third["notifications"]));
        Assert.Equal([(scene.User, "yt:AAAAAAAAAA2")], await NotifiedAsync(scene.Host));
        await using var db = await scene.Host.ContextAsync();
        var row = await db.UserNotifications.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((scene.Library, """{"videoId":"AAAAAAAAAA2","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"}"""), (row.TargetLibraryId, row.PayloadJson));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_videos_announce_the_library_change_to_the_linked_user_only(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);
        var received = new List<LibraryChangedEvent>();
        using var subscription = scene.Host.Host.Services.GetRequiredService<IEventBus>().Subscribe<IClientEvent>(e =>
        {
            if (e is LibraryChangedEvent changed)
                lock (received)
                    received.Add(changed);
        });
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddMinutes(10)));

        await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Equal([new LibraryChangedEvent(scene.Library, scene.User)], received);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Dedupe_follows_seen_ids_the_subscription_date_and_the_link_baseline(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        await using var scene = await LinkedSceneAsync(kind, postgres, fake, linkedAt: Start.AddDays(-41), now: Start.AddDays(-40));
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Alt", Start.AddDays(-42)));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        Assert.Equal([new StoredSeen(scene.User, "AAAAAAAAAA1", ChannelA, Start.AddDays(-40))], await YouTubeBackend.SeenAsync(scene.Host));
        // The relink moves the baseline; without a subscription its feed run leaves the seen id alone.
        var baseline = Start.AddDays(-1);
        YouTubeBackend.MoveClock(scene.Clock, baseline);
        fake.Subscriptions = [];
        Assert.Equal("/account/youtube", await LinkAsync(scene.Host, scene.User));
        Assert.Equal([new StoredSeen(scene.User, "AAAAAAAAAA1", ChannelA, Start.AddDays(-40))], await YouTubeBackend.SeenAsync(scene.Host));
        YouTubeBackend.MoveClock(scene.Clock, Start);
        fake.Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1)), new(ChannelB, "Garten", Start.AddHours(-1)), new(ChannelC, "Küche", Start.AddYears(-1))];
        // A: seen 40 days ago and still listed. B: subscribed an hour ago, 15 older entries. C: two hours after the baseline.
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Alt", Start.AddHours(-3)));
        fake.Feed(ChannelB, "Garten", null, [.. Enumerable.Range(1, 15).Select(i => ($"BBBBBBBBB{i:D2}", "Alt", Start.AddHours(-2 - i)))]);
        fake.Feed(ChannelC, "Küche", null, ("CCCCCCCCCC1", "Neu", baseline.AddHours(2)), ("CCCCCCCCCC2", "Vor der Verknüpfung", baseline.AddHours(-1)));
        fake.Videos["CCCCCCCCCC1"] = new FakeYouTube.Video("Neu", ChannelC, "Küche", baseline.AddHours(2));

        var counters = await YouTubeBackend.RunFeedsAsync(scene.Host);
        var deleted = await YouTubeBackend.RunRetentionAsync(scene.Host);

        Assert.Equal([(scene.User, "yt:CCCCCCCCCC1")], await NotifiedAsync(scene.Host));
        Assert.Equal((17L, 1L, 0L), (counters["new-videos"], counters["notifications"], deleted));
        Assert.Equal(Start, Assert.Single(await YouTubeBackend.SeenAsync(scene.Host), v => v.VideoId == "AAAAAAAAAA1").SeenAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Switching_the_bell_on_again_notifies_none_of_the_entries_seen_while_muted(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);
        scene.Fake.Feed(ChannelA, "Werkstatt", null);
        await scene.BellAsync(ChannelA, on: false);
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA2", "Neu", Start.AddMinutes(5)));
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(31));
        await YouTubeBackend.RunFeedsAsync(scene.Host);

        await scene.BellAsync(ChannelA, on: true);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(31));
        await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Empty(await NotifiedAsync(scene.Host));
        Assert.Empty(await YouTubeBackend.MutesAsync(scene.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_runs_half_an_hour_apart_read_the_subscriptions_once(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);

        await YouTubeBackend.RunFeedsAsync(scene.Host);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(30));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        var withinSnapshot = scene.Fake.DataCallsTo("subscriptions");
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromHours(6));
        await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Equal((1, 2), (withinSnapshot, scene.Fake.DataCallsTo("subscriptions")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_without_a_visible_youtube_library_costs_no_call_and_gets_no_notification(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind, access: false);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA2", "Neu", Start.AddMinutes(-5)));

        var counters = await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Equal((1L, 1L), (counters["links"], counters["skipped"]));
        Assert.Empty(scene.Fake.Calls);
        Assert.Empty(await NotifiedAsync(scene.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Mutes_of_unsubscribed_channels_go_only_after_a_complete_snapshot_read_in_the_run(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);
        await scene.BellAsync(ChannelB, on: false);
        scene.Fake.Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))];

        // The bell call cached the snapshot with B; within 6 h the run keeps using it.
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        var withSnapshot = await YouTubeBackend.MutesAsync(scene.Host);
        // Older than 6 h, but the quota stops the refresh: the stale snapshot is kept, nothing is deleted.
        scene.Fake.QuotaExceeded = true;
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromHours(7));
        var stopped = await YouTubeBackend.RunFeedsAsync(scene.Host);
        var withStale = await YouTubeBackend.MutesAsync(scene.Host);
        // After the quota reset a fresh but cut snapshot (page cap) deletes nothing either.
        scene.Fake.QuotaExceeded = false;
        scene.Fake.PageSize = 1;
        scene.Fake.Subscriptions = [.. Enumerable.Range(0, SubscriptionPageCap + 1).Select(i => new FakeYouTube.Subscription($"UC{i:D22}", "K", Start.AddYears(-1)))];
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(1));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        var withCut = await YouTubeBackend.MutesAsync(scene.Host);
        scene.Fake.PageSize = 50;
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromHours(7));
        await YouTubeBackend.RunFeedsAsync(scene.Host);

        Assert.Equal(1L, stopped["quota-stopped"]);
        Assert.All([withSnapshot, withStale, withCut], mutes => Assert.Equal([new StoredMute(scene.User, ChannelB)], mutes));
        Assert.Empty(await YouTubeBackend.MutesAsync(scene.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Notifications_resolve_at_read_time_fall_back_to_the_generic_text_and_go_when_the_video_is_gone(DatabaseKind kind)
    {
        await using var scene = await StartSceneAsync(kind);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA2", "Neu", Start.AddMinutes(-5)), ("AAAAAAAAAA3", "Auch neu", Start.AddMinutes(-4)));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        scene.Fake.Videos["AAAAAAAAAA2"] = new FakeYouTube.Video("Regal bauen", ChannelA, "Werkstatt", Start.AddMinutes(-5));

        scene.Fake.QuotaExceeded = true;
        var generic = await BoxAsync(scene.Host, scene.User);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(1));
        scene.Fake.QuotaExceeded = false;
        var resolved = await BoxAsync(scene.Host, scene.User);
        var deleted = await YouTubeBackend.RunNotificationCheckAsync(scene.Host);

        Assert.Equal((2, 2), (generic.Items.Count, generic.Unread));
        Assert.All(generic.Items, i => Assert.Null(i.Title));
        Assert.Equal(["AAAAAAAAAA2", "AAAAAAAAAA3"], generic.Items.Select(i => i.Details["videoId"]).Order(StringComparer.Ordinal));
        var only = Assert.Single(resolved.Items);
        Assert.Equal(("Regal bauen", "Werkstatt", "https://i.ytimg.com/vi/AAAAAAAAAA2/hqdefault.jpg"),
            (only.Title, only.Details["channelTitle"], only.Details["thumbUrl"]));
        Assert.Equal(2, resolved.Unread);
        Assert.Equal(1, deleted);
        Assert.Equal([(scene.User, "yt:AAAAAAAAAA2")], await NotifiedAsync(scene.Host));
    }
}
