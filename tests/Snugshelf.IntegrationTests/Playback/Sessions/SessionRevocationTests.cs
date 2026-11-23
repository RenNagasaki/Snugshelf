using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Startup;
using Snugshelf.Streaming.Sessions;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>
/// Widerruf und Sessions (D41, D56, M-8): <see cref="SessionRevocationStep"/> schließt mit <c>Revoked</c>, das eigene
/// Device beim Passwortwechsel spielt weiter, CLI <c>keys rotate --now</c>, Rotation ohne Widerruf.
/// </summary>
public sealed class SessionRevocationTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_own_password_change_revokes_the_other_devices_and_keeps_the_calling_one(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var laptop = await AddAdminAsync(host, "viewer");
        var phone = await NewDeviceAsync(host, "viewer");
        var calling = await DecideOkAsync(host, laptop, media.ItemId);
        var other = await DecideOkAsync(host, phone, media.ItemId);

        using (var changed = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me/password", laptop.AccessToken,
            new { currentPassword = PlaybackHarness.AdminPassword, newPassword = "another horse battery" }, Ct))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        await AssertMediaPassesAsync(host, calling.StreamUrl);
        await AssertCodeAsync(await PlaybackHarness.GetAnonymousAsync(host, other.StreamUrl, Ct), HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded);
        var view = await GetAsync(host, admin, other.SessionId);
        Assert.Equal(SessionState.Ended, view.State);
        Assert.Equal(SessionEndReason.Revoked, view.EndReason);
        Assert.Equal(SessionState.Active, (await GetAsync(host, admin, calling.SessionId)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_rotation_with_the_real_step_closes_the_sessions_in_the_database_part(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        await using var db = await host.DbAsync(Ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await AuthRevocation.RaiseAllGenerationsInDatabaseAsync(db, [new SessionRevocationStep(host.Clock)], Ct);
            await transaction.CommitAsync(Ct);
        }

        var row = await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == decided.SessionId, Ct);
        Assert.Equal(SessionEndReason.Revoked, row.EndReason);
        Assert.Contains(db.SessionEndings.Drain(), e => e.SessionId == decided.SessionId && e.Reason == SessionEndReason.Revoked);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_keys_rotate_now_leaves_no_open_session_after_the_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        await host.StopAsync();

        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await KeysCommand.RunAsync(["rotate", "--now"], host.CliConfiguration(), output, error, Ct, host.Clock);
        Assert.True(code == ExitCodes.Ok, error.ToString());

        await host.StartAgainAsync(Ct);
        Assert.Empty(host.Service<IActiveSessions>().Snapshot());
        admin = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct);
        var view = await GetAsync(host, admin, decided.SessionId);
        Assert.Equal(SessionState.Ended, view.State);
        Assert.Equal(SessionEndReason.Revoked, view.EndReason);
        Assert.Equal(HttpStatusCode.Unauthorized, await MediaStatusAsync(host, decided.StreamUrl));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rotation_without_revoking_logins_keeps_the_session_and_gives_new_urls(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);

        using (var rotate = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/admin/keys/rotate", admin.AccessToken,
            new { password = PlaybackHarness.AdminPassword, revokeLogins = false }, Ct))
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
        admin = await FreshAsync(host, admin);
        var again = await DecideOkAsync(host, admin, media.ItemId, decided.SessionId);

        Assert.Equal(decided.SessionId, again.SessionId);
        Assert.NotEqual(decided.StreamUrl, again.StreamUrl);
        await AssertMediaPassesAsync(host, again.StreamUrl);
    }
}
