using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
using Snugshelf.Server.Startup;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// User-Verwaltung der Admins (M0 T11): Rollenwechsel (D43), Sperren, letzter Admin (D38), Einladung und Reset-Code
/// (D42), Löschen (D37), eigener Passwortwechsel und Notzugang per CLI. M0-Sicherheitstests T11.
/// </summary>
public sealed class UserAdminTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";
    private const string NewPassword = "battery staple";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(AuthHost Host, User Admin, AuthTokens Tokens)> AdminAsync(DatabaseKind kind)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var admin = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        return (host, admin, await host.LoginAsync("root", Password, Ct));
    }

    private static Task<HttpResponseMessage> PostAsync(AuthHost host, string path, string token) =>
        host.SendAsync(HttpMethod.Post, path, token, Ct);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(AuthHost.Json, Ct))!;

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await AuthHost.CodeAsync(response, Ct));
    }

    private static async Task<string> ResetCodeAsync(AuthHost host, string adminToken, Guid userId)
    {
        using var response = await PostAsync(host, $"/api/v1/users/{userId}/reset-code", adminToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<ResetCodeCreated>(response)).Code;
    }

    private static Task<HttpResponseMessage> RedeemResetAsync(AuthHost host, string code, string password = NewPassword) =>
        host.Client.PostAsJsonAsync("/api/v1/auth/reset", new { code, password }, Ct);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patch_sets_clears_and_keeps_max_age_with_audit(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var kid = await host.CreateUserAsync("kid", Password, UserRole.User, Ct);

        async Task<UserView> PatchAsync(object body)
        {
            using var response = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{kid.Id}", rootTokens.AccessToken, body, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await ReadAsync<UserView>(response);
        }

        async Task BadRequestAsync(object body)
        {
            using var response = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{kid.Id}", rootTokens.AccessToken, body, Ct);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.BadRequest);
        }

        // Standard: keine Grenze, Unbewertetes verbergen.
        var initial = await PatchAsync(new { });
        Assert.Equal(((int?)null, "hide"), (initial.MaxAge, initial.UnratedPolicy));
        // maxAge setzt, fehlt maxAge bleibt sie, clearMaxAge entfernt sie (D66 Punkt 5).
        Assert.Equal(12, (await PatchAsync(new { maxAge = 12 })).MaxAge);
        var kept = await PatchAsync(new { unratedPolicy = "show" });
        Assert.Equal(((int?)12, "show"), (kept.MaxAge, kept.UnratedPolicy));
        Assert.Equal(12, (await PatchAsync(new { role = "user" })).MaxAge);
        Assert.Null((await PatchAsync(new { clearMaxAge = true })).MaxAge);

        await BadRequestAsync(new { maxAge = 12, clearMaxAge = true });
        await BadRequestAsync(new { maxAge = 13 });
        await BadRequestAsync(new { unratedPolicy = "maybe" });
        using (var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", rootTokens.AccessToken, new { maxAge = 13 }, Ct))
            await AssertProblemAsync(invite, HttpStatusCode.BadRequest, ProblemCodes.BadRequest);

        await using (var db = await host.DbAsync(Ct))
        {
            // Nicht nach At/Id sortieren: Die Fake-Uhr gibt allen dasselbe At, GUIDv7 sind innerhalb einer Millisekunde nicht
            // monoton (flackerte unter SQLite). Die drei Änderungen sind am Inhalt eindeutig.
            var audits = await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.UserRestrictionsChanged && a.UserId == kid.Id)
                .ToListAsync(Ct);
            Assert.Equal(3, audits.Count);
            Assert.All(audits, a => Assert.Equal(root.Id, a.ActorId));
            var details = audits.Select(a => JsonNode.Parse(a.Detail)!).ToList();
            var maxAges = details.Select(d => d["maxAge"]).OfType<JsonNode>()
                .Select(m => (m["from"]?.GetValue<int>(), m["to"]?.GetValue<int>())).Order().ToList();
            Assert.Equal([((int?)null, (int?)12), (12, null)], maxAges);
            var policy = Assert.Single(details, d => d["unratedPolicy"] is not null)["unratedPolicy"]!;
            Assert.Equal(("hide", "show"), (policy["from"]!.GetValue<string>(), policy["to"]!.GetValue<string>()));
            Assert.Null((await db.Users.AsNoTracking().SingleAsync(u => u.Id == kid.Id, Ct)).MaxAge);
        }

        // Bei Admins gespeichert, ohne Wirkung (Sichtbarkeit: AgeRatingTests).
        using (var response = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{root.Id}", rootTokens.AccessToken, new { maxAge = 6 }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var view = await ReadAsync<UserView>(response);
            Assert.Equal(("admin", (int?)6), (view.Role, view.MaxAge));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Demoted_admin_with_old_token_gets_401_on_users(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var second = await host.CreateUserAsync("second", Password, UserRole.Admin, Ct);
        var secondTokens = await host.LoginAsync("second", Password, Ct);
        using (var before = await host.SendAsync(HttpMethod.Get, "/api/v1/users", secondTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using (var demote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{second.Id}", rootTokens.AccessToken, new { role = "user" }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, demote.StatusCode);
            Assert.Equal("user", (await ReadAsync<UserView>(demote)).Role);
        }

        using var after = await host.SendAsync(HttpMethod.Get, "/api/v1/users", secondTokens.AccessToken, Ct);
        await AssertProblemAsync(after, HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.RoleChanged && a.UserId == second.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Promotion_keeps_the_token_and_takes_effect_with_the_next_refresh(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, await host.ProbeAdminAsync(bobTokens.AccessToken, Ct));

        using (var promote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{bob.Id}", rootTokens.AccessToken, new { role = "admin" }, Ct))
            Assert.Equal(HttpStatusCode.OK, promote.StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, await host.ProbeAdminAsync(bobTokens.AccessToken, Ct));
        var refreshed = await host.RefreshAsync(bobTokens.RefreshToken, Ct);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(refreshed.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failed_demotion_with_409_keeps_the_old_token_valid(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;

        using var demote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{root.Id}", rootTokens.AccessToken, new { role = "user" }, Ct);

        await AssertProblemAsync(demote, HttpStatusCode.Conflict, ProblemCodes.LastAdmin);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(rootTokens.AccessToken, Ct));
        await using var db = await host.DbAsync(Ct);
        var stored = await db.Users.SingleAsync(u => u.Id == root.Id, Ct);
        Assert.Equal(UserRole.Admin, stored.Role);
        Assert.Equal(0, stored.TokenGeneration);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Disable_and_enable_allow_login_again_without_restart(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);

        using (var disable = await PostAsync(host, $"/api/v1/users/{bob.Id}/disable", rootTokens.AccessToken))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
            Assert.True((await ReadAsync<UserView>(disable)).Disabled);
        }
        using (var old = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", bobTokens.AccessToken, Ct))
            await AssertProblemAsync(old, HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked);
        using (var refresh = await host.RefreshResponseAsync(bobTokens.RefreshToken, Ct))
            await AssertProblemAsync(refresh, HttpStatusCode.Unauthorized, ProblemCodes.RefreshRevoked);
        using (var login = await host.LoginResponseAsync("bob", Password, null, Ct))
            await AssertProblemAsync(login, HttpStatusCode.Unauthorized, ProblemCodes.UserDisabled);

        using (var enable = await PostAsync(host, $"/api/v1/users/{bob.Id}/enable", rootTokens.AccessToken))
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

        var again = await host.LoginAsync("bob", Password, Ct);
        using var probe = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", again.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.NoContent, probe.StatusCode);
        await using var db = await host.DbAsync(Ct);
        var stored = await db.Users.SingleAsync(u => u.Id == bob.Id, Ct);
        Assert.False(stored.Disabled);
        Assert.Null(stored.DisabledAt);
        // Sperren erhöht die Generation, Entsperren nicht.
        Assert.Equal(1, stored.TokenGeneration);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.UserEnabled && a.UserId == bob.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Last_admin_and_self_lockout_return_409(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;

        using (var disable = await PostAsync(host, $"/api/v1/users/{root.Id}/disable", rootTokens.AccessToken))
            await AssertProblemAsync(disable, HttpStatusCode.Conflict, ProblemCodes.SelfLockout);
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{root.Id}", rootTokens.AccessToken, Ct))
            await AssertProblemAsync(delete, HttpStatusCode.Conflict, ProblemCodes.SelfLockout);
        using (var demote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{root.Id}", rootTokens.AccessToken, new { role = "user" }, Ct))
            await AssertProblemAsync(demote, HttpStatusCode.Conflict, ProblemCodes.LastAdmin);

        // Mit einem zweiten Admin darf der erste sich herabstufen, der zweite danach nicht mehr.
        var second = await host.CreateUserAsync("second", Password, UserRole.Admin, Ct);
        var secondTokens = await host.LoginAsync("second", Password, Ct);
        using (var demote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{root.Id}", rootTokens.AccessToken, new { role = "user" }, Ct))
            Assert.Equal(HttpStatusCode.OK, demote.StatusCode);
        using (var demote = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{second.Id}", secondTokens.AccessToken, new { role = "user" }, Ct))
            await AssertProblemAsync(demote, HttpStatusCode.Conflict, ProblemCodes.LastAdmin);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parallel_disables_of_two_admins_leave_one_active_admin(DatabaseKind kind)
    {
        var (host, root, _) = await AdminAsync(kind);
        await using var _ = host;
        var second = await host.CreateUserAsync("second", Password, UserRole.Admin, Ct);
        var users = host.Service<UserAdminService>();

        for (var round = 0; round < 5; round++)
        {
            var results = await Task.WhenAll(
                Task.Run(() => users.DisableAsync(root.Id, second.Id, null, Ct), Ct),
                Task.Run(() => users.DisableAsync(second.Id, root.Id, null, Ct), Ct));

            Assert.Single(results, r => r.Code is null);
            await using var db = await host.DbAsync(Ct);
            Assert.Equal(1, await db.Users.CountAsync(u => u.Role == UserRole.Admin && !u.Disabled && !u.IsSystem, Ct));
            var disabled = await db.Users.SingleAsync(u => u.Disabled, Ct);
            var active = await db.Users.SingleAsync(u => u.Role == UserRole.Admin && !u.Disabled && !u.IsSystem, Ct);
            Assert.Null((await users.EnableAsync(active.Id, disabled.Id, null, Ct)).Code);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reset_code_wrong_attempts_are_throttled_and_codes_work_once(DatabaseKind kind)
    {
        var (host, _, adminTokens) = await AdminAsync(kind);
        var rootTokens = adminTokens;
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 20; i++)
        {
            using var wrong = await RedeemResetAsync(host, "0000-0000-0000-0000-0000-0000-00");
            statuses.Add(wrong.StatusCode);
            if (wrong.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.Equal(ProblemCodes.TooManyAttempts, await AuthHost.CodeAsync(wrong, Ct));
                Assert.NotNull(wrong.Headers.RetryAfter);
            }
        }
        Assert.All(statuses.Take(FailedAttemptThrottle.FreeAttempts + 1), s => Assert.Equal(HttpStatusCode.BadRequest, s));
        Assert.All(statuses.Skip(FailedAttemptThrottle.FreeAttempts + 1), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
        host.Clock.Advance(FailedAttemptThrottle.Forget);
        // Nach einer Stunde sind die Access-Tokens abgelaufen.
        rootTokens = await host.LoginAsync("root", Password, Ct);
        bobTokens = await host.LoginAsync("bob", Password, Ct);

        var first = await ResetCodeAsync(host, rootTokens.AccessToken, bob.Id);
        var second = await ResetCodeAsync(host, rootTokens.AccessToken, bob.Id);
        Assert.Matches("^([0-9A-HJKMNP-TV-Z]{4}-){6}[0-9A-HJKMNP-TV-Z]{2}$", second);
        using (var stale = await RedeemResetAsync(host, first))
            await AssertProblemAsync(stale, HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);
        // Groß-/Kleinschreibung, Leerzeichen und Bindestriche zählen nicht.
        using (var redeem = await RedeemResetAsync(host, " " + second.Replace("-", " ", StringComparison.Ordinal).ToLowerInvariant()))
            Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
        using (var twice = await RedeemResetAsync(host, second, "another password"))
            await AssertProblemAsync(twice, HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);

        using (var oldToken = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", bobTokens.AccessToken, Ct))
            await AssertProblemAsync(oldToken, HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked);
        await host.LoginAsync("bob", NewPassword, Ct);
        await using var db = await host.DbAsync(Ct);
        var codes = await db.PasswordResetCodes.Where(c => c.UserId == bob.Id).ToListAsync(Ct);
        var row = Assert.Single(codes);
        Assert.NotNull(row.UsedAt);
        Assert.DoesNotContain(second.Replace("-", string.Empty, StringComparison.Ordinal), row.CodeHash, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.ResetRedeemed && a.UserId == bob.Id, Ct));
        Assert.Equal(2, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.ResetCodeCreated && a.UserId == bob.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reset_code_expires(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var code = await ResetCodeAsync(host, rootTokens.AccessToken, bob.Id);

        host.Clock.Advance(TimeSpan.FromHours(24));

        using var expired = await RedeemResetAsync(host, code);
        await AssertProblemAsync(expired, HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invitation_code_is_shown_once_creates_the_user_and_works_once(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;

        InvitationCreated invitation;
        using (var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", rootTokens.AccessToken, new { role = "admin" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
            Assert.Equal("no-store", invite.Headers.CacheControl?.ToString());
            invitation = await ReadAsync<InvitationCreated>(invite);
        }
        Assert.Equal(host.Clock.GetUtcNow().AddDays(7).ToUnixTimeSeconds(), invitation.ExpiresAt.ToUnixTimeSeconds());

        using (var badName = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "root", password = Password }, Ct))
            await AssertProblemAsync(badName, HttpStatusCode.Conflict, ProblemCodes.NameTaken);
        using (var accept = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "carol", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
        using (var twice = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "dave", password = Password }, Ct))
            await AssertProblemAsync(twice, HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);

        var carol = await host.LoginAsync("carol", Password, Ct);
        Assert.Equal("admin", carol.Role);
        await using var db = await host.DbAsync(Ct);
        var row = await db.Invitations.SingleAsync(Ct);
        Assert.Equal(root.Id, row.CreatedBy);
        Assert.NotNull(row.UsedAt);
        Assert.Equal(AccessCodes.Hash(AccessCodes.Normalize(invitation.Code)!), row.CodeHash);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.InviteRedeemed && a.UserId == carol.UserId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invitation_expires_after_invite_days(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        using var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", rootTokens.AccessToken, new { }, Ct);
        var invitation = await ReadAsync<InvitationCreated>(invite);
        Assert.Equal("user", invitation.Role);

        host.Clock.Advance(TimeSpan.FromDays(7));

        using var expired = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "carol", password = Password }, Ct);
        await AssertProblemAsync(expired, HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_password_change_returns_new_tokens_and_signs_out_other_devices(DatabaseKind kind)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var tabA = await host.LoginAsync("bob", Password, Ct);
        var phone = await host.LoginAsync("bob", Password, Ct);

        using (var wrong = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me/password", tabA.AccessToken,
            new { currentPassword = "nope nope", newPassword = NewPassword }, Ct))
            await AssertProblemAsync(wrong, HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials);

        AuthTokens fresh;
        using (var change = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me/password", tabA.AccessToken,
            new { currentPassword = Password, newPassword = NewPassword }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            fresh = await ReadAsync<AuthTokens>(change);
        }

        Assert.Equal(tabA.DeviceId, fresh.DeviceId);
        // Gültig, nur ohne Admin-Rolle: 403 statt 401.
        Assert.Equal(HttpStatusCode.Forbidden, await host.ProbeAdminAsync(fresh.AccessToken, Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(phone.AccessToken, Ct));
        using (var other = await host.RefreshResponseAsync(phone.RefreshToken, Ct))
            await AssertProblemAsync(other, HttpStatusCode.Unauthorized, ProblemCodes.RefreshRevoked);
        using (var oldTab = await host.RefreshResponseAsync(tabA.RefreshToken, Ct))
            await AssertProblemAsync(oldTab, HttpStatusCode.Unauthorized, ProblemCodes.RefreshRevoked);
        await host.RefreshAsync(fresh.RefreshToken, Ct);
        using (var oldPassword = await host.LoginResponseAsync("bob", Password, null, Ct))
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        await host.LoginAsync("bob", NewPassword, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task System_user_deleted_is_hidden_refused_and_404(DatabaseKind kind)
    {
        var (host, _, rootTokens) = await AdminAsync(kind);
        await using var _ = host;

        using (var list = await host.SendAsync(HttpMethod.Get, "/api/v1/users", rootTokens.AccessToken, Ct))
            Assert.DoesNotContain(await ReadAsync<List<UserView>>(list), u => u.Id == SystemUsers.DeletedId);
        foreach (var path in new[] { "disable", "enable", "reset-code" })
        {
            using var response = await PostAsync(host, $"/api/v1/users/{SystemUsers.DeletedId}/{path}", rootTokens.AccessToken);
            await AssertProblemAsync(response, HttpStatusCode.NotFound, ProblemCodes.UserNotFound);
        }
        using (var get = await host.SendAsync(HttpMethod.Get, $"/api/v1/users/{SystemUsers.DeletedId}", rootTokens.AccessToken, Ct))
            await AssertProblemAsync(get, HttpStatusCode.NotFound, ProblemCodes.UserNotFound);
        using (var patch = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{SystemUsers.DeletedId}", rootTokens.AccessToken, new { role = "admin" }, Ct))
            await AssertProblemAsync(patch, HttpStatusCode.NotFound, ProblemCodes.UserNotFound);
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{SystemUsers.DeletedId}", rootTokens.AccessToken, Ct))
            await AssertProblemAsync(delete, HttpStatusCode.NotFound, ProblemCodes.UserNotFound);
        using (var login = await host.LoginResponseAsync("deleted", string.Empty.PadRight(8, 'x'), null, Ct))
            await AssertProblemAsync(login, HttpStatusCode.Unauthorized, ProblemCodes.InvalidCredentials);

        var (code, _, error) = await CliAsync(host, "reset-password", SystemUsers.DeletedName);
        Assert.NotEqual(ExitCodes.Ok, code);
        Assert.Contains("system user", error, StringComparison.Ordinal);
        var (unknownCode, _, unknownError) = await CliAsync(host, "reset-password", "nobody");
        Assert.NotEqual(ExitCodes.Ok, unknownCode);
        Assert.Contains("no user", unknownError, StringComparison.Ordinal);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(0, await db.PasswordResetCodes.CountAsync(Ct));

        // Ein echter User darf trotzdem „deleted“ heißen, er bleibt vom Systemuser getrennt.
        await host.CreateUserAsync("Deleted", Password, UserRole.User, Ct);
        await host.LoginAsync("deleted", Password, Ct);
        Assert.Equal(2, await db.Users.CountAsync(u => u.NameKey == "DELETED" || u.Id == SystemUsers.DeletedId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_reset_password_while_the_server_runs(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);

        var (exit, output, _) = await CliAsync(host, "reset-password", "BOB");

        Assert.Equal(ExitCodes.Ok, exit);
        var code = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
        Assert.Equal(AccessCodes.Length + 6, code.Length);
        using (var redeem = await RedeemResetAsync(host, code))
            Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
        using (var oldToken = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", bobTokens.AccessToken, Ct))
            await AssertProblemAsync(oldToken, HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked);
        await host.LoginAsync("bob", NewPassword, Ct);
        Assert.DoesNotContain(code, host.Host.Messages, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(code.Replace("-", string.Empty, StringComparison.Ordinal), host.Host.Messages, StringComparison.OrdinalIgnoreCase);

        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, (await db.Users.SingleAsync(u => u.Id == bob.Id, Ct)).TokenGeneration);
        var audit = await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.ResetViaCli, Ct);
        Assert.Equal(bob.Id, audit.UserId);
        Assert.Null(audit.Ip);
        Assert.Null(audit.ActorId);
        using var notices = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", rootTokens.AccessToken, Ct);
        var body = await notices.Content.ReadAsStringAsync(Ct);
        Assert.Contains(AdminCommand.ResetViaCliNoticeCode, body, StringComparison.Ordinal);
        Assert.DoesNotContain(code, body, StringComparison.Ordinal);
        Assert.NotEqual(root.Id, bob.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_warns_for_disabled_users_and_lists_admins(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        using (var disable = await PostAsync(host, $"/api/v1/users/{bob.Id}/disable", rootTokens.AccessToken))
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        var (exit, _, error) = await CliAsync(host, "reset-password", "bob");
        Assert.Equal(ExitCodes.Ok, exit);
        Assert.Contains("disabled", error, StringComparison.Ordinal);

        var (listExit, list, _) = await CliAsync(host, "list");
        Assert.Equal(ExitCodes.Ok, listExit);
        Assert.Contains(root.Id.ToString(), list, StringComparison.Ordinal);
        Assert.DoesNotContain(bob.Id.ToString(), list, StringComparison.Ordinal);
        Assert.DoesNotContain(SystemUsers.DeletedId.ToString(), list, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_follows_the_table_and_pseudonymizes_the_audit(DatabaseKind kind)
    {
        var (host, root, rootTokens) = await AdminAsync(kind);
        await using var _ = host;
        var admin = await host.CreateUserAsync("admin2", Password, UserRole.Admin, Ct);
        var adminTokens = await host.LoginAsync("admin2", Password, Ct);
        var bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);

        // admin2 sperrt bob, lädt ein, bestätigt einen Hinweis und erzeugt einen Reset-Code für bob.
        using (var disable = await PostAsync(host, $"/api/v1/users/{bob.Id}/disable", adminTokens.AccessToken))
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        await ResetCodeAsync(host, adminTokens.AccessToken, bob.Id);
        InvitationCreated invitation;
        using (var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", adminTokens.AccessToken, new { }, Ct))
            invitation = await ReadAsync<InvitationCreated>(invite);
        var notice = await host.Service<Snugshelf.Core.Notices.IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Info, "test.notice", string.Empty, "Test", Ct);
        using (var ack = await PostAsync(host, $"/api/v1/admin/notices/{notice.Id}/ack", adminTokens.AccessToken))
            Assert.Equal(HttpStatusCode.OK, ack.StatusCode);

        using (var deleteBob = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{bob.Id}?purgeHistory=true", rootTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleteBob.StatusCode);
        using (var deleteAdmin = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{admin.Id}", rootTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleteAdmin.StatusCode);

        using (var old = await host.SendAsync(HttpMethod.Get, "/api/v1/users", adminTokens.AccessToken, Ct))
            await AssertProblemAsync(old, HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked);
        using (var oldRefresh = await host.RefreshResponseAsync(bobTokens.RefreshToken, Ct))
            await AssertProblemAsync(oldRefresh, HttpStatusCode.Unauthorized, ProblemCodes.RefreshRevoked);
        using (var again = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{bob.Id}", rootTokens.AccessToken, Ct))
            await AssertProblemAsync(again, HttpStatusCode.NotFound, ProblemCodes.UserNotFound);

        var pseudonyms = host.Service<IPseudonymizer>();
        var bobPseudonym = pseudonyms.Pseudonymize(PseudonymPurpose.Audit, bob.Id);
        var adminPseudonym = pseudonyms.Pseudonymize(PseudonymPurpose.Audit, admin.Id);
        await using var db = await host.DbAsync(Ct);
        Assert.False(await db.Users.AnyAsync(u => u.Id == bob.Id || u.Id == admin.Id, Ct));
        Assert.False(await db.Devices.AnyAsync(d => d.UserId == bob.Id || d.UserId == admin.Id, Ct));
        Assert.Equal(1, await db.RefreshTokens.CountAsync(Ct));
        Assert.False(await db.PasswordResetCodes.AnyAsync(Ct));
        var openInvitation = await db.Invitations.SingleAsync(Ct);
        Assert.Null(openInvitation.CreatedBy);
        Assert.Null((await db.AdminNotices.SingleAsync(n => n.Id == notice.Id, Ct)).AcknowledgedBy);
        Assert.False(await db.SecurityAudits.AnyAsync(a => a.UserId == bob.Id || a.ActorId == bob.Id || a.UserId == admin.Id || a.ActorId == admin.Id, Ct));

        // Admin sperrt User, beide werden gelöscht → beide Pseudonyme in Detail.
        var disabled = await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.UserDisabled, Ct);
        var detail = JsonNode.Parse(disabled.Detail)!.AsObject();
        Assert.Equal(bobPseudonym, detail["subject"]!.GetValue<string>());
        Assert.Equal(adminPseudonym, detail["actor"]!.GetValue<string>());
        var deletions = await db.SecurityAudits.Where(a => a.Kind == SecurityAuditKind.UserDeleted).ToListAsync(Ct);
        Assert.Equal(2, deletions.Count);
        Assert.All(deletions, d => Assert.Equal(root.Id, d.ActorId));
        Assert.Contains(deletions, d => JsonNode.Parse(d.Detail)!["subject"]!.GetValue<string>() == bobPseudonym
            && JsonNode.Parse(d.Detail)!["purgeHistory"]!.GetValue<bool>());
        // Pseudonyme sind zufälliges Base64url und enthalten gelegentlich "bob" (Pipeline vom 2026-11-19), deshalb vor der Suche entfernen.
        var auditText = string.Join(' ', await db.SecurityAudits.Select(a => a.Detail).ToListAsync(Ct))
            .Replace(bobPseudonym, string.Empty, StringComparison.Ordinal)
            .Replace(adminPseudonym, string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("bob", auditText, StringComparison.OrdinalIgnoreCase);

        // Die Einladung des gelöschten Admins bleibt gültig.
        using var accept = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "carol", password = Password }, Ct);
        Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
    }

    private static async Task<(int Code, string Output, string Error)> CliAsync(AuthHost host, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await AdminCommand.RunAsync(args, host.CliConfiguration(), output, error, Ct, host.Clock);
        return (code, output.ToString(), error.ToString());
    }
}
