using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>
/// Lebenslauf einer Session (<c>m3-sessions</c>, ARCHITECTURE §10, PLAYBACK „Fortschritt und Gesehen“): Timeout mit
/// <c>EndedAt = LastStreamedAt</c> (M-2), Pause-Regel (D30), Neustart (D32), IDOR, Stopp durch den Admin, Request-Log.
/// </summary>
public sealed class SessionLifecycleTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pause_without_progress_ends_with_timeout_at_the_last_activity(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await ProgressOkAsync(host, admin, decided.SessionId, 100, paused: true);
        var lastActivity = SnugshelfTime(host.Clock.GetUtcNow());

        // 6 h 5 min ohne Progress und ohne Timer-Lauf: die Abfrage selbst schließt.
        host.Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(5));
        admin = await FreshAsync(host, admin);
        var view = await GetAsync(host, admin, decided.SessionId);

        Assert.Equal(SessionState.Ended, view.State);
        Assert.Equal(SessionEndReason.Timeout, view.EndReason);
        await AssertCodeAsync(await PlaybackHarness.GetAnonymousAsync(host, decided.StreamUrl, Ct), HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded);
        await using var db = await host.DbAsync(Ct);
        var row = await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == decided.SessionId, Ct);
        Assert.Equal(lastActivity, row.EndedAt);
        Assert.Equal(100, row.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pause_with_progress_stays_valid_and_times_out_after_paused_minutes_plus_idle_hours(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        await ProgressOkAsync(host, admin, decided.SessionId, 10, paused: true);
        DateTimeOffset lastCounted = default;

        // Pause von 4 h mit Progress alle 10 min: nie 401, ab 60 min ruhend.
        for (var minute = 10; minute <= 240; minute += 10)
        {
            host.Clock.Advance(TimeSpan.FromMinutes(10));
            admin = await FreshAsync(host, admin);
            var view = await ProgressOkAsync(host, admin, decided.SessionId, 10, paused: true);
            if (minute <= 60)
                lastCounted = SnugshelfTime(host.Clock.GetUtcNow());
            Assert.Equal(minute <= 60 ? SessionState.Active : SessionState.Dormant, view.State);
            await AssertMediaPassesAsync(host, decided.StreamUrl);
        }

        // Timeout erst nach PausedActiveMinutes + StreamIdleHours ab Beginn der Pause.
        host.Clock.Advance(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(50));
        admin = await FreshAsync(host, admin);
        Assert.Equal(SessionState.Dormant, (await GetAsync(host, admin, decided.SessionId)).State);
        host.Clock.Advance(TimeSpan.FromMinutes(20));
        admin = await FreshAsync(host, admin);
        var ended = await ProgressOkAsync(host, admin, decided.SessionId, 10, paused: true);
        Assert.Equal(SessionState.Ended, ended.State);
        Assert.Equal(SessionEndReason.Timeout, ended.EndReason);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(lastCounted, (await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == decided.SessionId, Ct)).EndedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Direct_play_for_five_hours_and_a_server_restart_keep_the_url_valid(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);

        for (var i = 0; i < 60; i++)
        {
            host.Clock.Advance(TimeSpan.FromMinutes(5));
            await AssertMediaPassesAsync(host, decided.StreamUrl);
        }
        admin = await FreshAsync(host, admin);
        Assert.Equal(SessionState.Active, (await ProgressOkAsync(host, admin, decided.SessionId, 500, paused: false)).State);

        // Neustart: Session aus der DB geladen (D32), dieselbe URL gilt weiter.
        await host.StopAsync();
        await host.StartAgainAsync(Ct);
        await AssertMediaPassesAsync(host, decided.StreamUrl);
        admin = await FreshAsync(host, admin);
        Assert.Equal(SessionState.Active, (await GetAsync(host, admin, decided.SessionId)).State);
        Assert.Equal(500, host.Service<IActiveSessions>().Find(decided.SessionId)!.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_long_pause_is_dormant_and_frees_max_streams_also_after_a_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var first = await DecideOkAsync(host, admin, media.ItemId);
        await ProgressOkAsync(host, admin, first.SessionId, 10, paused: true);

        await host.StopAsync();
        await host.StartAgainAsync(Ct);
        // PausedSince hat den Neustart überstanden: Progress mit Pause hält die Session nur 60 min aktiv.
        for (var i = 0; i < 7; i++)
        {
            host.Clock.Advance(TimeSpan.FromMinutes(10));
            admin = await FreshAsync(host, admin);
            await ProgressOkAsync(host, admin, first.SessionId, 10, paused: true);
        }
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        admin = await FreshAsync(host, admin);
        Assert.Equal(SessionState.Dormant, (await GetAsync(host, admin, first.SessionId)).State);

        var other = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var second = await DecideOkAsync(host, other, media.ItemId);
        Assert.NotEqual(first.SessionId, second.SessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Foreign_sessions_are_not_found_and_an_admin_can_stop_them(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var viewer = await host.CreateUserAsync("viewer", PlaybackHarness.AdminPassword, UserRole.User, Ct);
        var viewerTokens = await host.LoginAsync("viewer", PlaybackHarness.AdminPassword, Ct);
        var adminSession = await DecideOkAsync(host, admin, media.ItemId);

        using (var get = await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{adminSession.SessionId}", viewerTokens.AccessToken, Ct))
            await AssertCodeAsync(get, HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound);
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{adminSession.SessionId}", viewerTokens.AccessToken, Ct))
            await AssertCodeAsync(delete, HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound);
        using (var progress = await ProgressAsync(host, viewerTokens, adminSession.SessionId, 1, paused: false))
            await AssertCodeAsync(progress, HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound);
        Assert.Equal(SessionState.Active, (await GetAsync(host, admin, adminSession.SessionId)).State);

        var started = await host.Service<ISessionRegistry>().StartOrReplaceAsync(new PlaybackStart(viewer.Id, viewerTokens.DeviceId, media.ItemId,
            media.VersionId, new PlaybackDecision(PlaybackMode.DirectPlay, [], null, null, null, false), false, null, null), Ct);
        var viewerSession = started.Value!.SessionId;
        using (var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{viewerSession}", admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, stop.StatusCode);

        var view = await GetAsync(host, viewerTokens, viewerSession);
        Assert.Equal(SessionState.Ended, view.State);
        Assert.Equal(SessionEndReason.Stopped, view.EndReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_log_contains_no_session_token(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);

        await AssertMediaPassesAsync(host, decided.StreamUrl);
        using (var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{decided.SessionId}", admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MediaStatusAsync(host, decided.StreamUrl));

        var lines = host.Host.Logs.RenderedWithProperties().ToList();
        Assert.Contains(lines, l => l.Contains($"/api/v1/files/{media.FileId}", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(token, StringComparison.Ordinal) || l.Contains(Uri.EscapeDataString(token), StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timeout_timer_reports_active_and_dormant_transitions_and_closes_idle_sessions(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<SessionClientEvent>();
        using var subscription = host.Service<IEventBus>().Subscribe<SessionClientEvent>(seen.Enqueue);
        var registry = host.Service<ISessionRegistry>();
        var decided = await DecideOkAsync(host, admin, media.ItemId);
        seen.Clear();

        Assert.Equal(0, await registry.CloseIdleAsync(Ct));
        Assert.Empty(seen);
        host.Clock.Advance(TimeSpan.FromSeconds(121));
        // Timer (mit der Fake-Uhr) und dieser Aufruf melden einen Übergang zusammen genau einmal.
        await registry.CloseIdleAsync(Ct);
        Assert.Equal(SessionState.Dormant, Assert.Single(seen).State);
        seen.Clear();
        await AssertMediaPassesAsync(host, decided.StreamUrl);
        await registry.CloseIdleAsync(Ct);
        Assert.Equal(SessionState.Active, Assert.Single(seen).State);
        seen.Clear();

        // Der Timer läuft mit der Fake-Uhr selbst mit: wer zuerst schließt, meldet (genau einmal).
        host.Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1));
        await registry.CloseIdleAsync(Ct);
        for (var i = 0; i < 50 && seen.IsEmpty; i++)
            await Task.Delay(100, Ct);
        var ended = Assert.Single(seen);
        Assert.Equal(SessionState.Ended, ended.State);
        Assert.Equal(SessionEndReason.Timeout, ended.EndReason);
    }

    /// <summary>Zeit wie in der DB (µs, D59).</summary>
    private static DateTimeOffset SnugshelfTime(DateTimeOffset value) => Snugshelf.Data.SnugshelfDbContext.TruncateToMicroseconds(value);
}
