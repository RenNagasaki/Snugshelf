using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>How a notification looks in the box, with and without an answer of YouTube.</summary>
public sealed class YouTubeVideoDetailsTests
{
    private const string Video = "AAAAAAAAAA1";
    private const string Generic = "New video from a subscribed channel";

    private static readonly Guid Row = new("0193d0a0-0000-7000-8000-0000000000c1");

    private readonly FeedsFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public YouTubeVideoDetailsTests() =>
        _fixture.YouTube.Videos[Video] = ("A shelf", FeedsFixture.ChannelA, "Workshop", FeedsFixture.Noon);

    [Theory]
    [InlineData("en", "New video from Workshop: A shelf")]
    [InlineData("de", "Neues Video von Workshop: A shelf")]
    public async Task A_known_video_shows_its_title_and_channel(string language, string text)
    {
        await _fixture.LinkAsync();

        var detail = Assert.Single(await ResolveAsync(language, Payload())).Value;

        Assert.Equal(("A shelf", text), (detail.Title, detail.Text));
        Assert.Equal(new Dictionary<string, string>
        {
            ["videoId"] = Video,
            ["channelId"] = FeedsFixture.ChannelA,
            ["channelTitle"] = "Workshop",
            ["thumbUrl"] = $"https://i.ytimg.com/vi/{Video}/hqdefault.jpg",
        }, detail.Details);
    }

    [Fact]
    public async Task A_vanished_video_is_left_out()
    {
        await _fixture.LinkAsync();
        _fixture.YouTube.Videos.Clear();

        Assert.Empty(await ResolveAsync("en", Payload()));
    }

    [Fact]
    public async Task A_row_without_a_usable_video_id_is_left_out()
    {
        await _fixture.LinkAsync();

        Assert.Empty(await ResolveAsync("en", new JsonObject { ["videoId"] = 5 }));
        Assert.Empty(await ResolveAsync("en", new JsonObject { ["videoId"] = "short" }));
        Assert.Empty(_fixture.YouTube.Requests);
    }

    [Fact]
    public async Task Without_a_link_the_entry_stays_with_its_ids()
    {
        AssertGeneric(await ResolveAsync("en", Payload()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_an_answer_of_youtube_the_entry_stays_with_its_ids(bool quota)
    {
        await _fixture.LinkAsync();
        _fixture.YouTube.QuotaExceeded = quota;
        _fixture.YouTube.Failure = quota ? null : HttpStatusCode.ServiceUnavailable;

        AssertGeneric(await ResolveAsync("en", Payload()));
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_still_shows_the_entry()
    {
        await _fixture.LinkAsync();
        _fixture.Account.ForgetTokens();
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, "[1]");

        AssertGeneric(await ResolveAsync("en", Payload()));
    }

    [Fact]
    public async Task After_3_seconds_the_entry_shows_without_its_title()
    {
        await _fixture.LinkAsync();
        var (arrived, release) = _fixture.YouTube.Hold("videos " + Video);

        var resolve = ResolveAsync("en", Payload());
        await arrived.WaitAsync(Ct);
        _fixture.Time.Advance(TimeSpan.FromSeconds(3));
        var details = await resolve;
        release();

        AssertGeneric(details);
    }

    [Fact]
    public async Task An_answer_within_3_seconds_counts()
    {
        await _fixture.LinkAsync();
        var (arrived, release) = _fixture.YouTube.Hold("videos " + Video);

        var resolve = ResolveAsync("en", Payload());
        await arrived.WaitAsync(Ct);
        _fixture.Time.Advance(TimeSpan.FromMilliseconds(2999));
        release();

        Assert.Equal("A shelf", Assert.Single(await resolve).Value.Title);
    }

    [Fact]
    public async Task A_caller_that_is_gone_gets_its_cancellation()
    {
        await _fixture.LinkAsync();
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await gone.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ResolveAsync("en", Payload(), gone.Token));
    }

    private static JsonObject Payload() => new() { ["videoId"] = Video, ["channelId"] = FeedsFixture.ChannelA };

    private Task<IReadOnlyDictionary<Guid, AddonNotificationDetail>> ResolveAsync(string language, JsonObject payload, CancellationToken? cancellationToken = null) =>
        _fixture.Details.ResolveAsync(new AddonViewer(_fixture.User, false), language, [new AddonNotificationRow(Row, "video", payload, FeedsFixture.Noon)],
            cancellationToken ?? Ct);

    private static void AssertGeneric(IReadOnlyDictionary<Guid, AddonNotificationDetail> details)
    {
        var (id, detail) = Assert.Single(details);
        Assert.Equal((Row, null, Generic), (id, detail.Title, detail.Text));
        Assert.Equal(new Dictionary<string, string> { ["videoId"] = Video, ["channelId"] = FeedsFixture.ChannelA }, detail.Details);
    }
}
