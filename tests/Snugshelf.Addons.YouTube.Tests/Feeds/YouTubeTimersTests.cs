using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>When the timers run and when they queue their job.</summary>
public sealed class YouTubeTimersTests
{
    private readonly FeedsFixture _fixture = new();

    [Theory]
    [InlineData("feeds", typeof(YouTubeFeedsTimer), 30, 1)]
    [InlineData("notification-check", typeof(YouTubeNotificationCheckTimer), 1440, 15)]
    public void Each_timer_has_its_interval_and_first_run(string name, Type type, int intervalMinutes, int firstRunMinutes)
    {
        var timer = Assert.Single(RecordingBuilder.Configure(new YouTubeAddon()).Registrations,
            r => r.Method == nameof(IAddonBuilder.AddTimer) && (string)r.Arguments[0]! == name);

        Assert.Equal(type, timer.Type);
        Assert.Equal([name, TimeSpan.FromMinutes(intervalMinutes), TimeSpan.FromMinutes(firstRunMinutes)], timer.Arguments);
    }

    [Fact]
    public async Task Feeds_are_queued_once_however_many_users_have_work()
    {
        await _fixture.LinkAsync();
        await _fixture.LinkOtherAsync();

        Assert.Equal(["feeds"], await QueuedByTimerAsync());
    }

    [Fact]
    public async Task Feeds_are_not_queued_when_no_linked_user_sees_a_youtube_library()
    {
        _fixture.Libraries.Of[_fixture.User] = [FeedsFixture.Movies];
        await _fixture.LinkAsync();

        Assert.Empty(await QueuedByTimerAsync());
    }

    [Fact]
    public async Task Feeds_are_not_queued_for_a_link_that_has_to_be_renewed()
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Account.Account.MarkNeedsRelinkAsync(_fixture.User, link.Id, YouTubeErrors.GrantRevoked, TestContext.Current.CancellationToken);

        Assert.Empty(await QueuedByTimerAsync());
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_does_not_keep_the_feeds_of_others_from_the_queue()
    {
        await _fixture.LinkAsync();
        await _fixture.LinkOtherAsync();
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, "[1]");

        Assert.Equal(["feeds"], await QueuedByTimerAsync());
    }

    [Fact]
    public async Task Feeds_are_queued_for_a_user_behind_the_first_page_of_links()
    {
        var link = await _fixture.LinkAsync();
        _fixture.Libraries.Of.Remove(_fixture.User);
        var users = Enumerable.Range(1, 500).Select(i => new Guid(0x0193d0a0, 1, 0x7000, [0x80, 0, 0, 0, 0, 0, (byte)(i >> 8), (byte)i])).ToList();
        foreach (var user in users)
        {
            _fixture.Db.Users.Add(user);
            _fixture.Db.Put(user, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, YouTubeRows.ToJson(link).GetRawText());
        }
        _fixture.Libraries.Of[users[^1]] = [FeedsFixture.First];

        Assert.Equal(["feeds"], await QueuedByTimerAsync());
    }

    [Fact]
    public async Task The_notification_check_is_queued()
    {
        await new YouTubeNotificationCheckTimer(_fixture.Account.Jobs).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["notification-check"], _fixture.Account.Jobs.Queued);
    }

    private async Task<List<string>> QueuedByTimerAsync()
    {
        // Every link has queued the job once already.
        _fixture.Account.Jobs.Queued.Clear();
        await _fixture.RunFeedsTimerAsync();
        return _fixture.Account.Jobs.Queued;
    }
}
