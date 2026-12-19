using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Keys;

/// <summary>
/// Sofort-Rotation (D33, M0 T12) über <c>POST /admin/keys/rotate</c> und das CLI <c>keys rotate --now</c>:
/// alte Access-Tokens → 401, mit <c>revokeLogins</c> auch jeder Refresh, Passwort- und Policy-Prüfung, CLI nur bei
/// gestopptem Server. Bild-Tokens kommen mit T13, hier nur der Wechsel der <c>kid</c> des HMAC-Schlüssels.
/// </summary>
public sealed class KeyRotationTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";
    private const string RotatePath = "/api/v1/admin/keys/rotate";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record SignedIn(AuthHost Host, User Root, AuthTokens RootTokens, User Bob, AuthTokens BobTokens);

    private async Task<SignedIn> SignedInAsync(DatabaseKind kind)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        return new SignedIn(host, root, await host.LoginAsync("root", Password, Ct), bob, await host.LoginAsync("bob", Password, Ct));
    }

    private static Task<HttpResponseMessage> RotateAsync(AuthHost host, string accessToken, object body) =>
        host.SendJsonAsync(HttpMethod.Post, RotatePath, accessToken, body, Ct);

    private static async Task<(int Code, string Output, string Error)> CliAsync(AuthHost host, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await KeysCommand.RunAsync(args, host.CliConfiguration(), output, error, Ct, host.Clock);
        return (code, output.ToString(), error.ToString());
    }

    private static async Task<Dictionary<Guid, long>> GenerationsAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.Users.AsNoTracking().Where(u => !u.IsSystem).ToDictionaryAsync(u => u.Id, u => u.TokenGeneration, Ct);
    }

    private static async Task<JsonObject> SingleRotationAuditAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        var audit = await db.SecurityAudits.AsNoTracking().SingleAsync(a => a.Kind == SecurityAuditKind.KeysRotated, Ct);
        return JsonNode.Parse(audit.Detail)!.AsObject();
    }

    private static async Task AssertRevokedAsync(AuthHost host, string accessToken)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", accessToken, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemCodes.TokenRevoked, await AuthHost.CodeAsync(response, Ct));
    }

    private static async Task AssertRefreshRevokedAsync(AuthHost host, string refreshToken)
    {
        using var response = await host.RefreshResponseAsync(refreshToken, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(response, Ct));
    }

    private static async Task AssertNoticeAsync(AuthHost host)
    {
        var tokens = await host.LoginAsync("root", Password, Ct);
        using var notices = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", tokens.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, notices.StatusCode);
        Assert.Contains(KeyRotationService.NoticeCode, await notices.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rotate_with_revokeLogins_rejects_old_access_tokens_and_every_refresh(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var keys = s.Host.Service<ISigningKeys>();
        var oldMediaKid = keys.Current(SigningKeyPurpose.MediaUrl).Kid;
        var oldAccessKid = keys.Current(SigningKeyPurpose.AccessToken).Kid;
        var pseudonym = s.Host.Service<IPseudonymizer>().Pseudonymize(PseudonymPurpose.Audit, s.Bob.Id);
        var before = await GenerationsAsync(s.Host);

        using (var response = await RotateAsync(s.Host, s.RootTokens.AccessToken, new { password = Password }))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await AssertRevokedAsync(s.Host, s.RootTokens.AccessToken);
        await AssertRevokedAsync(s.Host, s.BobTokens.AccessToken);
        await AssertRefreshRevokedAsync(s.Host, s.RootTokens.RefreshToken);
        await AssertRefreshRevokedAsync(s.Host, s.BobTokens.RefreshToken);
        var after = await GenerationsAsync(s.Host);
        Assert.All(before, b => Assert.Equal(b.Value + 1, after[b.Key]));
        // T13 signiert Bild-Tokens mit dem HMAC-Schlüssel: Die alte kid gilt sofort nicht mehr.
        Assert.Null(keys.Find(SigningKeyPurpose.MediaUrl, oldMediaKid));
        Assert.Null(keys.Find(SigningKeyPurpose.AccessToken, oldAccessKid));
        Assert.Single(keys.Valid(SigningKeyPurpose.MediaUrl));
        Assert.Equal(pseudonym, s.Host.Service<IPseudonymizer>().Pseudonymize(PseudonymPurpose.Audit, s.Bob.Id));

        var detail = await SingleRotationAuditAsync(s.Host);
        Assert.Equal("api", detail["source"]!.GetValue<string>());
        Assert.True(detail["revokeLogins"]!.GetValue<bool>());
        await using (var db = await s.Host.DbAsync(Ct))
            Assert.Equal(s.Root.Id, (await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.KeysRotated, Ct)).ActorId);
        // Eine neue Anmeldung gilt sofort.
        await AssertNoticeAsync(s.Host);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rotate_without_revokeLogins_keeps_sign_ins_after_a_refresh(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var before = await GenerationsAsync(s.Host);

        using (var response = await RotateAsync(s.Host, s.RootTokens.AccessToken, new { password = Password, revokeLogins = false }))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await AssertRevokedAsync(s.Host, s.RootTokens.AccessToken);
        var refreshed = await s.Host.RefreshAsync(s.RootTokens.RefreshToken, Ct);
        Assert.Equal(HttpStatusCode.OK, await s.Host.ProbeAdminAsync(refreshed.AccessToken, Ct));
        await s.Host.RefreshAsync(s.BobTokens.RefreshToken, Ct);
        Assert.Equal(before, await GenerationsAsync(s.Host));
        Assert.False((await SingleRotationAuditAsync(s.Host))["revokeLogins"]!.GetValue<bool>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_password_is_403_keeps_the_keys_and_is_throttled(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var kid = s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid;

        using (var missing = await RotateAsync(s.Host, s.RootTokens.AccessToken, new { }))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        // Die ersten FreeAttempts Fehlversuche bleiben frei, der nächste setzt die Wartezeit.
        for (var i = 0; i <= FailedAttemptThrottle.FreeAttempts; i++)
        {
            using var wrong = await RotateAsync(s.Host, s.RootTokens.AccessToken, new { password = "wrong password" });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Equal(ProblemCodes.InvalidCredentials, await AuthHost.CodeAsync(wrong, Ct));
        }
        using (var throttled = await RotateAsync(s.Host, s.RootTokens.AccessToken, new { password = Password }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
            Assert.NotNull(throttled.Headers.RetryAfter);
        }

        Assert.Equal(kid, s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid);
        Assert.Equal(HttpStatusCode.OK, await s.Host.ProbeAdminAsync(s.RootTokens.AccessToken, Ct));
        await using var db = await s.Host.DbAsync(Ct);
        Assert.False(await db.SecurityAudits.AnyAsync(a => a.Kind == SecurityAuditKind.KeysRotated, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Non_admins_cannot_rotate(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var kid = s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid;

        using var response = await RotateAsync(s.Host, s.BobTokens.AccessToken, new { password = Password });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(kid, s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_refuses_while_the_server_runs(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var kid = s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid;
        var before = await GenerationsAsync(s.Host);

        var (code, _, error) = await CliAsync(s.Host, "rotate", "--now");

        Assert.Equal(ExitCodes.InstanceLocked, code);
        Assert.Contains("stopped server", error, StringComparison.Ordinal);
        Assert.Equal(kid, s.Host.Service<ISigningKeys>().Current(SigningKeyPurpose.AccessToken).Kid);
        Assert.Equal(before, await GenerationsAsync(s.Host));
        Assert.Equal(HttpStatusCode.OK, await s.Host.ProbeAdminAsync(s.RootTokens.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_rotates_on_a_stopped_server_and_revokes_all_sign_ins(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var before = await GenerationsAsync(s.Host);
        await s.Host.StopAsync();

        var (code, output, error) = await CliAsync(s.Host, "rotate", "--now");

        Assert.True(code == ExitCodes.Ok, error);
        Assert.Contains("revoked", output, StringComparison.Ordinal);
        await s.Host.StartAgainAsync(Ct);
        await AssertRevokedAsync(s.Host, s.RootTokens.AccessToken);
        await AssertRefreshRevokedAsync(s.Host, s.RootTokens.RefreshToken);
        await AssertRefreshRevokedAsync(s.Host, s.BobTokens.RefreshToken);
        var after = await GenerationsAsync(s.Host);
        Assert.All(before, b => Assert.Equal(b.Value + 1, after[b.Key]));
        var detail = await SingleRotationAuditAsync(s.Host);
        Assert.Equal("cli", detail["source"]!.GetValue<string>());
        Assert.True(detail["revokeLogins"]!.GetValue<bool>());
        await AssertNoticeAsync(s.Host);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_keep_logins_replaces_access_tokens_only(DatabaseKind kind)
    {
        var s = await SignedInAsync(kind);
        await using var _ = s.Host;
        var before = await GenerationsAsync(s.Host);
        await s.Host.StopAsync();

        var (code, _, error) = await CliAsync(s.Host, "rotate", "--now", "--keep-logins");

        Assert.True(code == ExitCodes.Ok, error);
        await s.Host.StartAgainAsync(Ct);
        await AssertRevokedAsync(s.Host, s.RootTokens.AccessToken);
        var refreshed = await s.Host.RefreshAsync(s.RootTokens.RefreshToken, Ct);
        Assert.Equal(HttpStatusCode.OK, await s.Host.ProbeAdminAsync(refreshed.AccessToken, Ct));
        Assert.Equal(before, await GenerationsAsync(s.Host));
        Assert.False((await SingleRotationAuditAsync(s.Host))["revokeLogins"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData]
    [InlineData("rotate")]
    [InlineData("rotate", "--keep-logins")]
    [InlineData("rotate", "--now", "--bogus")]
    [InlineData("rotate", "--now", "--now")]
    [InlineData("show", "--now")]
    public async Task Cli_without_rotate_now_prints_usage(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await KeysCommand.RunAsync(args, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), output, error, Ct);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("keys rotate --now", error.ToString(), StringComparison.Ordinal);
    }
}
