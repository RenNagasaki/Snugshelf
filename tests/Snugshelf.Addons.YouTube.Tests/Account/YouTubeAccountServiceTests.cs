using System.Net;
using System.Security.Cryptography;
using System.Text;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>Link, relink, unlink, access tokens and the deletion of a user.</summary>
public sealed class YouTubeAccountServiceTests
{
    private const string LockName = "addon:100:snugshelf.youtube:account:0193d0a0-0000-7000-8000-00000000000a";

    private readonly AccountFixture _fixture = new();
    private readonly List<Guid> _changed = [];

    public YouTubeAccountServiceTests() => _fixture.Account.LinkChanged += _changed.Add;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid User => _fixture.User;

    private string? StoredToken => _fixture.Db.Committed(User, FakeDatabase.SecretArea, "refresh-token")?.Value;

    [Fact]
    public async Task The_consent_url_carries_pkce_and_a_state()
    {
        _fixture.StoreClient();

        var url = (await _fixture.Account.StartAsync(User, AccountFixture.RedirectUri, Ct)).Value!.Url;

        var query = AccountFixture.Query(url);
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?client_id=client-1.apps.example&redirect_uri=https%3A%2F%2Fmedia.example.org%2Fapi%2Fv1%2Fyoutube%2Foauth%2Fcallback&response_type=code&", url, StringComparison.Ordinal);
        Assert.Equal(("https://www.googleapis.com/auth/youtube.readonly", "S256", "offline", "consent", "false"),
            (query["scope"], query["code_challenge_method"], query["access_type"], query["prompt"], query["include_granted_scopes"]));
        Assert.Equal((43, 43), (query["state"].Length, query["code_challenge"].Length));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("client", null)]
    [InlineData(null, "secret")]
    public async Task Without_client_and_secret_no_link_starts(string? client, string? secret)
    {
        await _fixture.Settings.SetAsync(new YouTubeSettingsInput(client, secret), Ct);

        var result = await _fixture.Account.StartAsync(User, AccountFixture.RedirectUri, Ct);

        Assert.Equal((409, "youtube.oauth_not_configured"), (result.Status, result.Code));
        Assert.Equal(new YouTubeAccountView(false, "none", null, null, null), await _fixture.Account.GetAsync(User, Ct));
    }

    [Fact]
    public async Task A_link_stores_token_channel_and_audit_and_starts_the_feed_job()
    {
        var link = await _fixture.LinkAsync();

        Assert.Equal(new YouTubeLink(link.Id, AccountFixture.OwnChannel, "My channel", AccountFixture.Noon, AccountFixture.Noon, AccountFixture.Client, "active", null,
            AccountFixture.Noon, null), link);
        Assert.Equal(("refresh-1", "access-1"), (StoredToken, _fixture.CachedToken));
        Assert.Equal([$"account-linked {{}} {User} {User}"], _fixture.Db.Audits);
        Assert.Equal(["feeds"], _fixture.Jobs.Queued);
        Assert.Equal([User], _changed);
        Assert.Equal(new YouTubeAccountView(true, "active", null, "My channel", AccountFixture.Noon), await _fixture.Account.GetAsync(User, Ct));
    }

    [Fact]
    public async Task The_exchange_sends_the_verifier_of_the_challenge()
    {
        _fixture.StoreClient();
        string? form = null;
        var url = (await _fixture.Account.StartAsync(User, AccountFixture.RedirectUri, Ct)).Value!.Url;
        _fixture.Google.OnForm = body => form ??= body;

        await _fixture.Account.CallbackAsync(AccountFixture.Query(url)["state"], "code-1", null, Ct);

        var sent = AccountFixture.Query("https://x.example/?" + form);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(sent["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal((AccountFixture.Query(url)["code_challenge"], "code-1"), (challenge, sent["code"]));
    }

    [Fact]
    public async Task No_feed_job_without_a_youtube_library_and_a_failed_start_does_not_fail_the_link()
    {
        _fixture.Libraries.Visible.Clear();
        await _fixture.LinkAsync();
        Assert.Empty(_fixture.Jobs.Queued);

        _fixture.Libraries.Visible.Add(new(Guid.Empty, "YouTube", "youtube"));
        _fixture.Jobs.Failure = new InvalidOperationException("no job");
        Assert.Null(await _fixture.CallbackAsync());
        Assert.StartsWith("Warning: Could not queue the YouTube feed job", Assert.Single(_fixture.Logs.Lines), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("needs-relink")]
    public async Task A_relink_gets_a_new_id_and_keeps_the_link_date(string previous)
    {
        var first = await _fixture.LinkAsync();
        if (previous == "needs-relink")
            await _fixture.Account.MarkNeedsRelinkAsync(User, first.Id, YouTubeErrors.GrantRevoked, Ct);
        _fixture.Time.Advance(TimeSpan.FromHours(2));
        _fixture.Google.ChannelAnswer = (HttpStatusCode.InternalServerError, "{}");

        var second = await _fixture.LinkAsync();

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first with { Id = second.Id, FeedBaselineAt = AccountFixture.Noon.AddHours(2) }, second);
        Assert.Equal(("refresh-2", "access-2"), (StoredToken, _fixture.CachedToken));
        Assert.Equal($$"""account-relinked {"previousState":"{{previous}}"} {{User}} {{User}}""", _fixture.Db.Audits[^1]);
    }

    [Fact]
    public async Task An_account_without_a_channel_has_no_title()
    {
        _fixture.Google.ChannelAnswer = (HttpStatusCode.OK, """{"items":[]}""");

        var link = await _fixture.LinkAsync();

        Assert.Equal((null, null, (DateTimeOffset?)AccountFixture.Noon), (link.ChannelId, link.Title, link.TitleRefreshedAt));
    }

    [Fact]
    public async Task A_state_works_once_and_only_the_newest_of_a_user_counts()
    {
        _fixture.StoreClient();
        var older = await _fixture.StartAsync();
        var newer = await _fixture.StartAsync();

        Assert.Equal("youtube.oauth_state_invalid", await _fixture.Account.CallbackAsync(older, "code-1", null, Ct));
        Assert.Null(await _fixture.Account.CallbackAsync(newer, "code-1", null, Ct));
        Assert.Equal("youtube.oauth_state_invalid", await _fixture.Account.CallbackAsync(newer, "code-1", null, Ct));
        Assert.Equal("youtube.oauth_state_invalid", await _fixture.Account.CallbackAsync(null, "code-1", null, Ct));
    }

    [Fact]
    public async Task A_state_ends_after_ten_minutes()
    {
        _fixture.StoreClient();
        var state = await _fixture.StartAsync();
        _fixture.Time.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal("youtube.oauth_state_invalid", await _fixture.Account.CallbackAsync(state, "code-1", null, Ct));
    }

    [Theory]
    [InlineData("code-1", "access_denied")]
    [InlineData(null, null)]
    public async Task A_refused_consent_ends_the_attempt(string? code, string? error)
    {
        _fixture.StoreClient();
        var state = await _fixture.StartAsync();

        Assert.Equal("youtube.oauth_denied", await _fixture.Account.CallbackAsync(state, code, error, Ct));
        Assert.Equal("youtube.oauth_state_invalid", await _fixture.Account.CallbackAsync(state, "code-1", null, Ct));
        Assert.Empty(_fixture.Google.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"access_token":"a","expires_in":3600}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")]
    public async Task An_exchange_without_a_refresh_token_stores_nothing(HttpStatusCode status, string body)
    {
        _fixture.StoreClient();
        _fixture.Google.TokenAnswer = (status, body);

        Assert.Equal("youtube.oauth_failed", await _fixture.CallbackAsync());
        Assert.Null(await _fixture.StoredLinkAsync());
    }

    [Fact]
    public async Task A_user_deleted_during_the_consent_leaves_nothing()
    {
        _fixture.StoreClient();
        _fixture.Google.Before = name =>
        {
            if (name == "channel")
                _fixture.Db.RemoveUser(User);
            return Task.CompletedTask;
        };

        Assert.Equal("youtube.oauth_failed", await _fixture.CallbackAsync());

        Assert.Null(StoredToken);
        Assert.Empty(_fixture.Db.Audits);
        Assert.Null(_fixture.CachedToken);
    }

    [Fact]
    public async Task A_full_store_refuses_the_link_and_keeps_nothing_of_it()
    {
        _fixture.StoreClient();
        _fixture.Db.IsFull = true;

        Assert.Equal("youtube.oauth_failed", await _fixture.CallbackAsync());

        Assert.Null(StoredToken);
        Assert.Null(_fixture.CachedToken);
        Assert.Equal(["exchange", "channel"], _fixture.Google.Requests);
        Assert.Equal(["Warning: A YouTube account could not be linked, the store of the addon is full"], _fixture.Logs.Lines);
    }

    [Fact]
    public async Task The_new_access_token_is_kept_only_after_the_commit()
    {
        _fixture.StoreClient();
        var during = "nothing read";
        _fixture.Db.AfterWrite = id =>
        {
            if (id.Name == "link")
                during = _fixture.CachedToken;
            return Task.CompletedTask;
        };

        await _fixture.CallbackAsync();

        Assert.Equal((null, "access-1"), (during, _fixture.CachedToken));
    }

    [Fact]
    public async Task An_unlink_deletes_everything_of_the_user_and_then_revokes()
    {
        var link = await _fixture.LinkAsync();
        await FillAsync(link.Id);
        var rowsAtRevoke = -1;
        _fixture.Google.Before = _ =>
        {
            rowsAtRevoke = _fixture.Db.Names(User, FakeDatabase.StoreArea).Count;
            return Task.CompletedTask;
        };

        var result = await _fixture.Account.UnlinkAsync(User, Ct);

        Assert.True(result.IsOk);
        AssertNothingLeft();
        Assert.Equal(["other:1"], _fixture.Db.Names(User, FakeDatabase.NotificationArea));
        Assert.Equal((0, "revoke refresh-1"), (rowsAtRevoke, _fixture.Google.Requests[^1]));
        Assert.Equal($"account-unlinked {{}} {User} {User}", _fixture.Db.Audits[^1]);
        Assert.Equal([User, User], _changed);
        Assert.Null(_fixture.CachedToken);
    }

    [Fact]
    public async Task A_failed_revoke_still_unlinks_and_is_logged()
    {
        await _fixture.LinkAsync();
        _fixture.Google.RevokeStatus = HttpStatusCode.ServiceUnavailable;

        Assert.True((await _fixture.Account.UnlinkAsync(User, Ct)).IsOk);

        Assert.Null(await _fixture.StoredLinkAsync());
        Assert.Equal(["Warning: Revoking a YouTube token at Google failed; the account is unlinked here"], _fixture.Logs.Lines);
    }

    [Fact]
    public async Task A_link_with_an_unreadable_token_can_be_unlinked()
    {
        await _fixture.LinkAsync();
        _fixture.Db.PutUnreadableSecret(User, "refresh-token");

        Assert.True((await _fixture.Account.UnlinkAsync(User, Ct)).IsOk);

        AssertNothingLeft();
        Assert.Equal(["exchange", "channel"], _fixture.Google.Requests);
    }

    [Fact]
    public async Task An_unlink_without_a_link_is_404_and_leaves_no_audit()
    {
        var result = await _fixture.Account.UnlinkAsync(User, Ct);

        Assert.Equal((404, "youtube.not_linked"), (result.Status, result.Code));
        Assert.Empty(_fixture.Db.Audits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_and_unlink_wait_ten_seconds_for_the_lock_of_the_user(bool unlink)
    {
        var link = await _fixture.LinkAsync();
        await using var held = await _fixture.Locks.TryAcquireAsync(LockName, Ct);
        Assert.NotNull(held);

        var waiting = unlink ? UnlinkCodeAsync() : _fixture.CallbackAsync();
        await _fixture.Locks.Waiting.Task;
        _fixture.Time.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        Assert.False(waiting.IsCompleted);
        _fixture.Time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal("youtube.busy", await waiting);
        Assert.Equal((link, "refresh-1"), (await _fixture.StoredLinkAsync(), StoredToken));

        async Task<string?> UnlinkCodeAsync() => (await _fixture.Account.UnlinkAsync(User, Ct)).Code;
    }

    [Fact]
    public async Task An_unlink_goes_on_when_the_feed_run_lets_go_of_the_lock()
    {
        await _fixture.LinkAsync();
        var run = await _fixture.Account.LockAsync(User, Ct);
        var unlink = _fixture.Account.UnlinkAsync(User, Ct);
        await _fixture.Locks.Waiting.Task;

        await run!.DisposeAsync();

        Assert.True((await unlink).IsOk);
        Assert.Null(await _fixture.StoredLinkAsync());
    }

    [Fact]
    public async Task An_access_token_is_reused_until_a_minute_before_it_expires()
    {
        var link = await _fixture.LinkAsync();

        _fixture.Time.Advance(TimeSpan.FromSeconds(3539));
        Assert.Equal(new YouTubeAccess(User, link.Id, "access-1"), (await AccessAsync()).Value);
        _fixture.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new YouTubeAccess(User, link.Id, "access-2"), (await AccessAsync()).Value);
        Assert.Equal(new YouTubeAccess(User, link.Id, "access-2"), (await AccessAsync()).Value);

        Assert.Equal(["exchange", "channel", "refresh"], _fixture.Google.Requests);
    }

    [Fact]
    public async Task Callers_at_the_same_time_share_one_refresh_and_a_cancelled_one_does_not_end_it()
    {
        await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Google.Before = _ => release.Task;
        using var gone = new CancellationTokenSource();

        var first = _fixture.Account.AccessAsync(User, gone.Token);
        var second = AccessAsync();
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();

        Assert.Equal("access-2", (await second).Value!.Token);
        Assert.Equal(["exchange", "channel", "refresh"], _fixture.Google.Requests);
    }

    [Fact]
    public async Task A_rejected_token_is_dropped_but_not_the_one_fetched_since()
    {
        await _fixture.LinkAsync();
        var rejected = (await AccessAsync()).Value!;

        _fixture.Account.Reject(rejected);
        Assert.Equal("access-2", (await AccessAsync()).Value!.Token);
        _fixture.Account.Reject(rejected);

        Assert.Equal("access-2", _fixture.CachedToken);
    }

    [Theory]
    [InlineData("invalid_grant", "youtube.grant_revoked")]
    [InlineData("invalid_client", "youtube.client_invalid")]
    [InlineData("unauthorized_client", "youtube.client_unauthorized")]
    public async Task A_refused_refresh_needs_a_relink(string error, string reason)
    {
        var link = await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        _fixture.Google.TokenAnswer = (HttpStatusCode.BadRequest, $$"""{"error":"{{error}}"}""");

        var result = await AccessAsync();

        Assert.Equal((409, "youtube.needs_relink"), (result.Status, result.Code));
        Assert.Equal(link with { State = "needs-relink", Reason = reason, NeedsRelinkSince = AccountFixture.Noon }, await _fixture.StoredLinkAsync());
    }

    [Fact]
    public async Task A_google_that_cannot_be_reached_keeps_the_link_active()
    {
        var link = await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        _fixture.Google.TokenAnswer = (HttpStatusCode.ServiceUnavailable, "down");

        var result = await AccessAsync();

        Assert.Equal((502, "youtube.unreachable", "google"), (result.Status, result.Code, result.Variant));
        Assert.Equal(link, await _fixture.StoredLinkAsync());
    }

    [Theory]
    [InlineData("other client", "youtube.client_changed")]
    [InlineData("no client", "youtube.oauth_not_configured")]
    [InlineData("no token", "youtube.token_unreadable")]
    [InlineData("unreadable token", "youtube.token_unreadable")]
    [InlineData("unreadable secret", "youtube.oauth_not_configured")]
    public async Task A_link_that_cannot_be_used_is_marked_without_asking_google(string damage, string reason)
    {
        await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        switch (damage)
        {
            case "other client":
                _fixture.StoreClient("client-2.apps.example");
                break;
            case "no client":
                await _fixture.Db.Store.DeleteAsync(AddonStoreTarget.Global(), "oauth-client", null, Ct);
                break;
            case "no token":
                await _fixture.Db.Secrets.DeleteForUserAsync(User, "refresh-token", Ct);
                break;
            case "unreadable token":
                _fixture.Db.PutUnreadableSecret(User, "refresh-token");
                break;
            default:
                _fixture.Db.PutUnreadableSecret(null, "oauth-client-secret");
                break;
        }

        Assert.Equal("youtube.needs_relink", (await AccessAsync()).Code);

        Assert.Equal(reason, (await _fixture.StoredLinkAsync())!.Reason);
        Assert.Equal(["exchange", "channel"], _fixture.Google.Requests);
    }

    [Fact]
    public async Task No_access_without_a_link()
    {
        _fixture.StoreClient();

        var result = await AccessAsync();

        Assert.Equal((409, "youtube.not_linked"), (result.Status, result.Code));
    }

    [Fact]
    public async Task A_refresh_refused_for_a_replaced_token_does_not_break_the_new_link()
    {
        await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        YouTubeLink? relinked = null;
        _fixture.Google.Before = async name =>
        {
            if (name != "refresh")
                return;
            _fixture.Google.Before = null;
            relinked = await _fixture.LinkAsync();
            _fixture.Google.TokenAnswer = (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
        };

        var result = await AccessAsync();

        Assert.Equal(new YouTubeAccess(User, relinked!.Id, "access-2"), result.Value);
        Assert.Equal(relinked, await _fixture.StoredLinkAsync());
    }

    [Fact]
    public async Task A_token_refreshed_during_an_unlink_is_not_kept()
    {
        await _fixture.LinkAsync();
        _fixture.ForgetTokens();
        _fixture.Google.Before = async name =>
        {
            if (name == "refresh")
                await _fixture.Account.UnlinkAsync(User, Ct);
        };

        await AccessAsync();

        Assert.Null(_fixture.CachedToken);
        Assert.Equal("youtube.not_linked", (await AccessAsync()).Code);
    }

    [Fact]
    public async Task A_deleted_user_is_revoked_after_the_commit()
    {
        await _fixture.LinkAsync();
        AddonAfterCommitAction? after = null;
        await _fixture.Db.RunAsync(async (transaction, stop) =>
        {
            after = await YouTubeAccountService.OnUserDeletingAsync(new AddonUserDeleting(User, transaction.Store, transaction.Secrets, _fixture), stop);
            return true;
        }, Ct);
        Assert.Equal(["exchange", "channel"], _fixture.Google.Requests);
        Assert.Null(await _fixture.StoredLinkAsync(User));
        _fixture.Db.RemoveUser(User);

        await after!(_fixture, Ct);

        Assert.Equal("revoke refresh-1", _fixture.Google.Requests[^1]);
        Assert.Null(_fixture.CachedToken);
        Assert.Equal([User, User], _changed);
    }

    [Fact]
    public async Task A_failed_revoke_of_a_deleted_user_is_logged()
    {
        await _fixture.LinkAsync();
        _fixture.Google.RevokeStatus = HttpStatusCode.ServiceUnavailable;

        await (await DeletingAsync())!(_fixture, Ct);

        Assert.Equal(["Warning: Revoking a YouTube token at Google failed; the account is unlinked here"], _fixture.Logs.Lines);
    }

    [Fact]
    public async Task A_deleted_user_without_a_link_leaves_nothing_to_do() => Assert.Null(await DeletingAsync());

    [Fact]
    public async Task A_deleted_user_with_an_unreadable_token_is_forgotten_without_a_revoke()
    {
        await _fixture.LinkAsync();
        _fixture.Db.PutUnreadableSecret(User, "refresh-token");

        await (await DeletingAsync())!(_fixture, Ct);

        Assert.Null(_fixture.CachedToken);
        Assert.Equal(["exchange", "channel"], _fixture.Google.Requests);
    }

    [Fact]
    public async Task No_log_line_or_audit_entry_contains_a_token_or_the_client_secret()
    {
        await _fixture.LinkAsync();
        await AccessAsync();
        _fixture.Google.RevokeStatus = HttpStatusCode.ServiceUnavailable;
        _fixture.Jobs.Failure = new InvalidOperationException("no job");
        await _fixture.LinkAsync();
        await _fixture.Account.UnlinkAsync(User, Ct);

        var written = string.Join('\n', _fixture.Logs.Lines.Concat(_fixture.Db.Audits));

        Assert.Equal((2, 3), (_fixture.Logs.Lines.Count, _fixture.Db.Audits.Count));
        Assert.All(["refresh-1", "refresh-2", "access-1", "access-2", AccountFixture.ClientSecret], secret => Assert.DoesNotContain(secret, written, StringComparison.Ordinal));
    }

    private Task<YouTubeResult<YouTubeAccess>> AccessAsync() => _fixture.Account.AccessAsync(User, Ct);

    private Task<AddonAfterCommitAction?> DeletingAsync() =>
        YouTubeAccountService.OnUserDeletingAsync(new AddonUserDeleting(User, _fixture.Db.Store, _fixture.Db.Secrets, _fixture), Ct);

    private async Task FillAsync(Guid linkId)
    {
        await _fixture.Mutes.SetAsync(User, linkId, AccountFixture.Channel, true, Ct);
        await _fixture.Seen.RecordAsync(User, linkId, [.. Enumerable.Range(0, 40).Select(i => new YouTubeSighting($"UC{i:D22}", "video000001"))], Ct);
        await _fixture.Db.States.SetAsync(User, "yt:video000001", true, null, Ct);
        _fixture.Db.Put(User, FakeDatabase.NotificationArea, "video:1", "note");
        _fixture.Db.Put(User, FakeDatabase.NotificationArea, "other:1", "note");
        Assert.True(_fixture.Db.Names(User, FakeDatabase.StoreArea).Count > 10);
    }

    private void AssertNothingLeft()
    {
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.SecretArea));
        Assert.Empty(_fixture.Db.Names(User, FakeDatabase.StateArea));
        Assert.DoesNotContain("video:1", _fixture.Db.Names(User, FakeDatabase.NotificationArea));
    }
}
