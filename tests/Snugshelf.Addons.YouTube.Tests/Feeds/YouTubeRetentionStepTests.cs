namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The limits of the retention, a day before and after each, and its way through many links.</summary>
public sealed class YouTubeRetentionStepTests
{
    private const string Channel = FeedsFixture.ChannelA;

    private static readonly DateTimeOffset Noon = FeedsFixture.Noon;

    private readonly FeedsFixture _fixture = new();

    [Fact]
    public async Task Sightings_go_after_30_days()
    {
        await _fixture.LinkAsync();
        PutSeen(_fixture.User, ("video000029", Noon.AddDays(-29)), ("video000030", Noon.AddDays(-30)), ("video000031", Noon.AddDays(-31)));

        var (_, deleted) = await _fixture.RunRetentionAsync();

        Assert.Equal(1, deleted);
        Assert.Equal(["video000029", "video000030"], await _fixture.SeenAsync());
    }

    [Fact]
    public async Task A_run_with_nothing_old_writes_nothing()
    {
        var link = await _fixture.LinkAsync();
        PutSeen(_fixture.User, ("video000029", Noon.AddDays(-29)));
        var linkRow = _fixture.Db.Committed(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link);

        var (_, deleted) = await _fixture.RunRetentionAsync();

        Assert.Equal(0, deleted);
        Assert.Equal([(YouTubeStoreKeys.Seen(Channel), 1L)], _fixture.SeenRows());
        Assert.Equal(linkRow, _fixture.Db.Committed(_fixture.User, FakeDatabase.StoreArea, YouTubeStoreKeys.Link));
        Assert.Equal(link, await _fixture.Account.StoredLinkAsync());
    }

    [Fact]
    public async Task Watched_states_go_after_180_days_in_batches()
    {
        _fixture.States.Rows.AddRange([("state-179", Noon.AddDays(-179)), ("state-180", Noon.AddDays(-180))]);
        _fixture.States.Rows.AddRange(Enumerable.Range(0, 1001).Select(i => ($"old-{i}", Noon.AddDays(-181))));

        var (calls, deleted) = await _fixture.RunRetentionAsync();

        Assert.Equal((4, 1001), (calls, deleted));
        Assert.Equal(["state-179", "state-180"], _fixture.States.Rows.Select(r => r.ExternalId));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    [InlineData(31, true)]
    public async Task A_link_that_waits_30_days_for_its_renewal_loses_channel_title_and_mutes(int days, bool goes)
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, Channel, true, TestContext.Current.CancellationToken);
        var broken = link with { State = YouTubeLink.NeedsRelink, Reason = YouTubeErrors.GrantRevoked, NeedsRelinkSince = Noon.AddDays(-days) };
        PutLink(_fixture.User, broken);

        var (_, deleted) = await _fixture.RunRetentionAsync();

        Assert.Equal(goes ? 1 : 0, deleted);
        Assert.Equal(goes ? broken with { ChannelId = null, Title = null } : broken, await _fixture.Account.StoredLinkAsync());
        Assert.Equal(goes ? [] : [Channel], await _fixture.Account.Mutes.GetAsync(_fixture.User, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_active_link_keeps_channel_title_and_mutes_however_old_it_is()
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Account.Mutes.SetAsync(_fixture.User, link.Id, Channel, true, TestContext.Current.CancellationToken);
        _fixture.Time.Advance(TimeSpan.FromDays(400));

        await _fixture.RunRetentionAsync();

        Assert.Equal(link, await _fixture.Account.StoredLinkAsync());
        Assert.Equal([Channel], await _fixture.Account.Mutes.GetAsync(_fixture.User, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Links_that_cannot_be_read_do_not_end_the_run()
    {
        var users = await LinkManyAsync(501);
        foreach (var user in users.Take(500))
            _fixture.Db.Put(user, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, "[1]");

        var (calls, deleted) = await _fixture.RunRetentionAsync();

        Assert.Equal((12, 1), (calls, deleted));
        Assert.Equal([YouTubeStoreKeys.Link], _fixture.Db.Names(users[500], FakeDatabase.StoreArea));
    }

    [Fact]
    public async Task Every_link_gets_its_turn_and_nothing_is_asked()
    {
        var users = await LinkManyAsync(501);
        _fixture.Account.Google.Requests.Clear();

        var (calls, deleted) = await _fixture.RunRetentionAsync();

        // 502 links at 50 a call, then one call for the states.
        Assert.Equal((12, 501), (calls, deleted));
        Assert.All(users, user => Assert.Equal([YouTubeStoreKeys.Link], _fixture.Db.Names(user, FakeDatabase.StoreArea)));
        Assert.Empty(_fixture.YouTube.Requests);
        Assert.Empty(_fixture.Account.Google.Requests);
    }

    [Fact]
    public async Task A_run_that_failed_half_way_starts_again_with_the_first_link()
    {
        var users = await LinkManyAsync(60);
        _fixture.Db.BeforeWrite = id => id.UserId == users[55] ? throw new InvalidOperationException("The database is gone.") : Task.CompletedTask;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.RunRetentionAsync());
        _fixture.Db.BeforeWrite = null;
        PutSeen(users[0], ("video000031", Noon.AddDays(-31)));

        await _fixture.RunRetentionAsync();

        Assert.All(users, user => Assert.Equal([YouTubeStoreKeys.Link], _fixture.Db.Names(user, FakeDatabase.StoreArea)));
    }

    /// <summary>Links behind the one of the first user, each with one sighting that has to go.</summary>
    private async Task<List<Guid>> LinkManyAsync(int count)
    {
        var link = await _fixture.LinkAsync();
        var users = Enumerable.Range(1, count).Select(i => new Guid(0x0193d0a0, 1, 0x7000, [0x80, 0, 0, 0, 0, 0, (byte)(i >> 8), (byte)i])).ToList();
        foreach (var user in users)
        {
            _fixture.Db.Users.Add(user);
            PutLink(user, link);
            PutSeen(user, ("video000031", Noon.AddDays(-31)));
        }
        return users;
    }

    private void PutLink(Guid user, YouTubeLink link) => _fixture.Db.Put(user, FakeDatabase.StoreArea, YouTubeStoreKeys.Link, YouTubeRows.ToJson(link).GetRawText());

    private void PutSeen(Guid user, params (string Video, DateTimeOffset At)[] videos) =>
        _fixture.Db.Put(user, FakeDatabase.StoreArea, YouTubeStoreKeys.Seen(Channel), YouTubeRows.ToJson(new Dictionary<string, Dictionary<string, DateTimeOffset>>
        {
            [Channel] = videos.ToDictionary(v => v.Video, v => v.At),
        }).GetRawText());
}
