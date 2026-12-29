using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>Which notifications go because YouTube no longer knows their video.</summary>
public sealed class YouTubeNotificationCheckJobTests
{
    private const string Known = "AAAAAAAAAA1";
    private const string Gone = "AAAAAAAAAA2";

    private readonly FeedsFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public YouTubeNotificationCheckJobTests() =>
        _fixture.YouTube.Videos[Known] = ("Shelf", FeedsFixture.ChannelA, "Workshop", FeedsFixture.Noon);

    [Fact]
    public async Task Only_notifications_of_vanished_videos_go()
    {
        await _fixture.LinkAsync();
        await PublishAsync(_fixture.User, "yt:" + Known, "yt:" + Gone, "other:" + Gone, "yt:short");

        var result = await _fixture.CheckAsync();

        Assert.Equal("""{"checked":2,"deleted":1,"failed":0}""", result);
        Assert.Equal(["yt:" + Known, "other:" + Gone, "yt:short"], _fixture.Notifications.KeysOf(_fixture.User));
        Assert.Equal([$"videos {Known},{Gone}"], _fixture.YouTube.Requests);
    }

    [Fact]
    public async Task Every_page_is_checked()
    {
        await _fixture.LinkAsync();
        await PublishAsync(_fixture.User, [.. Enumerable.Range(0, 1001).Select(i => $"yt:v{i:D10}"), "yt:" + Known]);

        var result = await _fixture.CheckAsync();

        Assert.Equal("""{"checked":1002,"deleted":1001,"failed":0}""", result);
        Assert.Equal(["yt:" + Known], _fixture.Notifications.KeysOf(_fixture.User));
        Assert.Equal(3, _fixture.Notifications.Deletes);
    }

    [Fact]
    public async Task A_user_without_an_active_link_keeps_the_rows_even_when_another_user_learned_that_the_video_is_gone()
    {
        await _fixture.LinkAsync();
        var other = await _fixture.LinkOtherAsync();
        await _fixture.Account.Account.MarkNeedsRelinkAsync(_fixture.OtherUser, other.Id, YouTubeErrors.GrantRevoked, Ct);
        await PublishAsync(_fixture.User, "yt:" + Gone);
        await PublishAsync(_fixture.OtherUser, "yt:" + Gone);

        var result = await _fixture.CheckAsync();

        Assert.Equal("""{"checked":1,"deleted":1,"failed":0}""", result);
        Assert.Empty(_fixture.Notifications.KeysOf(_fixture.User));
        Assert.Equal(["yt:" + Gone], _fixture.Notifications.KeysOf(_fixture.OtherUser));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_goes_when_youtube_gives_no_answer(bool quota)
    {
        await _fixture.LinkAsync();
        await PublishAsync(_fixture.User, "yt:" + Gone);
        _fixture.YouTube.QuotaExceeded = quota;
        _fixture.YouTube.Failure = quota ? null : System.Net.HttpStatusCode.BadGateway;

        var result = await _fixture.CheckAsync();

        Assert.Equal("""{"checked":0,"deleted":0,"failed":0}""", result);
        Assert.Equal(["yt:" + Gone], _fixture.Notifications.KeysOf(_fixture.User));
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_ends_only_that_users_check()
    {
        await _fixture.LinkAsync();
        await _fixture.LinkOtherAsync();
        await PublishAsync(_fixture.User, "yt:" + Gone);
        await PublishAsync(_fixture.OtherUser, "yt:" + Gone);
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, "[1]");

        var result = await _fixture.CheckAsync();

        Assert.Equal("""{"checked":1,"deleted":1,"failed":1}""", result);
        Assert.Equal(_fixture.User, Assert.Single(_fixture.Notifications.Stored).UserId);
    }

    private async Task PublishAsync(Guid userId, params string[] keys)
    {
        foreach (var key in keys)
            Assert.True(await _fixture.Notifications.PublishAsync(new AddonNotificationDraft(userId, "video", key, new JsonObject()), Ct));
    }
}
