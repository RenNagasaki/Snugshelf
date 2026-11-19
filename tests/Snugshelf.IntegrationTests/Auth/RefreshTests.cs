using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>Refresh mit Rotation, Reuse-Intervall und Reuse-Erkennung (ARCHITECTURE §7, D29), M0-Sicherheitstests T10.</summary>
public sealed class RefreshTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(AuthHost Host, AuthTokens Tokens)> SignedInAsync(DatabaseKind kind)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("alice", Password, UserRole.Admin, Ct);
        return (host, await host.LoginAsync("alice", Password, Ct));
    }

    private static async Task<int> NoticeCountAsync(AuthHost host, string code)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.AdminNotices.CountAsync(n => n.Code == code, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_rotates_and_the_successor_works(DatabaseKind kind)
    {
        var (host, first) = await SignedInAsync(kind);
        await using var _ = host;

        var second = await host.RefreshAsync(first.RefreshToken, Ct);

        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(second.AccessToken, Ct));
        var third = await host.RefreshAsync(second.RefreshToken, Ct);
        Assert.NotEqual(second.RefreshToken, third.RefreshToken);
        await using var db = await host.DbAsync(Ct);
        var rows = await db.RefreshTokens.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(3, rows.Count);
        Assert.Single(rows.Select(r => r.FamilyId).Distinct());
        Assert.DoesNotContain(rows, r => r.Hash == first.RefreshToken || r.Hash == second.RefreshToken);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_refreshes_get_the_same_successor_without_notice(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;

        var results = await Task.WhenAll(host.RefreshAsync(tokens.RefreshToken, Ct), host.RefreshAsync(tokens.RefreshToken, Ct));

        Assert.Equal(results[0].RefreshToken, results[1].RefreshToken);
        Assert.Equal(results[0].RefreshTokenExpiresAt, results[1].RefreshTokenExpiresAt);
        Assert.Equal(0, await NoticeCountAsync(host, AuthService.RefreshReuseNoticeCode));
        // Der Nachfolger gilt weiter, nichts wurde widerrufen.
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync((await host.RefreshAsync(results[0].RefreshToken, Ct)).AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Replay_after_the_reuse_interval_revokes_the_family(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var successor = await host.RefreshAsync(tokens.RefreshToken, Ct);

        host.Clock.Advance(TimeSpan.FromSeconds(31));
        using var replay = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(replay, Ct));
        using var successorAfter = await host.RefreshResponseAsync(successor.RefreshToken, Ct);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(successorAfter, Ct));
        Assert.Equal(1, await NoticeCountAsync(host, AuthService.RefreshReuseNoticeCode));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.RefreshReuse, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_older_token_of_the_family_revokes_it_even_within_the_interval(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var second = await host.RefreshAsync(tokens.RefreshToken, Ct);
        var third = await host.RefreshAsync(second.RefreshToken, Ct);

        using var replay = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);

        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(replay, Ct));
        using var latest = await host.RefreshResponseAsync(third.RefreshToken, Ct);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(latest, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Logout_all_after_refresh_makes_the_old_token_revoked_within_the_interval(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var successor = await host.RefreshAsync(tokens.RefreshToken, Ct);
        using (var logoutAll = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", successor.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);

        host.Clock.Advance(TimeSpan.FromSeconds(5));
        using var replay = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(replay, Ct));
        Assert.Equal(0, host.Service<RefreshReuseCache>().Count);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(successor.AccessToken, Ct));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.LogoutAll, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restart_within_the_interval_answers_retry_unavailable_without_revoking(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var successor = await host.RefreshAsync(tokens.RefreshToken, Ct);

        await host.RestartAsync(Ct);
        using var replay = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(ProblemCodes.RefreshRetryUnavailable, await AuthHost.CodeAsync(replay, Ct));
        Assert.Equal(0, await NoticeCountAsync(host, AuthService.RefreshReuseNoticeCode));
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync((await host.RefreshAsync(successor.RefreshToken, Ct)).AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reuse_detection_revokes_the_device_access_token_also_after_restart(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var other = await host.LoginAsync("alice", Password, Ct);
        Assert.NotEqual(tokens.DeviceId, other.DeviceId);
        await host.RefreshAsync(tokens.RefreshToken, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(31));
        using (var replay = await host.RefreshResponseAsync(tokens.RefreshToken, Ct))
            Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(replay, Ct));
        host.Clock.Advance(TimeSpan.FromMilliseconds(5));

        Assert.Equal(HttpStatusCode.Unauthorized, await host.ProbeAdminAsync(tokens.AccessToken, Ct));
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(other.AccessToken, Ct));

        await host.RestartAsync(Ct);
        using (var probe = await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", tokens.AccessToken, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, probe.StatusCode);
            Assert.Equal(ProblemCodes.TokenRevoked, await AuthHost.CodeAsync(probe, Ct));
        }
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(other.AccessToken, Ct));
        var again = await host.LoginAsync("alice", Password, Ct, tokens.DeviceId);
        Assert.Equal(tokens.DeviceId, again.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await host.ProbeAdminAsync(again.AccessToken, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_of_unknown_or_expired_token_is_revoked(DatabaseKind kind)
    {
        var (host, tokens) = await SignedInAsync(kind);
        await using var _ = host;

        using (var unknown = await host.RefreshResponseAsync("not-a-token", Ct))
            Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(unknown, Ct));

        host.Clock.Advance(TimeSpan.FromDays(91));
        using var expired = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);
        Assert.Equal(ProblemCodes.RefreshRevoked, await AuthHost.CodeAsync(expired, Ct));
    }
}
