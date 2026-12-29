namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The OAuth client: what a request keeps, replaces and removes, and what a change does to the links.</summary>
public sealed class YouTubeSettingsServiceTests
{
    private const string OtherClient = "client-2.apps.example";

    private readonly AccountFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Null_keeps_empty_removes_and_a_value_replaces()
    {
        Assert.Equal(new YouTubeSettingsView("one", true), await SetAsync("one", "secret-1"));
        Assert.Equal(new YouTubeSettingsView("two", true), await SetAsync("two", null));
        Assert.Equal(new YouTubeCredentials("two", "secret-1"), await _fixture.Settings.CredentialsAsync(Ct));
        Assert.Equal(new YouTubeSettingsView("two", false), await SetAsync(null, ""));
        Assert.Equal(new YouTubeSettingsView(null, false), await SetAsync("", null));

        Assert.Empty(_fixture.Db.Names(null, FakeDatabase.StoreArea));
        Assert.Empty(_fixture.Db.Names(null, FakeDatabase.SecretArea));
    }

    [Theory]
    [InlineData(300, 500, true)]
    [InlineData(301, 500, false)]
    [InlineData(300, 501, false)]
    public async Task Client_and_secret_have_a_length_limit(int client, int secret, bool accepted)
    {
        var result = await _fixture.Settings.SetAsync(new YouTubeSettingsInput(new string('c', client), new string('s', secret)), Ct);

        Assert.Equal(accepted, result.IsOk);
        if (accepted)
            return;
        Assert.Equal((400, "youtube.settings_invalid", "length", 300, 500),
            (result.Status, result.Code, result.Variant, result.Arguments!["clientMax"], result.Arguments["secretMax"]));
        Assert.Empty(_fixture.Db.Names(null, FakeDatabase.SecretArea));
    }

    [Theory]
    [InlineData("a b", null)]
    [InlineData(null, "a\tb")]
    [InlineData(null, "a\u0001b")]
    public async Task Spaces_and_control_characters_are_refused(string? client, string? secret) =>
        Assert.Equal("youtube.settings_invalid", (await _fixture.Settings.SetAsync(new YouTubeSettingsInput(client, secret), Ct)).Code);

    [Fact]
    public async Task An_unreadable_secret_counts_as_stored_but_not_as_configured()
    {
        _fixture.StoreClient(secret: null);
        _fixture.Db.PutUnreadableSecret(null, "oauth-client-secret");

        Assert.Equal(new YouTubeSettingsView(AccountFixture.Client, true), await _fixture.Settings.GetAsync(Ct));
        Assert.False((await _fixture.Settings.CredentialsAsync(Ct)).OAuthConfigured);
    }

    [Theory]
    [InlineData(OtherClient, "youtube.client_changed")]
    [InlineData("", "youtube.oauth_not_configured")]
    public async Task Another_client_marks_every_active_link_and_drops_the_tokens(string client, string reason)
    {
        // More links than a page of 500 holds.
        await _fixture.LinkAsync();
        var users = Enumerable.Range(1, 501).Select(i => new Guid($"0193d0a0-0000-7000-9000-{i:D12}")).ToList();
        var row = _fixture.Db.Committed(_fixture.User, FakeDatabase.StoreArea, "link")!.Value;
        users.ForEach(user =>
        {
            _fixture.Db.Users.Add(user);
            _fixture.Db.Put(user, FakeDatabase.StoreArea, "link", row);
        });
        var unreadable = users[0];
        _fixture.Db.Put(unreadable, FakeDatabase.StoreArea, "link", "[1]");
        _fixture.Time.Advance(TimeSpan.FromHours(1));

        await SetAsync(client, null);

        foreach (var user in users.Skip(1).Prepend(_fixture.User))
        {
            var link = await _fixture.StoredLinkAsync(user);
            Assert.Equal(("needs-relink", reason, (DateTimeOffset?)AccountFixture.Noon.AddHours(1)), (link!.State, link.Reason, link.NeedsRelinkSince));
        }
        Assert.Equal("[1]", _fixture.Db.Committed(unreadable, FakeDatabase.StoreArea, "link")!.Value);
        Assert.Null(_fixture.CachedToken);
    }

    [Fact]
    public async Task The_same_client_or_a_new_secret_marks_nothing()
    {
        var link = await _fixture.LinkAsync();

        await SetAsync(AccountFixture.Client, "secret-2");

        Assert.Equal(link, await _fixture.StoredLinkAsync());
        Assert.Equal("access-1", _fixture.CachedToken);
    }

    [Fact]
    public async Task A_link_already_broken_keeps_its_reason()
    {
        var link = await _fixture.LinkAsync();
        await _fixture.Links.MarkNeedsRelinkAsync(_fixture.User, link.Id, YouTubeErrors.GrantRevoked, Ct);

        await SetAsync(OtherClient, null);

        Assert.Equal("youtube.grant_revoked", (await _fixture.StoredLinkAsync())!.Reason);
    }

    [Fact]
    public async Task A_full_store_changes_neither_client_nor_secret()
    {
        _fixture.StoreClient();
        _fixture.Db.IsFull = true;

        var result = await _fixture.Settings.SetAsync(new YouTubeSettingsInput("a-much-longer-" + OtherClient, "secret-2"), Ct);

        Assert.Equal((409, "addon.store_limit"), (result.Status, result.Code));
        Assert.Equal(new YouTubeCredentials(AccountFixture.Client, AccountFixture.ClientSecret), await _fixture.Settings.CredentialsAsync(Ct));
    }

    private async Task<YouTubeSettingsView> SetAsync(string? client, string? secret) =>
        (await _fixture.Settings.SetAsync(new YouTubeSettingsInput(client, secret), Ct)).Value!;
}
