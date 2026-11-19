using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Events;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>
/// Prüfung je Request gegen den Cache (D45), Device-Widerruf (D56), Login, Logout und Schreibpuffer.
/// M0-Sicherheitstests T10 und E-9.
/// </summary>
public sealed class AccessTokenTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(AuthHost Host, User User, AuthTokens Tokens)> SignedInAsync(DatabaseKind kind, Action<IServiceCollection>? extra = null)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct, extra);
        var user = await host.CreateUserAsync("alice", Password, UserRole.Admin, Ct);
        return (host, user, await host.LoginAsync("alice", Password, Ct));
    }

    /// <summary>Was T11 beim Sperren tut: Sperre plus Generation über den zentralen Dienst, verworfen nach dem Commit.</summary>
    private static async Task DisableAsync(AuthHost host, Guid userId)
    {
        await using var db = await host.DbAsync(Ct);
        var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
        user.Disabled = true;
        user.DisabledAt = host.Clock.GetUtcNow();
        var change = host.Service<AuthRevocation>().RaiseGeneration(db, user, new SecurityAuditEntry(SecurityAuditKind.UserDisabled, [], userId));
        await db.SaveChangesAsync(Ct);
        change.Committed();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Login_issues_tokens_with_the_claims_and_writes_the_audit(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;

        var (status, claims) = await host.Service<AccessTokenService>().ValidateAsync(tokens.AccessToken);

        Assert.Equal(AccessTokenStatus.Valid, status);
        Assert.Equal(user.Id, claims!.UserId);
        Assert.Equal("admin", claims.Role);
        Assert.Equal(0, claims.Generation);
        Assert.Equal(tokens.DeviceId, claims.DeviceId);
        Assert.Equal(host.Clock.GetUtcNow().ToUnixTimeMilliseconds(), claims.IssuedAtMs);
        var header = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Pad(tokens.AccessToken.Split('.')[0])));
        Assert.Contains("\"kid\"", header, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.Login && a.UserId == user.Id, Ct));
        Assert.NotNull((await db.Users.SingleAsync(u => u.Id == user.Id, Ct)).LastLoginAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_password_fails_is_aggregated_in_the_audit_and_throttled(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("alice", Password, UserRole.User, Ct);

        for (var i = 0; i < FailedAttemptThrottle.FreeAttempts + 1; i++)
        {
            using var wrong = await host.LoginResponseAsync("Alice", "wrong password", null, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal(ProblemCodes.InvalidCredentials, await AuthHost.CodeAsync(wrong, Ct));
        }
        using (var throttled = await host.LoginResponseAsync("alice", Password, null, Ct))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
            Assert.Equal(ProblemCodes.TooManyAttempts, await AuthHost.CodeAsync(throttled, Ct));
        }
        using (var unknown = await host.LoginResponseAsync("mallory", Password, null, Ct))
            Assert.Equal(ProblemCodes.InvalidCredentials, await AuthHost.CodeAsync(unknown, Ct));

        await using var db = await host.DbAsync(Ct);
        var failures = await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.LoginFailed).ToListAsync(Ct);
        Assert.Equal(2, failures.Count);
        var known = failures.Single(f => f.UserId is not null);
        Assert.Equal(4, JsonNode.Parse(known.Detail)!["count"]!.GetValue<int>());
        Assert.DoesNotContain("alice", known.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("mallory", JsonNode.Parse(failures.Single(f => f.UserId is null).Detail)!["name"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Disabled_user_with_old_access_token_is_rejected_immediately(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));

        await DisableAsync(host, user.Id);

        using var probe = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", tokens.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, probe.StatusCode);
        Assert.Equal(ProblemCodes.TokenRevoked, await AuthHost.CodeAsync(probe, Ct));
        using var login = await host.LoginResponseAsync("alice", Password, null, Ct);
        Assert.Equal(ProblemCodes.UserDisabled, await AuthHost.CodeAsync(login, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleted_user_with_old_access_token_is_rejected(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));

        await using (var db = await host.DbAsync(Ct))
        {
            await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync(Ct);
            Assert.Equal(0, await db.Devices.CountAsync(Ct));
            Assert.Equal(0, await db.RefreshTokens.CountAsync(Ct));
        }
        host.Service<IUserAuthStateCache>().Invalidate(user.Id);

        using var probe = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", tokens.AccessToken, Ct);
        Assert.Equal(ProblemCodes.TokenRevoked, await AuthHost.CodeAsync(probe, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Logout_revokes_the_old_token_and_a_new_login_in_the_same_second_works(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var __ = host;

        using (var logout = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", tokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        using (var refresh = await host.RefreshResponseAsync(tokens.RefreshToken, Ct))
            Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(refresh, Ct));

        // Dieselbe Sekunde, sogar dieselbe Millisekunde (Fake-Clock steht): ein neues Device, das Token gilt.
        var again = await host.LoginAsync("alice", Password, Ct, tokens.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(again.AccessToken, Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));

        // Eine Millisekunde später übernimmt der Login das abgemeldete Device wieder (D56).
        host.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var sameDevice = await host.LoginAsync("alice", Password, Ct, tokens.DeviceId);
        Assert.Equal(tokens.DeviceId, sameDevice.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(sameDevice.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Lock_during_a_cache_miss_is_not_overwritten_by_the_stale_read(DatabaseKind kind)
    {
        var hooks = new UserAuthStateCacheHooks();
        var (host, user, tokens) = await SignedInAsync(kind, s => s.AddSingleton(hooks));
        await using var _ = host;
        var raced = 0;
        hooks.AfterLoad = async (id, ct) =>
        {
            // Erstes Lesen hat den alten Stand, dann sperrt ein Admin, bevor der Cache geschrieben wird.
            if (id == user.Id && Interlocked.Exchange(ref raced, 1) == 0)
                await DisableAsync(host, user.Id);
        };

        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        Assert.Equal(1, raced);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cache_entry_expires_after_five_minutes(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));

        // Änderung ohne Verwerfen (wie ein vergessener Aufrufer): erst das Sicherheitsnetz greift.
        await using (var db = await host.DbAsync(Ct))
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Disabled, true), Ct);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));

        host.Clock.Advance(UserAuthStateCache.MaxAge);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Expired_access_token_answers_token_expired(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var __ = host;

        host.Clock.Advance(AccessTokenService.Lifetime);

        using var probe = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", tokens.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, probe.StatusCode);
        Assert.Equal(ProblemCodes.TokenExpired, await AuthHost.CodeAsync(probe, Ct));
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync((await host.RefreshAsync(tokens.RefreshToken, Ct)).AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Clock_jump_back_creates_a_new_device_and_a_notice(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var __ = host;
        using (var logout = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", tokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // E-9: Die Uhr ist eine Stunde zurückgesprungen, AccessRevokedAt liegt danach in der Zukunft.
        await using (var jump = await host.DbAsync(Ct))
        {
            var device = await jump.Devices.SingleAsync(d => d.Id == tokens.DeviceId, Ct);
            device.AccessRevokedAt = host.Clock.GetUtcNow() + TimeSpan.FromHours(1);
            await jump.SaveChangesAsync(Ct);
        }
        var again = await host.LoginAsync("alice", Password, Ct, tokens.DeviceId);

        Assert.NotEqual(tokens.DeviceId, again.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(again.AccessToken, Ct));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.AdminNotices.CountAsync(n => n.Code == AuthService.ClockJumpNoticeCode, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Last_activity_is_written_through_the_buffer_at_most_hourly(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var buffer = host.Service<ActivityBuffer>();
        var loginAt = host.Clock.GetUtcNow();
        long versionAfterLogin;
        await using (var before = await host.DbAsync(Ct))
            versionAfterLogin = (await before.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id, Ct)).Version;

        host.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        Assert.Equal(2, buffer.PendingCount);
        await buffer.FlushAsync(Ct);
        Assert.Equal(0, buffer.PendingCount);

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        Assert.Equal(0, buffer.PendingCount);

        await using var db = await host.DbAsync(Ct);
        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id, Ct);
        Assert.True(stored.LastActivityAt > loginAt);
        Assert.Equal(versionAfterLogin, stored.Version);
        Assert.True((await db.Devices.AsNoTracking().SingleAsync(d => d.Id == tokens.DeviceId, Ct)).LastSeenAt > loginAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Event_stream_closes_on_a_new_generation(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var __ = host;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        Assert.Equal(1, host.Service<EventHub>().ConnectionCount);

        using (var logoutAll = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);

        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            while (true)
                await reader.ReadAsync(Ct);
        });
    }

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '=');
    }
}
