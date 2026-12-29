namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>
/// Every pair of writers that can meet on a user's rows: the second one runs exactly between the read and the write of the
/// first, or waits for its transaction, and neither loses anything.
/// </summary>
public sealed class YouTubeWriterRaceTests
{
    private const string OtherChannel = "UCbbbbbbbbbbbbbbbbbbbbbb";
    private const string Channel = AccountFixture.Channel;
    private const string OtherClient = "client-2.apps.example";

    private static readonly YouTubeOwnChannel Renamed = new(AccountFixture.OwnChannel, "Renamed");

    private readonly AccountFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid User => _fixture.User;

    [Fact]
    public async Task A_title_refresh_does_not_undo_needs_relink()
    {
        var link = await _fixture.LinkAsync();
        _fixture.BeforeWriteOf("link", () => _fixture.Links.MarkNeedsRelinkAsync(User, link.Id, YouTubeErrors.GrantRevoked, Ct));

        var refreshed = await _fixture.Links.RefreshTitleAsync(User, link.Id, Renamed, Ct);

        Assert.Equal(YouTubeWrite.Refused, refreshed);
        Assert.Equal(link with { State = "needs-relink", Reason = "youtube.grant_revoked", NeedsRelinkSince = AccountFixture.Noon }, await _fixture.StoredLinkAsync());
    }

    [Fact]
    public async Task Needs_relink_keeps_a_title_refreshed_meanwhile()
    {
        var link = await _fixture.LinkAsync();
        _fixture.BeforeWriteOf("link", () => _fixture.Links.RefreshTitleAsync(User, link.Id, Renamed, Ct));

        var marked = await _fixture.Links.MarkNeedsRelinkAsync(User, link.Id, YouTubeErrors.GrantRevoked, Ct);

        var stored = await _fixture.StoredLinkAsync();
        Assert.Equal((YouTubeWrite.Done, "needs-relink", "Renamed"), (marked, stored!.State, stored.Title));
    }

    [Fact]
    public async Task A_client_change_before_the_callback_stores_leaves_a_link_that_needs_a_relink()
    {
        _fixture.StoreClient();
        _fixture.BeforeWriteOf("oauth-client", () => _fixture.Settings.SetAsync(new YouTubeSettingsInput(OtherClient), Ct));

        Assert.Null(await _fixture.CallbackAsync());

        await AssertLinkOfTheOldClientAsync();
        Assert.Empty(_fixture.Jobs.Queued);
    }

    [Fact]
    public async Task A_client_removed_and_stored_anew_before_the_callback_stores_is_not_overwritten()
    {
        _fixture.StoreClient();
        _fixture.BeforeWriteOf("oauth-client", async () =>
        {
            await _fixture.Settings.SetAsync(new YouTubeSettingsInput(""), Ct);
            await _fixture.Settings.SetAsync(new YouTubeSettingsInput(OtherClient), Ct);
        });

        Assert.Null(await _fixture.CallbackAsync());

        await AssertLinkOfTheOldClientAsync();
    }

    [Fact]
    public async Task A_client_change_waits_for_a_callback_that_stores_and_marks_its_link()
    {
        _fixture.StoreClient();
        _fixture.WhileHeld("link", () => _fixture.Settings.SetAsync(new YouTubeSettingsInput(OtherClient), Ct));

        Assert.Null(await _fixture.CallbackAsync());
        await _fixture.Competitor;

        await AssertLinkOfTheOldClientAsync();
    }

    [Fact]
    public async Task A_client_change_does_not_mark_a_link_made_with_the_new_client_meanwhile()
    {
        await _fixture.LinkAsync();
        _fixture.BeforeWriteOf("link", () => _fixture.CallbackAsync());

        await _fixture.Settings.SetAsync(new YouTubeSettingsInput(OtherClient), Ct);

        var stored = await _fixture.StoredLinkAsync();
        Assert.Equal(("active", OtherClient, null), (stored!.State, stored.ClientIdAtLink, stored.Reason));
    }

    [Fact]
    public async Task Two_bell_toggles_both_count_when_one_runs_inside_the_other()
    {
        var link = await _fixture.LinkAsync();
        _fixture.BeforeWriteOf("link", () => _fixture.Mutes.SetAsync(User, link.Id, OtherChannel, true, Ct));

        Assert.Equal(YouTubeWrite.Done, await _fixture.Mutes.SetAsync(User, link.Id, Channel, true, Ct));

        Assert.Equal([Channel, OtherChannel], (await _fixture.Mutes.GetAsync(User, Ct)).Order());
    }

    [Fact]
    public async Task Two_bell_toggles_both_count_when_one_waits_for_the_other()
    {
        var link = await _fixture.LinkAsync();
        _fixture.WhileHeld("mutes", () => _fixture.Mutes.SetAsync(User, link.Id, OtherChannel, true, Ct));

        Assert.Equal(YouTubeWrite.Done, await _fixture.Mutes.SetAsync(User, link.Id, Channel, true, Ct));
        await _fixture.Competitor;

        Assert.Equal([Channel, OtherChannel], (await _fixture.Mutes.GetAsync(User, Ct)).Order());
    }

    [Fact]
    public async Task Pruning_keeps_a_mute_set_while_it_waits_and_removes_the_stale_one()
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Mutes.SetAsync(User, link.Id, Channel, true, Ct);
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        var readAt = _fixture.Time.GetUtcNow();
        _fixture.BeforeWriteOf("link", () => _fixture.Mutes.SetAsync(User, link.Id, OtherChannel, true, Ct));

        Assert.Equal(YouTubeWrite.Done, await _fixture.Mutes.PruneAsync(User, link.Id, new HashSet<string>(), readAt, Ct));

        Assert.Equal([OtherChannel], await _fixture.Mutes.GetAsync(User, Ct));
    }

    [Fact]
    public async Task A_toggle_keeps_what_pruning_removed_meanwhile()
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Mutes.SetAsync(User, link.Id, Channel, true, Ct);
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        _fixture.BeforeWriteOf("link", () => _fixture.Mutes.PruneAsync(User, link.Id, new HashSet<string>(), _fixture.Time.GetUtcNow(), Ct));

        Assert.Equal(YouTubeWrite.Done, await _fixture.Mutes.SetAsync(User, link.Id, OtherChannel, true, Ct));

        Assert.Equal([OtherChannel], await _fixture.Mutes.GetAsync(User, Ct));
    }

    [Theory]
    [InlineData("title")]
    [InlineData("needs-relink")]
    [InlineData("mute")]
    [InlineData("seen")]
    [InlineData("state")]
    public async Task A_late_write_after_unlink_and_link_writes_nothing(string writer)
    {
        var old = await _fixture.LinkAsync();
        await _fixture.Account.UnlinkAsync(User, Ct);
        var current = await _fixture.LinkAsync();

        Assert.Equal(YouTubeWrite.Refused, await WriteAsync(writer, old.Id));

        await AssertOnlyTheLinkAsync(current);
    }

    // Both links have the version 1, so the version alone does not tell them apart.
    [Theory]
    [InlineData("title")]
    [InlineData("needs-relink")]
    [InlineData("mute")]
    [InlineData("seen")]
    [InlineData("state")]
    public async Task A_write_overtaken_by_unlink_and_link_writes_nothing(string writer)
    {
        var old = await _fixture.LinkAsync();
        YouTubeLink? current = null;
        _fixture.BeforeWriteOf("link", async () =>
        {
            await _fixture.Account.UnlinkAsync(User, Ct);
            current = await _fixture.LinkAsync();
        });

        Assert.Equal(YouTubeWrite.Refused, await WriteAsync(writer, old.Id));

        Assert.NotEqual(old.Id, current!.Id);
        await AssertOnlyTheLinkAsync(current);
    }

    [Fact]
    public async Task Retention_overtaken_by_unlink_and_link_leaves_the_new_link_and_its_mutes()
    {
        var old = await _fixture.LinkAsync();
        await _fixture.Mutes.SetAsync(User, old.Id, Channel, true, Ct);
        await _fixture.Links.MarkNeedsRelinkAsync(User, old.Id, YouTubeErrors.GrantRevoked, Ct);
        YouTubeLink? current = null;
        _fixture.BeforeWriteOf("link", async () =>
        {
            await _fixture.Account.UnlinkAsync(User, Ct);
            current = await _fixture.LinkAsync();
            await _fixture.Mutes.SetAsync(User, current.Id, OtherChannel, true, Ct);
            // As many versions as the old link had.
            await _fixture.Links.RefreshTitleAsync(User, current.Id, Renamed, Ct);
            current = await _fixture.StoredLinkAsync();
        });

        await _fixture.Db.RunAsync(async (transaction, stop) =>
        {
            Assert.Equal(0, await _fixture.Mutes.ClearAsync(transaction.Store, User, old.Id, stop));
            Assert.Equal(YouTubeWrite.Refused, await _fixture.Links.ForgetChannelAsync(transaction.Store, User, old.Id, stop));
            return true;
        }, Ct);

        Assert.Equal("Renamed", current!.Title);
        Assert.Equal(current, await _fixture.StoredLinkAsync());
        Assert.Equal([OtherChannel], await _fixture.Mutes.GetAsync(User, Ct));
    }

    [Theory]
    [InlineData("mute", "mutes")]
    [InlineData("seen", "seen/")]
    [InlineData("state", "yt:video000001")]
    public async Task An_unlink_waits_for_a_write_under_the_link_and_deletes_it(string writer, string row)
    {
        var link = await _fixture.LinkAsync();
        _fixture.WhileHeld(row == "seen/" ? YouTubeStoreKeys.Seen(Channel) : row, () => _fixture.Account.UnlinkAsync(User, Ct));

        Assert.Equal(YouTubeWrite.Done, await WriteAsync(writer, link.Id));
        await _fixture.Competitor;

        AssertNoRows();
    }

    [Theory]
    [InlineData("title")]
    [InlineData("needs-relink")]
    [InlineData("mute")]
    [InlineData("seen")]
    [InlineData("state")]
    public async Task A_write_waits_for_an_unlink_and_then_writes_nothing(string writer)
    {
        var link = await _fixture.LinkAsync();
        var outcome = YouTubeWrite.Done;
        _fixture.WhileHeld("link", async () => outcome = await WriteAsync(writer, link.Id));

        Assert.True((await _fixture.Account.UnlinkAsync(User, Ct)).IsOk);
        await _fixture.Competitor;

        Assert.Equal(YouTubeWrite.Refused, outcome);
        AssertNoRows();
    }

    [Fact]
    public async Task A_writer_that_always_loses_gives_up_as_busy()
    {
        var link = await _fixture.LinkAsync();
        var attempts = 0;
        _fixture.Db.BeforeWrite = id =>
        {
            attempts++;
            _fixture.Db.Put(User, FakeDatabase.StoreArea, "link", YouTubeRows.ToJson(link).GetRawText());
            return Task.CompletedTask;
        };

        Assert.Equal(YouTubeWrite.Busy, await WriteAsync("mute", link.Id));

        Assert.Equal(YouTubeRows.MaxAttempts, attempts);
        Assert.Empty(await _fixture.Mutes.GetAsync(User, Ct));
    }

    private async Task<YouTubeWrite> WriteAsync(string writer, Guid linkId) => writer switch
    {
        "title" => await _fixture.Links.RefreshTitleAsync(User, linkId, Renamed, Ct),
        "needs-relink" => await _fixture.Account.MarkNeedsRelinkAsync(User, linkId, YouTubeErrors.GrantRevoked, Ct),
        "mute" => await _fixture.Mutes.SetAsync(User, linkId, Channel, true, Ct),
        "seen" => (await _fixture.Seen.RecordAsync(User, linkId, [new YouTubeSighting(Channel, "video000001")], Ct)).Status,
        "state" => await _fixture.Writes.RunAsync(User, linkId, async (transaction, stop) =>
            await transaction.FeedStates.SetAsync(User, "yt:video000001", true, null, stop) is null ? YouTubeWrite.Refused : YouTubeWrite.Done, Ct),
        _ => throw new ArgumentOutOfRangeException(nameof(writer)),
    };

    private async Task AssertLinkOfTheOldClientAsync()
    {
        var stored = await _fixture.StoredLinkAsync();
        Assert.Equal(("needs-relink", "youtube.client_changed", AccountFixture.Client, (DateTimeOffset?)AccountFixture.Noon),
            (stored!.State, stored.Reason, stored.ClientIdAtLink, stored.NeedsRelinkSince));
        Assert.Equal(OtherClient, (await _fixture.Settings.GetAsync(Ct)).ClientId);
        Assert.Null(_fixture.CachedToken);
    }

    private async Task AssertOnlyTheLinkAsync(YouTubeLink current)
    {
        Assert.Equal(current, await _fixture.StoredLinkAsync());
        Assert.Equal(["link"], _fixture.Db.Names(User, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.StateArea));
    }

    private void AssertNoRows()
    {
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.SecretArea));
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.StateArea));
    }
}
