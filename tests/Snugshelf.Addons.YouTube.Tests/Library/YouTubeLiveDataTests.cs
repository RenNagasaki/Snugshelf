using System.Net;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>What is kept in memory for how long, what callers share, and what a refusal, a cancellation or another link does to it.</summary>
public sealed class YouTubeLiveDataTests
{
    private const string ChannelA = LibraryFixture.ChannelA;
    private const string ChannelB = LibraryFixture.ChannelB;
    private const string Video = "vid00000001";

    private static readonly DateTimeOffset Noon = LibraryFixture.Noon;

    private readonly LibraryFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid User => _fixture.User;

    private YouTubeLiveData Live => _fixture.Live;

    private FakeYouTube YouTube => _fixture.YouTube;

    [Fact]
    public async Task Subscriptions_are_kept_for_the_age_the_caller_allows()
    {
        var link = await _fixture.LinkAsync(ChannelA);
        var first = (await Live.SubscriptionsAsync(User, YouTubeLiveData.SubscriptionsMaxAge, Ct)).Value!;
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(10));

        var kept = (await Live.SubscriptionsAsync(User, TimeSpan.FromHours(6), Ct)).Value!;
        var before = YouTube.Requests.Count;
        var again = (await Live.SubscriptionsAsync(User, YouTubeLiveData.SubscriptionsMaxAge, Ct)).Value!;

        Assert.Equal((link.Id, Noon, true), (first.LinkId, first.RequestedAt, first.FetchedNow));
        Assert.Equal(first with { FetchedNow = false }, kept);
        Assert.Equal((1, 2), (before, YouTube.Requests.Count));
        Assert.Equal((Noon.AddMinutes(10), true), (again.RequestedAt, again.FetchedNow));
    }

    [Fact]
    public async Task Uploads_and_details_are_kept_for_an_hour_and_unknown_videos_too()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.Uploads[ChannelA] = [new(Video, "One", Noon)];
        YouTube.Videos[Video] = ("One", ChannelA, "Workshop", Noon);

        await ReadAsync();
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(59));
        var gone = await ReadAsync();
        var kept = YouTube.Requests;
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(1));
        await ReadAsync();

        Assert.Equal(["vid00000002"], gone);
        Assert.Equal([$"uploads-of {ChannelA}", $"items {FakeYouTube.UploadsOf(ChannelA)}", "videos vid00000001,vid00000002"], kept);
        Assert.Equal([.. kept, .. kept], YouTube.Requests);

        async Task<IReadOnlySet<string>> ReadAsync()
        {
            Assert.Equal(Video, Assert.Single((await Live.UploadsPageAsync(User, ChannelA, null, Ct)).Value!.Entries).VideoId);
            return (await Live.VideosAsync(User, ["vid00000002", Video], Ct)).Value!.Gone;
        }
    }

    [Fact]
    public async Task Entries_of_a_playlist_come_from_all_pages()
    {
        await _fixture.LinkAsync();
        YouTube.PageSize = 2;
        YouTube.Playlists["PLmine"] = ("Later", [new("vid00000001", "One", Noon), new("vid00000002", "Two", Noon), new("vid00000003", "Three", Noon)]);

        var entries = (await Live.PlaylistEntriesAsync(User, "PLmine", Ct)).Value!;

        Assert.Equal(["vid00000001", "vid00000002", "vid00000003"], entries.Entries.Select(e => e.VideoId));
        Assert.True(entries.Complete);
    }

    [Fact]
    public async Task A_playlist_is_cut_after_twenty_pages()
    {
        await _fixture.LinkAsync();
        YouTube.PageSize = 1;
        YouTube.Playlists["PLmine"] = ("Later", [.. Enumerable.Range(0, 21).Select(i => new Entry($"vid{i:D8}", "Video", Noon))]);

        var entries = (await Live.PlaylistEntriesAsync(User, "PLmine", Ct)).Value!;

        Assert.Equal((20, false), (entries.Entries.Count, entries.Complete));
    }

    [Fact]
    public async Task A_feed_not_modified_is_fresh_again_and_a_failed_one_leaves_the_old_copy()
    {
        YouTube.Feeds[ChannelA] = [(Video, "One", Noon)];
        await Live.FeedAsync(ChannelA, Ct);
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(30));
        var old = Live.CachedFeed(ChannelA);

        await Live.FeedAsync(ChannelA, Ct);
        var confirmed = Live.CachedFeed(ChannelA);
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(30));
        YouTube.Failure = HttpStatusCode.ServiceUnavailable;
        var failed = await Live.FeedAsync(ChannelA, Ct);

        Assert.Equal((false, true, false), (old.IsFresh, confirmed.IsFresh, Live.CachedFeed(ChannelA).IsFresh));
        Assert.Equal(Video, Assert.Single(confirmed.Feed!.Feed.Entries).VideoId);
        Assert.Same(confirmed.Feed, failed);
        Assert.Null(await Live.FeedAsync(ChannelB, Ct));
    }

    [Fact]
    public async Task An_unreachable_youtube_is_not_kept()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.Failure = HttpStatusCode.InternalServerError;
        var failed = await SubscriptionsAsync();
        YouTube.Failure = null;

        var next = await SubscriptionsAsync();

        Assert.Equal((502, "youtube.unreachable"), (failed.Status, failed.Code));
        Assert.Equal([ChannelA], Ids(next));
    }

    [Fact]
    public async Task A_rejected_token_is_replaced_once()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.RejectedTokens.Add("access-1");

        Assert.Equal([ChannelA], Ids(await SubscriptionsAsync()));

        Assert.Equal(["exchange", "channel", "refresh"], _fixture.Account.Google.Requests);
        Assert.Equal(["subscriptions", "subscriptions"], YouTube.Requests);
    }

    [Fact]
    public async Task A_second_rejection_in_a_row_is_an_unreachable_youtube_and_leaves_the_link_active()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.RejectedTokens.UnionWith(["access-1", "access-2", "access-3"]);

        var result = await SubscriptionsAsync();

        Assert.Equal((502, "youtube.unreachable"), (result.Status, result.Code));
        Assert.Equal(2, YouTube.Requests.Count);
        Assert.True((await _fixture.Account.StoredLinkAsync())!.IsActive);
    }

    [Fact]
    public async Task A_used_up_quota_stops_requests_until_the_reset_and_leaves_the_old_snapshot()
    {
        await _fixture.LinkAsync(ChannelA);
        await SubscriptionsAsync();
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(10));
        YouTube.QuotaExceeded = true;
        var stopped = await SubscriptionsAsync();
        YouTube.QuotaExceeded = false;

        var still = await SubscriptionsAsync();
        var sent = YouTube.Requests.Count;
        var snapshot = Live.CachedSubscriptions(User);
        _fixture.Account.Time.SetUtcNow(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        var after = await SubscriptionsAsync();

        Assert.Equal((409, "youtube.quota_exceeded"), (stopped.Status, stopped.Code));
        Assert.Equal((409, "youtube.quota_exceeded", 2), (still.Status, still.Code, sent));
        Assert.Equal((Noon, false), (snapshot!.RequestedAt, snapshot.FetchedNow));
        Assert.Equal([ChannelA], Ids(after));
    }

    [Fact]
    public async Task Callers_at_the_same_time_share_one_request_and_one_giving_up_does_not_end_it()
    {
        await _fixture.LinkAsync(ChannelA);
        var (arrived, release) = YouTube.Hold("subscriptions");
        using var impatient = new CancellationTokenSource();
        var first = Live.SubscriptionsAsync(User, YouTubeLiveData.SubscriptionsMaxAge, impatient.Token);
        var second = SubscriptionsAsync();
        await arrived;

        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release();

        Assert.Equal([ChannelA], Ids(await second));
        Assert.Equal(["subscriptions"], YouTube.Requests);
    }

    [Fact]
    public async Task A_load_nobody_waits_for_any_more_serves_the_next_caller()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.Feeds[ChannelA] = [(Video, "One", Noon)];
        var (arrived, release) = YouTube.Hold($"feed {ChannelA}");
        using var impatient = new CancellationTokenSource();
        var given = _fixture.Service.FeedAsync(_fixture.Viewer, _fixture.Library, null, 30, impatient.Token);
        await arrived;
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given);

        var next = _fixture.Service.FeedAsync(_fixture.Viewer, _fixture.Library, null, 30, Ct);
        release();

        var page = (await next).Value!;
        Assert.Equal((Video, false), (Assert.Single(page.Items).VideoId, page.Partial));
        Assert.Equal(["subscriptions", $"feed {ChannelA}"], YouTube.Requests);
    }

    [Fact]
    public async Task A_caller_already_cancelled_starts_no_request()
    {
        await _fixture.LinkAsync(ChannelA);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Live.PlaylistsAsync(User, new CancellationToken(true)));

        Assert.Empty(YouTube.Requests);
    }

    [Fact]
    public async Task Another_link_drops_everything_the_old_one_loaded()
    {
        await _fixture.LinkAsync(ChannelA);
        YouTube.Playlists["PLold"] = ("Old", [new(Video, "One", Noon)]);
        await SubscriptionsAsync();
        await Live.PlaylistsAsync(User, Ct);
        await Live.PlaylistEntriesAsync(User, "PLold", Ct);
        YouTube.Playlists.Clear();

        var link = await _fixture.LinkAsync(ChannelB);

        Assert.Null(Live.CachedSubscriptions(User));
        var subscriptions = await SubscriptionsAsync();
        Assert.Equal([ChannelB], Ids(subscriptions));
        Assert.Equal(link.Id, subscriptions.Value!.LinkId);
        Assert.Empty((await Live.PlaylistsAsync(User, Ct)).Value!.Items);
        Assert.Equal((404, "youtube.playlist_not_found"), Failure(await Live.PlaylistEntriesAsync(User, "PLold", Ct)));
    }

    [Fact]
    public async Task An_unlink_leaves_nothing_of_the_account()
    {
        await _fixture.LinkAsync(ChannelA);
        await SubscriptionsAsync();

        await _fixture.UnlinkAsync();

        Assert.Null(Live.CachedSubscriptions(User));
        Assert.Equal((409, "youtube.not_linked"), Failure(await SubscriptionsAsync()));
    }

    [Fact]
    public async Task A_load_of_the_old_link_neither_answers_nor_replaces_what_the_new_one_loads()
    {
        await _fixture.LinkAsync(ChannelA);
        var (arrived, release) = YouTube.Hold("subscriptions");
        var old = SubscriptionsAsync();
        await arrived;
        YouTube.Before = null;
        await _fixture.LinkAsync(ChannelB);

        var fresh = await SubscriptionsAsync();
        release();
        var late = await old;

        Assert.Equal([ChannelB], Ids(fresh));
        Assert.Equal([ChannelA], Ids(late));
        Assert.Equal([ChannelB], Live.CachedSubscriptions(User)!.List.Items.Select(s => s.ChannelId));
    }

    [Fact]
    public async Task A_load_of_the_old_link_that_ends_after_the_change_is_not_kept()
    {
        await _fixture.LinkAsync(ChannelA);
        var (arrived, release) = YouTube.Hold("subscriptions");
        var old = SubscriptionsAsync();
        await arrived;
        await _fixture.UnlinkAsync();
        release();
        await old;

        Assert.Null(Live.CachedSubscriptions(User));
    }

    private Task<YouTubeResult<YouTubeSubscriptionSnapshot>> SubscriptionsAsync() => Live.SubscriptionsAsync(User, YouTubeLiveData.SubscriptionsMaxAge, Ct);

    private static IEnumerable<string> Ids(YouTubeResult<YouTubeSubscriptionSnapshot> result) => result.Value!.List.Items.Select(s => s.ChannelId);

    private static (int Status, string? Code) Failure<T>(YouTubeResult<T> result) => (result.Status, result.Code);
}
