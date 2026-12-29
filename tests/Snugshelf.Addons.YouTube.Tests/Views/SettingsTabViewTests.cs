using System.Net;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The settings tab in every state of the account link.</summary>
public sealed class SettingsTabViewTests
{
    private const string Permissions = "openUrl https://myaccount.google.com/permissions";
    private const string Consent = "handoff https://media.example.org/account/youtube";
    private const string Unlink = "call unlinkYouTubeAccount";

    private readonly ViewFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AccountFixture Account => _fixture.Data.Account;

    [Fact]
    public async Task The_tab_of_a_linked_account_equals_the_built_in_one()
    {
        await Account.LinkAsync();

        Assert.Equal(ExpectedDocuments.Settings, ViewFixture.Json(await _fixture.SettingsAsync("de")));
    }

    [Theory]
    [InlineData("en", "No YouTube account linked.", "Link YouTube account")]
    [InlineData("de", "Kein YouTube-Konto verkn\u00fcpft.", "YouTube-Konto verkn\u00fcpfen")]
    public async Task Without_a_link_the_tab_offers_only_to_link(string language, string state, string label)
    {
        Account.StoreClient();

        Assert.Equal([(state, null), (label, Consent)], Rows(await _fixture.SettingsAsync(language)));
    }

    [Fact]
    public async Task Without_an_oauth_client_the_tab_names_the_admin_and_offers_nothing() =>
        Assert.Equal([("No YouTube account linked.", null), ("An admin has to add a Google OAuth client under Integrations.", null)],
            Rows(await _fixture.SettingsAsync()));

    [Fact]
    public async Task An_account_without_a_channel_of_its_own_is_linked_without_a_name()
    {
        Account.Google.ChannelAnswer = (HttpStatusCode.OK, """{"items":[]}""");
        await Account.LinkAsync();

        Assert.Equal([("Linked (the account has no channel of its own).", null), ("Unlink", Unlink), ("Manage access in your Google account", Permissions)],
            Rows(await _fixture.SettingsAsync()));
    }

    [Theory]
    [InlineData(YouTubeErrors.GrantRevoked, "en", "Access was revoked at Google or has expired.")]
    [InlineData(YouTubeErrors.ClientInvalid, "en", "Google rejects this server's OAuth client.")]
    [InlineData(YouTubeErrors.ClientUnauthorized, "en", "This server's OAuth client may no longer use this access.")]
    [InlineData(YouTubeErrors.TokenUnreadable, "en", "The stored access can no longer be read.")]
    [InlineData(YouTubeErrors.ClientChanged, "en", "An admin changed the Google OAuth client.")]
    [InlineData(YouTubeErrors.GrantRevoked, "de", "Der Zugriff wurde bei Google widerrufen oder ist abgelaufen.")]
    public async Task A_link_to_renew_shows_its_reason_and_offers_link_unlink_and_permissions(string reason, string language, string text)
    {
        var link = await Account.LinkAsync();
        await Account.Account.MarkNeedsRelinkAsync(Account.User, link.Id, reason, Ct);

        var rows = Rows(await _fixture.SettingsAsync(language));

        Assert.Equal((text, null), rows[1]);
        Assert.Equal([null, null, Consent, Unlink, Permissions], rows.Select(r => r.Action));
        Assert.Equal(language == "de" ? ("Die Verkn\u00fcpfung muss erneuert werden.", "Erneut verkn\u00fcpfen") : ("The link has to be renewed.", "Link again"),
            (rows[0].Text, rows[2].Text));
    }

    [Fact]
    public async Task Once_the_oauth_client_is_removed_a_link_can_be_deleted_but_not_renewed()
    {
        await Account.LinkAsync();
        Assert.True((await Account.Settings.SetAsync(new YouTubeSettingsInput(ClientId: ""), Ct)).IsOk);

        Assert.Equal(
        [
            ("The link has to be renewed.", null), ("An admin removed the Google OAuth client.", null),
            ("An admin has to add a Google OAuth client under Integrations.", null), ("Unlink", Unlink), ("Manage access in your Google account", Permissions),
        ], Rows(await _fixture.SettingsAsync()));
    }

    [Fact]
    public async Task The_tab_shows_neither_client_nor_token()
    {
        await Account.LinkAsync();
        var access = Account.CachedToken!;
        var refresh = Account.Db.Committed(Account.User, FakeDatabase.SecretArea, "refresh-token")!.Value;

        var json = ViewFixture.Json(await _fixture.SettingsAsync());

        Assert.All([AccountFixture.Client, AccountFixture.ClientSecret, access, refresh], value => Assert.DoesNotContain(value, json, StringComparison.Ordinal));
    }

    /// <summary>The text or label of every block of the section with what its action does.</summary>
    private static List<(string? Text, string? Action)> Rows(ViewDocument? document) =>
        [.. ViewFixture.Section(document, "account").Block.Children!.Select(b => ((b.Props!.GetValueOrDefault("text") ?? b.Props!["label"]).AsString(), b.Action switch
        {
            HandoffAction handoff => "handoff " + handoff.Url.AsString(),
            CallAction call => "call " + call.Operation,
            OpenUrlAction open => "openUrl " + open.Url.AsString(),
            _ => null,
        }))];
}
