namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>Lists over many feeds and states, the next video of a channel, and writes that meet a change of the link.</summary>
public sealed class YouTubeLibraryServiceTests
{
    private const string ChannelA = LibraryFixture.ChannelA;
    private const string Video = "vid00000001";

    private static readonly DateTimeOffset Noon = LibraryFixture.Noon;
    private static readonly YouTubeVideoStateInput Watched = new(true);

    private readonly LibraryFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid User => _fixture.User;

    private IReadOnlyList<string> StoredStates => _fixture.Account.Db.Names(User, FakeDatabase.StateArea);

    [Fact]
    public async Task States_of_more_than_500_videos_are_read_in_pages()
    {
        var channels = Channels(6);
        await _fixture.LinkAsync(channels);
        for (var c = 0; c < channels.Length; c++)
            _fixture.YouTube.Feeds[channels[c]] = [.. Enumerable.Range(c * 100, 100).Select(i => ($"vid{i:D8}", $"Video {i}", Noon.AddMinutes(-i)))];
        for (var i = 1; i < 599; i++)
            _fixture.States.Put(User, $"vid{i:D8}", Noon);

        var next = await _fixture.Service.NextAsync(_fixture.Viewer, _fixture.Library, "vid00000000", "feed", null, Ct);

        Assert.Equal("vid00000599", next.Value!.VideoId);
        Assert.Equal([500, 99], _fixture.States.Reads);
    }

    [Fact]
    public async Task A_cold_list_reads_twenty_feeds_and_the_next_one_the_rest()
    {
        var channels = Channels(30);
        await _fixture.LinkAsync(channels);
        for (var c = 0; c < channels.Length; c++)
            _fixture.YouTube.Feeds[channels[c]] = [($"vid{c:D8}", "Video", Noon.AddMinutes(-c))];

        var cold = await FeedAsync();
        var read = _fixture.YouTube.Requests.Count(r => r.StartsWith("feed ", StringComparison.Ordinal));
        var warm = await FeedAsync();

        Assert.Equal((20, true, 20), (read, cold.Partial, cold.Items.Count));
        Assert.Equal((false, 30), (warm.Partial, warm.Items.Count));
        Assert.Equal(channels.Select(c => $"feed {c}"), _fixture.YouTube.Requests.Where(r => r.StartsWith("feed ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Pages_of_videos_published_at_the_same_time_neither_repeat_nor_skip_one()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.Feeds[ChannelA] = [.. Enumerable.Range(1, 5).Select(i => ($"vid{i:D8}", "Video", Noon))];

        var seen = new List<string>();
        string? before = null;
        do
        {
            var page = (await _fixture.Service.FeedAsync(_fixture.Viewer, _fixture.Library, before, 2, Ct)).Value!;
            seen.AddRange(page.Items.Select(v => v.VideoId));
            before = page.NextBefore;
        }
        while (before is not null && seen.Count < 10);

        Assert.Equal(["vid00000005", "vid00000004", "vid00000003", "vid00000002", "vid00000001"], seen);
    }

    [Fact]
    public async Task The_next_video_of_a_channel_is_searched_two_pages_beyond_the_current_one()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.PageSize = 1;
        _fixture.YouTube.Uploads[ChannelA] = [.. Enumerable.Range(0, 6).Select(i => new Entry($"vid{i:D8}", $"Video {i}", Noon.AddDays(-i)))];
        foreach (var watched in new[] { "vid00000002", "vid00000003" })
            _fixture.States.Put(User, watched, Noon);

        var tooFar = await _fixture.Service.NextAsync(_fixture.Viewer, _fixture.Library, Video, $"channel:{ChannelA}", null, Ct);
        _fixture.States.Put(User, "vid00000003", null);
        var next = await _fixture.Service.NextAsync(_fixture.Viewer, _fixture.Library, Video, $"channel:{ChannelA}", null, Ct);

        Assert.Equal((true, null), (tooFar.IsOk, tooFar.Value));
        Assert.Equal(("vid00000003", "Channel 0"), (next.Value!.VideoId, next.Value.ChannelTitle));
    }

    [Fact]
    public async Task A_state_that_meets_an_unlink_is_not_written()
    {
        await _fixture.LinkAsync();
        _fixture.Account.BeforeWriteOf("link", _fixture.UnlinkAsync);

        Assert.Equal((409, "youtube.not_linked"), await SetWatchedAsync());

        Assert.Empty(StoredStates);
    }

    [Fact]
    public async Task A_state_that_meets_an_unlink_and_a_new_link_is_not_written()
    {
        await _fixture.LinkAsync();
        _fixture.Account.BeforeWriteOf("link", async () =>
        {
            await _fixture.UnlinkAsync();
            await _fixture.LinkAsync();
        });

        Assert.Equal((409, "youtube.not_linked"), await SetWatchedAsync());

        Assert.NotNull(await _fixture.Account.StoredLinkAsync());
        Assert.Empty(StoredStates);
    }

    [Fact]
    public async Task An_unlink_waits_for_a_state_being_written_and_deletes_it()
    {
        await _fixture.LinkAsync();
        _fixture.Account.WhileHeld(Video, _fixture.UnlinkAsync);

        Assert.Equal((200, null), await SetWatchedAsync());
        await _fixture.Account.Competitor;

        Assert.Empty(StoredStates);
    }

    [Fact]
    public async Task A_bell_of_the_account_linked_before_is_not_stored_for_the_new_one()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.Account.BeforeWriteOf("link", async () =>
        {
            await _fixture.UnlinkAsync();
            await _fixture.LinkAsync();
        });

        var result = await _fixture.Service.SetBellAsync(_fixture.Viewer, _fixture.Library, ChannelA, new YouTubeBellInput(false), Ct);

        Assert.Equal((409, "youtube.not_linked"), (result.Status, result.Code));
        Assert.Empty(await _fixture.Account.Mutes.GetAsync(User, Ct));
    }

    [Fact]
    public async Task Pruning_with_a_snapshot_keeps_a_bell_switched_off_while_it_was_loaded()
    {
        await _fixture.LinkAsync(ChannelA);
        await _fixture.Service.SubscriptionsAsync(_fixture.Viewer, _fixture.Library, Ct);
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(1));
        _fixture.YouTube.Subscriptions = [];
        var (arrived, release) = _fixture.YouTube.Hold("subscriptions");
        var loading = _fixture.Live.SubscriptionsAsync(User, TimeSpan.Zero, Ct);
        await arrived;
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(1));

        var muted = await _fixture.Service.SetBellAsync(_fixture.Viewer, _fixture.Library, ChannelA, new YouTubeBellInput(false), Ct);
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(1));
        release();
        var snapshot = (await loading).Value!;
        await PruneAsync(snapshot);
        var kept = await _fixture.Account.Mutes.GetAsync(User, Ct);
        await PruneAsync((await _fixture.Live.SubscriptionsAsync(User, TimeSpan.Zero, Ct)).Value!);

        Assert.True(muted.IsOk);
        Assert.Equal((Noon.AddMinutes(1), true), (snapshot.RequestedAt, snapshot.FetchedNow));
        Assert.Equal([ChannelA], kept);
        Assert.Empty(await _fixture.Account.Mutes.GetAsync(User, Ct));
    }

    private static string[] Channels(int count) => [.. Enumerable.Range(0, count).Select(i => $"UC{i:D22}")];

    private async Task PruneAsync(YouTubeSubscriptionSnapshot snapshot) => Assert.Equal(YouTubeWrite.Done, await _fixture.Account.Mutes.PruneAsync(User, snapshot.LinkId,
        snapshot.List.Items.Select(s => s.ChannelId).ToHashSet(), snapshot.RequestedAt, Ct));

    private async Task<YouTubeFeedPage> FeedAsync() => (await _fixture.Service.FeedAsync(_fixture.Viewer, _fixture.Library, null, 100, Ct)).Value!;

    private async Task<(int Status, string? Code)> SetWatchedAsync()
    {
        var result = await _fixture.Service.SetStateAsync(_fixture.Viewer, _fixture.Library, Video, Watched, Ct);
        return (result.Status, result.Code);
    }
}
