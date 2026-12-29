using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The rows against the samples documented at the host's data copy (<c>YouTubeStoreLayout</c>), read and written byte for byte.</summary>
public sealed class YouTubeStoreRowTests
{
    private const string LinkSample =
        """{"id":"0193d0a0-0000-7000-8000-000000000001","channelId":"UCownownownownownownownw","title":"My channel","titleRefreshedAt":"2026-12-15T20:00:00+00:00","feedBaselineAt":"2026-12-01T08:30:00.123456+00:00","clientIdAtLink":"client-1.apps.example","state":"active","reason":null,"linkedAt":"2026-12-01T08:30:00.123456+00:00","needsRelinkSince":null}""";

    private const string BrokenSample =
        """{"id":"0193d0a0-0000-7000-8000-000000000001","channelId":null,"title":null,"titleRefreshedAt":null,"feedBaselineAt":"2026-12-01T08:30:00+00:00","clientIdAtLink":"client-1.apps.example","state":"needs-relink","reason":"youtube.grant_revoked","linkedAt":"2026-12-01T08:30:00+00:00","needsRelinkSince":"2026-12-10T00:00:00+00:00"}""";

    private static readonly DateTimeOffset Linked = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero).AddMicroseconds(123456);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_link_sample_is_read_and_written_unchanged()
    {
        var expected = new YouTubeLink(new Guid("0193d0a0-0000-7000-8000-000000000001"), AccountFixture.OwnChannel, "My channel",
            new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero), Linked, "client-1.apps.example", "active", null, Linked, null);

        Assert.Equal(expected, await ReadLinkAsync(LinkSample));
        Assert.Equal(LinkSample, YouTubeRows.ToJson(expected).GetRawText());
    }

    [Fact]
    public async Task A_link_with_null_members_is_read_and_written_unchanged()
    {
        var link = await ReadLinkAsync(BrokenSample);

        Assert.Equal((null, null, null, "needs-relink", "youtube.grant_revoked", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero)),
            (link.ChannelId, link.Title, link.TitleRefreshedAt, link.State, link.Reason, link.NeedsRelinkSince));
        Assert.Equal(BrokenSample, YouTubeRows.ToJson(link).GetRawText());
    }

    [Fact]
    public async Task The_mute_sample_is_read_and_written_the_same_way()
    {
        var fixture = new AccountFixture();
        fixture.Db.Put(fixture.User, FakeDatabase.StoreArea, "link", LinkSample);
        fixture.Db.Put(fixture.User, FakeDatabase.StoreArea, "mutes", """{"UCaaaaaaaaaaaaaaaaaaaaaa":"2026-12-02T10:00:00+00:00"}""");

        Assert.Equal([AccountFixture.Channel], await fixture.Mutes.GetAsync(fixture.User, Ct));
        await fixture.Mutes.SetAsync(fixture.User, new Guid("0193d0a0-0000-7000-8000-000000000001"), "UCbbbbbbbbbbbbbbbbbbbbbb", true, Ct);

        Assert.Equal("""{"UCaaaaaaaaaaaaaaaaaaaaaa":"2026-12-02T10:00:00+00:00","UCbbbbbbbbbbbbbbbbbbbbbb":"2026-12-16T12:00:00+00:00"}""",
            fixture.Db.Committed(fixture.User, FakeDatabase.StoreArea, "mutes")!.Value);
    }

    [Fact]
    public async Task The_seen_sample_is_read_and_written_the_same_way()
    {
        var fixture = new AccountFixture();
        var row = YouTubeStoreKeys.Seen(AccountFixture.Channel);
        fixture.Db.Put(fixture.User, FakeDatabase.StoreArea, "link", LinkSample);
        fixture.Db.Put(fixture.User, FakeDatabase.StoreArea, row, """{"UCaaaaaaaaaaaaaaaaaaaaaa":{"video000001":"2026-12-16T11:30:00+00:00"}}""");

        var seen = await fixture.Seen.GetAsync(fixture.User, Ct);
        await fixture.Seen.RecordAsync(fixture.User, new Guid("0193d0a0-0000-7000-8000-000000000001"), [new(AccountFixture.Channel, "video000002")], Ct);

        Assert.Equal(new DateTimeOffset(2026, 12, 16, 11, 30, 0, TimeSpan.Zero), Assert.Single(seen[AccountFixture.Channel], v => v.Key == "video000001").Value);
        Assert.Equal("""{"UCaaaaaaaaaaaaaaaaaaaaaa":{"video000001":"2026-12-16T11:30:00+00:00","video000002":"2026-12-16T12:00:00+00:00"}}""",
            fixture.Db.Committed(fixture.User, FakeDatabase.StoreArea, row)!.Value);
    }

    [Fact]
    public async Task The_client_sample_is_read_and_a_client_or_token_can_miss()
    {
        var fixture = new AccountFixture();
        fixture.Db.Put(null, FakeDatabase.SecretArea, "oauth-client-secret", "secret");

        Assert.Equal(new YouTubeCredentials(null, "secret"), await fixture.Settings.CredentialsAsync(Ct));
        fixture.Db.Put(null, FakeDatabase.StoreArea, "oauth-client", """{"clientId":"client-1.apps.example"}""");
        Assert.Equal(new YouTubeCredentials("client-1.apps.example", "secret"), await fixture.Settings.CredentialsAsync(Ct));
        Assert.Equal("""{"clientId":"client-1.apps.example"}""", YouTubeRows.ToJson(new YouTubeOAuthClient("client-1.apps.example")).GetRawText());
    }

    // First hex digit of the SHA-256 of the UTF-8 id, computed outside this code.
    [Theory]
    [InlineData("a", "seen/c")]
    [InlineData("abc", "seen/b")]
    public void The_seen_row_of_a_channel_is_the_first_digit_of_its_hash(string channelId, string expected) =>
        Assert.Equal(expected, YouTubeStoreKeys.Seen(channelId));

    [Fact]
    public void Times_are_stored_in_utc_with_microseconds()
    {
        var time = new DateTimeOffset(2026, 12, 16, 13, 0, 0, TimeSpan.FromHours(1)).AddTicks(1234567);

        Assert.Equal("\"2026-12-16T12:00:00.123456+00:00\"", JsonSerializer.Serialize(YouTubeRows.Truncate(time)).Replace("\\u002B", "+", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreadable_row_is_a_fault_of_the_server_not_of_the_request()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadLinkAsync("""{"id":"no id"}"""));

        Assert.Equal("The store row link cannot be read.", error.Message);
    }

    private static async Task<YouTubeLink> ReadLinkAsync(string json)
    {
        var fixture = new AccountFixture();
        fixture.Db.Put(fixture.User, FakeDatabase.StoreArea, "link", json);
        return (await YouTubeRows.ReadAsync<YouTubeLink>(fixture.Db.Store, AddonStoreTarget.User(fixture.User), "link", Ct))!;
    }
}
