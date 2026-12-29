using System.Net;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The feed job: what is recorded, what notifies, and what one user's trouble leaves to the others.</summary>
public sealed class YouTubeFeedsJobTests
{
    private const string A = FeedsFixture.ChannelA;
    private const string B = FeedsFixture.ChannelB;
    private const string OldVideo = "AAAAAAAAAA1";
    private const string NewVideo = "AAAAAAAAAA2";

    private static readonly DateTimeOffset Noon = FeedsFixture.Noon;

    private readonly FeedsFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Result(int links = 1, int skipped = 0, int failed = 0, int channels = 1, int feedsFailed = 0, int newVideos = 0, int notifications = 0,
        int quotaStopped = 0) =>
        $$"""{"links":{{links}},"skipped":{{skipped}},"failed":{{failed}},"channels":{{channels}},"feeds-failed":{{feedsFailed}},"new-videos":{{newVideos}},"notifications":{{notifications}},"quota-stopped":{{quotaStopped}}}""";

    [Fact]
    public async Task The_first_run_only_records_the_second_notifies_once_and_a_run_without_news_writes_nothing()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (OldVideo, Noon.AddDays(-2)));

        var first = await _fixture.RunAsync();
        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(10)), (OldVideo, Noon.AddDays(-2)));
        var second = await _fixture.RunAsync();
        var (rows, commits) = (_fixture.SeenRows(), _fixture.Db.Commits);
        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        var third = await _fixture.RunAsync();

        Assert.Equal(Result(newVideos: 1), first);
        Assert.Equal(Result(newVideos: 1, notifications: 1), second);
        Assert.Equal(Result(), third);
        var stored = Assert.Single(_fixture.Notifications.Stored);
        Assert.Equal((_fixture.User, "video", "yt:" + NewVideo, FeedsFixture.First.Id), (stored.UserId, stored.Kind, stored.DedupeKey, stored.TargetLibraryId));
        Assert.Equal($$"""{"videoId":"{{NewVideo}}","channelId":"{{A}}"}""", stored.Payload!.ToJsonString());
        Assert.Equal(rows, _fixture.SeenRows());
        Assert.Equal(commits, _fixture.Db.Commits);
        Assert.Equal([(FeedsFixture.First.Id, _fixture.User), (FeedsFixture.First.Id, _fixture.User)], _fixture.Events.LibraryChanges);
    }

    [Fact]
    public async Task A_video_notifies_only_after_the_link_baseline()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, ("AAAAAAAAA02", Noon.AddSeconds(2)), ("AAAAAAAAA01", Noon.AddSeconds(1)), ("AAAAAAAAA00", Noon));
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(newVideos: 3, notifications: 2), result);
        Assert.Equal(["yt:AAAAAAAAA01", "yt:AAAAAAAAA02"], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_video_notifies_only_after_its_channel_was_subscribed()
    {
        await _fixture.LinkAsync(A);
        _fixture.SubscribedAt[A] = Noon.AddHours(1);
        _fixture.Feed(A, ("AAAAAAAAA01", Noon.AddHours(1).AddSeconds(1)), ("AAAAAAAAA00", Noon.AddHours(1)));
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        await _fixture.RunAsync();

        Assert.Equal(["yt:AAAAAAAAA01"], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_video_notifies_only_within_7_days()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, ("AAAAAAAAA01", Noon.AddDays(1).AddSeconds(1)), ("AAAAAAAAA00", Noon.AddDays(1)));
        _fixture.Time.Advance(TimeSpan.FromDays(8));

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(newVideos: 2, notifications: 1), result);
        Assert.Equal(["yt:AAAAAAAAA01"], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_stop_between_the_commit_and_the_notification_loses_it_and_never_repeats_it()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _fixture.Notifications.Before = _ => stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fixture.RunAsync(stop.Token));
        var seen = await _fixture.SeenAsync();
        _fixture.Notifications.Before = null;
        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        var second = await _fixture.RunAsync();

        Assert.Equal([NewVideo], seen);
        Assert.Equal(Result(), second);
        Assert.Empty(_fixture.Notifications.Stored);
    }

    [Fact]
    public async Task A_stop_before_the_commit_leaves_the_video_to_the_next_run()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _fixture.Account.BeforeWriteOf(YouTubeStoreKeys.Seen(A), () => stop.CancelAsync());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fixture.RunAsync(stop.Token));
        var seen = await _fixture.SeenAsync();
        await _fixture.RunAsync();

        Assert.Empty(seen);
        Assert.Equal(["yt:" + NewVideo], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_muted_channel_is_recorded_and_stays_silent_when_its_bell_is_switched_on_again()
    {
        var link = await _fixture.LinkAsync(A, B);
        await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, A, true, Ct);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Feed(B, ("BBBBBBBBBB1", Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        var muted = await _fixture.RunAsync();
        await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, A, false, Ct);
        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        await _fixture.RunAsync();

        Assert.Equal(Result(channels: 2, newVideos: 2, notifications: 1), muted);
        Assert.Equal(["yt:BBBBBBBBBB1"], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_bell_switched_off_during_the_run_counts()
    {
        var link = await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        _fixture.YouTube.Before = async name =>
        {
            if (name == "feed " + A)
                await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, A, true, Ct);
        };

        await _fixture.RunAsync();

        Assert.Equal([NewVideo], await _fixture.SeenAsync());
        Assert.Empty(_fixture.Notifications.Stored);
    }

    [Fact]
    public async Task Mutes_of_channels_no_longer_subscribed_go_after_a_complete_new_list_only()
    {
        var link = await _fixture.LinkAsync(A);
        await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, B, true, Ct);
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        _fixture.YouTube.PageSize = 1;
        _fixture.YouTube.Subscriptions = [.. Enumerable.Range(0, YouTubeApi.MaxSubscriptionPages + 1).Select(i => ($"UC{i:D22}", "Channel"))];

        await _fixture.RunAsync();
        var afterCutList = await _fixture.Account.Mutes.GetAsync(_fixture.User, Ct);
        _fixture.YouTube.PageSize = 50;
        _fixture.Time.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        await _fixture.RunAsync();
        var fromMemory = await _fixture.Account.Mutes.GetAsync(_fixture.User, Ct);
        _fixture.Time.Advance(TimeSpan.FromSeconds(1));
        await _fixture.RunAsync();

        Assert.Equal([B], afterCutList);
        Assert.Equal([B], fromMemory);
        Assert.Empty(await _fixture.Account.Mutes.GetAsync(_fixture.User, Ct));
    }

    [Fact]
    public async Task With_two_libraries_the_first_is_the_target_and_both_are_announced()
    {
        _fixture.Libraries.Of[_fixture.User] = [FeedsFixture.Movies, FeedsFixture.First, FeedsFixture.Second];
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        await _fixture.RunAsync();

        Assert.Equal(FeedsFixture.First.Id, Assert.Single(_fixture.Notifications.Stored).TargetLibraryId);
        Assert.Equal([(FeedsFixture.First.Id, _fixture.User), (FeedsFixture.Second.Id, _fixture.User)], _fixture.Events.LibraryChanges);
    }

    [Fact]
    public async Task A_user_who_sees_no_youtube_library_costs_no_request()
    {
        _fixture.Libraries.Of[_fixture.User] = [FeedsFixture.Movies];
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromDays(2));
        _fixture.Account.Google.Requests.Clear();

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(skipped: 1, channels: 0), result);
        Assert.Empty(_fixture.YouTube.Requests);
        Assert.Empty(_fixture.Account.Google.Requests);
        Assert.Empty(await _fixture.SeenAsync());
    }

    [Fact]
    public async Task A_full_store_ends_only_that_users_run_and_keeps_the_link_and_the_news()
    {
        var link = await _fixture.LinkAsync(A);
        await _fixture.LinkOtherAsync();
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        _fixture.Db.BeforeWrite = id =>
        {
            _fixture.Db.IsFull = id.UserId == _fixture.User;
            return Task.CompletedTask;
        };

        var full = await _fixture.RunAsync();
        var notified = _fixture.Notifications.Stored.Select(d => d.UserId).ToList();
        _fixture.Db.BeforeWrite = null;
        _fixture.Db.IsFull = false;
        var later = await _fixture.RunAsync();

        Assert.Equal(Result(links: 2, skipped: 1, channels: 2, newVideos: 1, notifications: 1), full);
        Assert.Equal([_fixture.OtherUser], notified);
        Assert.Equal(link, await _fixture.Account.StoredLinkAsync());
        Assert.Contains("Warning: The new YouTube videos of one user could not be stored (Full), the next run tries again", _fixture.Account.Logs.Lines);
        Assert.Equal(Result(links: 2, channels: 2, newVideos: 1, notifications: 1), later);
        Assert.Equal(["yt:" + NewVideo], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_row_that_cannot_be_read_ends_only_that_users_run()
    {
        await _fixture.LinkAsync(A);
        await _fixture.LinkOtherAsync();
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, "seen/0", "[1]");
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(links: 2, failed: 1, channels: 2, newVideos: 1, notifications: 1), result);
        Assert.Equal(_fixture.OtherUser, Assert.Single(_fixture.Notifications.Stored).UserId);
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_counts_as_failed_and_the_others_go_on()
    {
        await _fixture.LinkAsync(A);
        await _fixture.LinkOtherAsync();
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, "[1]");
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(links: 2, failed: 1, newVideos: 1, notifications: 1), result);
        Assert.Equal(_fixture.OtherUser, Assert.Single(_fixture.Notifications.Stored).UserId);
    }

    [Fact]
    public async Task A_quota_stop_goes_on_with_the_subscriptions_in_memory()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A);
        await _fixture.RunAsync();
        _fixture.Feed(A, (NewVideo, Noon.AddHours(1)));
        _fixture.Time.Advance(TimeSpan.FromHours(6));
        _fixture.YouTube.QuotaExceeded = true;

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(newVideos: 1, notifications: 1, quotaStopped: 1), result);
    }

    [Fact]
    public async Task A_quota_stop_without_known_subscriptions_skips_the_user()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.YouTube.QuotaExceeded = true;

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(skipped: 1, channels: 0, quotaStopped: 1), result);
        Assert.Equal(["subscriptions"], _fixture.YouTube.Requests);
        Assert.True((await _fixture.Account.StoredLinkAsync())!.IsActive);
    }

    [Fact]
    public async Task A_grant_revoked_before_the_subscriptions_are_read_marks_the_link_and_ends_the_run()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A);
        await _fixture.RunAsync();
        _fixture.Feed(A, (NewVideo, Noon.AddHours(1)));
        _fixture.Time.Advance(TimeSpan.FromHours(6));
        _fixture.Account.Google.TokenAnswer = (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");

        var broken = await _fixture.RunAsync();
        var next = await _fixture.RunAsync();

        var link = (await _fixture.Account.StoredLinkAsync())!;
        Assert.Equal((YouTubeLink.NeedsRelink, YouTubeErrors.GrantRevoked), (link.State, link.Reason));
        Assert.Equal(Result(skipped: 1, channels: 0), broken);
        Assert.Equal(Result(links: 0, channels: 0), next);
        Assert.Empty(await _fixture.SeenAsync());
        Assert.Empty(_fixture.Notifications.Stored);
    }

    [Fact]
    public async Task An_unlink_during_the_run_waits_and_leaves_nothing_behind()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        var (arrived, release) = _fixture.YouTube.Hold("feed " + A);

        var run = _fixture.RunAsync();
        await arrived.WaitAsync(Ct);
        var unlink = _fixture.Account.Account.UnlinkAsync(_fixture.User, Ct);
        await _fixture.Account.Locks.Waiting.Task.WaitAsync(Ct);
        release();
        var result = await run;

        Assert.True((await unlink).IsOk);
        Assert.Equal(Result(newVideos: 1, notifications: 1), result);
        Assert.Empty(_fixture.Db.Names(_fixture.User, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Notifications.Stored);
    }

    [Fact]
    public async Task A_link_replaced_before_its_turn_is_left_to_the_next_run()
    {
        await _fixture.LinkAsync(A);
        await _fixture.LinkOtherAsync();
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        var (arrived, release) = _fixture.YouTube.Hold("feed " + A);

        var run = _fixture.RunAsync();
        await arrived.WaitAsync(Ct);
        await _fixture.Account.LinkAsync(_fixture.OtherUser);
        release();
        var result = await run;

        Assert.Equal(Result(links: 2, skipped: 1, newVideos: 1, notifications: 1), result);
        Assert.Empty(await _fixture.SeenAsync(_fixture.OtherUser));
        Assert.Empty(_fixture.Notifications.KeysOf(_fixture.OtherUser));
    }

    [Fact]
    public async Task A_link_that_goes_without_the_lock_stops_the_run_before_anything_is_stored()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        _fixture.YouTube.Before = async name =>
        {
            if (name == "feed " + A)
                await _fixture.Db.Store.DeleteAsync(AddonStoreTarget.User(_fixture.User), YouTubeStoreKeys.Link, null, Ct);
        };

        var result = await _fixture.RunAsync();

        Assert.Equal(Result(skipped: 1), result);
        Assert.Empty(_fixture.Db.Names(_fixture.User, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Notifications.Stored);
    }

    [Fact]
    public async Task A_link_that_is_busy_for_10_seconds_is_skipped()
    {
        await _fixture.LinkAsync(A);
        await using var held = await _fixture.Account.Account.LockAsync(_fixture.User, Ct);

        var run = _fixture.RunAsync();
        await _fixture.Account.Locks.Waiting.Task.WaitAsync(Ct);
        _fixture.Time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(Result(skipped: 1, channels: 0), await run);
        Assert.Empty(_fixture.YouTube.Requests);
    }

    [Fact]
    public async Task The_own_channel_is_read_again_after_a_day()
    {
        await _fixture.LinkAsync(A);
        _fixture.Feed(A);
        _fixture.Account.Google.ChannelAnswer = (HttpStatusCode.OK, FakeGoogle.Channel(AccountFixture.OwnChannel, "New name"));
        _fixture.Time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromSeconds(1));

        await _fixture.RunAsync();
        var before = (await _fixture.Account.StoredLinkAsync())!;
        _fixture.Time.Advance(TimeSpan.FromSeconds(1));
        await _fixture.RunAsync();
        var after = (await _fixture.Account.StoredLinkAsync())!;

        Assert.Equal(("My channel", Noon), (before.Title, before.TitleRefreshedAt));
        Assert.Equal(before with { Title = "New name", TitleRefreshedAt = Noon.AddDays(1) }, after);
    }

    [Fact]
    public async Task A_feed_that_fails_is_counted_and_the_others_go_on()
    {
        await _fixture.LinkAsync(A, B);
        _fixture.Feed(A, (NewVideo, Noon.AddMinutes(1)));
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(Result(channels: 2, feedsFailed: 1, newVideos: 1, notifications: 1), await _fixture.RunAsync());
    }

    [Fact]
    public async Task A_user_with_1000_channels_needs_one_transaction_and_later_writes_only_the_row_with_news()
    {
        string[] channels = [.. Enumerable.Range(0, 1000).Select(i => $"UC{i:D22}")];
        await _fixture.LinkAsync(channels);
        for (var i = 0; i < channels.Length; i++)
            _fixture.Feed(channels[i], [.. Enumerable.Range(0, 15).Select(n => ($"v{i:D4}{n:D6}", Noon.AddDays(-1 - n)))]);
        var commits = _fixture.Db.Commits;

        var first = await _fixture.RunAsync();
        var (firstCommits, rows) = (_fixture.Db.Commits - commits, _fixture.SeenRows());
        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        _fixture.Feed(channels[7], [("news0000007", Noon.AddMinutes(1)), .. _fixture.YouTube.Feeds[channels[7]].Select(v => (v.VideoId, v.PublishedAt))]);
        var second = await _fixture.RunAsync();

        Assert.Equal(Result(channels: 1000, newVideos: 15000), first);
        Assert.Equal((1, 16), (firstCommits, rows.Count));
        Assert.Equal(Result(channels: 1000, newVideos: 1, notifications: 1), second);
        var changed = Assert.Single(_fixture.SeenRows().Except(rows));
        Assert.Equal((YouTubeStoreKeys.Seen(channels[7]), 2L), changed);
        Assert.Equal(firstCommits + 1, _fixture.Db.Commits - commits);
    }
}
