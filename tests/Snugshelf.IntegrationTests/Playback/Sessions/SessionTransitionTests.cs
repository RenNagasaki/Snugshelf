using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Sessions;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>
/// Session transitions of M6 wave 0d (<see cref="ISessionTransitions"/>, work package scope 1): open by policy, advance,
/// promotion and its triggers, preload timeout, re-decide by role, mode change, viewer lookup and run slots. Rows,
/// memory and restart on both providers.
/// </summary>
public sealed class SessionTransitionTests(PostgresFixture postgres)
{
    // --- Open -------------------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_by_device_ends_every_open_session_of_the_device_replaced_and_stores_the_channel(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        host.Clock.Advance(TimeSpan.FromSeconds(5));

        var opened = await OpenOkAsync(host, new SessionOpen(StartOf(admin, media), PlaybackSessionRole.Normal, SessionReplacement.Device, channel));

        Assert.Equal(PlaybackSessionChangeKind.Replaced, opened.Kind);
        var row = await RowAsync(host, opened.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (Guid?)channel, (Guid?)null, (DateTimeOffset?)null), (row.Role, row.ChannelId, row.ViewerId, row.EndedAt));
        foreach (var replaced in new[] { current.SessionId, preload.SessionId })
        {
            var ended = await RowAsync(host, replaced);
            Assert.Equal((SessionEndReason.Replaced, (DateTimeOffset?)Now(host)), (ended.EndReason, ended.EndedAt));
        }
        Assert.Equal([opened.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
        Assert.Equal([opened.SessionId], host.Service<IActiveSessions>().Snapshot().Select(s => s.SessionId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_by_device_is_refused_over_max_streams_by_role_and_writes_nothing(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);

        var refused = await Transitions(host).OpenAsync(
            new SessionOpen(StartOf(admin, media, PlaybackMode.Live, maxStreams: 1), PlaybackSessionRole.Live, SessionReplacement.Device), Ct);

        Assert.Equal((429, PlaybackErrors.LimitReached), (refused.Failure!.Status, refused.Failure.Code));
        Assert.Empty(await OpenOfDeviceAsync(host, admin.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_preload_keeps_the_current_session_replaces_an_earlier_preload_and_counts_against_no_limit(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);

        var first = await OpenOkAsync(host, Preload(admin, media, channel, maxStreams: 1));
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        var second = await OpenOkAsync(host, Preload(admin, media, channel, maxStreams: 1));

        var replaced = await RowAsync(host, first.SessionId);
        Assert.Equal((SessionEndReason.Replaced, (DateTimeOffset?)Now(host)), (replaced.EndReason, replaced.EndedAt));
        Assert.Equal([current.SessionId, second.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
        var open = await RowAsync(host, second.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, (Guid?)channel), (open.Role, open.ChannelId));
        Assert.Null((await RowAsync(host, current.SessionId)).EndedAt);
        Assert.NotNull(host.Service<IActiveSessions>().Find(current.SessionId));
    }

    // --- Advance ----------------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_advance_ends_the_current_session_advanced_and_the_viewer_is_never_without_a_session(DatabaseKind kind)
    {
        var hook = new SessionStoreHook();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, hook.Use);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var viewer = Guid.NewGuid();
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, viewer));
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        Guid? inStore = null;
        Guid? atEnd = null;
        hook.Rendezvous = () =>
        {
            inStore = Transitions(host).FindByViewer(viewer);
            return Task.CompletedTask;
        };
        using var subscription = host.Service<IEventBus>().Subscribe<PlaybackSessionChanged>(change =>
        {
            if (change.SessionId == live.SessionId && change.EndReason == SessionEndReason.Advanced)
                atEnd = Transitions(host).FindByViewer(viewer);
        });

        var next = await OpenOkAsync(host, Advance(admin, media, channel, viewer, live.SessionId, position: 42));

        Assert.Equal(live.SessionId, inStore);
        Assert.Equal(next.SessionId, atEnd);
        Assert.Equal(next.SessionId, Transitions(host).FindByViewer(viewer));
        var ended = await RowAsync(host, live.SessionId);
        Assert.Equal((SessionEndReason.Advanced, (DateTimeOffset?)Now(host)), (ended.EndReason, ended.EndedAt));
        var row = await RowAsync(host, next.SessionId);
        Assert.Equal((PlaybackSessionRole.Live, PlaybackMode.Live, (Guid?)channel, (Guid?)viewer, 42L, (DateTimeOffset?)null),
            (row.Role, row.Mode, row.ChannelId, row.ViewerId, row.PositionTicks, row.EndedAt));
        Assert.Equal([next.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_advance_from_the_same_ended_session_returns_the_successor_without_a_write(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var viewer = Guid.NewGuid();
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, viewer));
        var next = await OpenOkAsync(host, Advance(admin, media, channel, viewer, live.SessionId));
        var rows = await RowCountAsync(host);

        var again = await OpenOkAsync(host, Advance(admin, media, channel, viewer, live.SessionId));
        var otherViewer = await Transitions(host).OpenAsync(Advance(admin, media, channel, Guid.NewGuid(), live.SessionId), Ct);

        Assert.Equal(next.SessionId, again.SessionId);
        Assert.Equal(rows, await RowCountAsync(host));
        Assert.Equal((404, PlaybackErrors.SessionNotFound), (otherViewer.Failure!.Status, otherViewer.Failure.Code));
        Assert.Equal([next.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_advance_whose_insert_fails_twice_gives_409_and_keeps_the_current_session_open(DatabaseKind kind)
    {
        var hook = new SessionStoreHook();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, hook.Use);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var viewer = Guid.NewGuid();
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, viewer));
        var rows = await RowCountAsync(host);
        hook.Failures = 2;

        var failed = await Transitions(host).OpenAsync(Advance(admin, media, channel, viewer, live.SessionId), Ct);

        Assert.Equal((409, PlaybackErrors.SessionConflict), (failed.Failure!.Status, failed.Failure.Code));
        Assert.Equal(0, hook.Failures);
        Assert.Equal(rows, await RowCountAsync(host));
        var row = await RowAsync(host, live.SessionId);
        Assert.Equal(((DateTimeOffset?)null, (SessionEndReason?)null), (row.EndedAt, row.EndReason));
        Assert.NotNull(host.Service<IActiveSessions>().Find(live.SessionId));
        Assert.Equal(live.SessionId, Transitions(host).FindByViewer(viewer));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_advance_from_a_foreign_session_gives_409_and_from_an_ended_one_404(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var second = await AddAdminAsync(host, "second");
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var foreignUser = await OpenOkAsync(host, LiveOpen(second, media, channel, Guid.NewGuid()));
        var foreignDevice = await OpenOkAsync(host, LiveOpen(phone, media, channel, Guid.NewGuid()));
        var own = await OpenOkAsync(host, LiveOpen(admin, media, channel, Guid.NewGuid()));
        await PlaybackHarness.StopAsync(host, admin, own.SessionId, Ct);

        foreach (var (from, status, code) in new[]
        {
            (foreignUser.SessionId, 409, PlaybackErrors.SessionNotReplaceable),
            (foreignDevice.SessionId, 409, PlaybackErrors.SessionNotReplaceable),
            (own.SessionId, 404, PlaybackErrors.SessionNotFound),
            (Guid.NewGuid(), 404, PlaybackErrors.SessionNotFound),
        })
        {
            var refused = await Transitions(host).OpenAsync(Advance(admin, media, channel, Guid.NewGuid(), from), Ct);
            Assert.Equal((status, code), (refused.Failure!.Status, refused.Failure.Code));
        }
        Assert.Null((await RowAsync(host, foreignUser.SessionId)).EndedAt);
        Assert.Null((await RowAsync(host, foreignDevice.SessionId)).EndedAt);
        Assert.Empty(await OpenOfDeviceAsync(host, admin.DeviceId));
    }

    // --- Promotion --------------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_progress_report_of_a_preload_promotes_it_and_ends_the_current_session_advanced(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        host.Clock.Advance(TimeSpan.FromSeconds(5));

        var view = await ProgressOkAsync(host, admin, preload.SessionId, 300, paused: false);

        Assert.Equal(SessionState.Active, view.State);
        var promoted = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (promoted.Role, promoted.EndedAt));
        var ended = await RowAsync(host, current.SessionId);
        Assert.Equal((SessionEndReason.Advanced, (DateTimeOffset?)Now(host)), (ended.EndReason, ended.EndedAt));
        Assert.Null(host.Service<IActiveSessions>().Find(current.SessionId));
        Assert.Equal([preload.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
        Assert.Equal(SessionEndReason.Advanced, (await GetAsync(host, admin, current.SessionId)).EndReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stopping_the_current_session_by_its_user_promotes_the_preload(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));

        await PlaybackHarness.StopAsync(host, admin, current.SessionId, Ct);

        Assert.Equal(SessionEndReason.Stopped, (await RowAsync(host, current.SessionId)).EndReason);
        var promoted = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (promoted.Role, promoted.EndedAt));
        Assert.Equal([preload.SessionId], await OpenOfDeviceAsync(host, admin.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admin_stop_of_the_current_session_ends_the_preload_stopped_without_promotion(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var viewer = await AddAdminAsync(host, "viewer");
        var current = await DecideOkAsync(host, viewer, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(viewer, media, channel));
        host.Clock.Advance(TimeSpan.FromSeconds(5));

        await PlaybackHarness.StopAsync(host, admin, current.SessionId, Ct);

        var ended = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, SessionEndReason.Stopped, (DateTimeOffset?)Now(host)), (ended.Role, ended.EndReason!.Value, ended.EndedAt));
        Assert.Equal(SessionEndReason.Stopped, (await RowAsync(host, current.SessionId)).EndReason);
        Assert.Empty(await OpenOfDeviceAsync(host, viewer.DeviceId));
        Assert.Empty(host.Service<IActiveSessions>().Snapshot());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timeout_of_the_current_session_promotes_the_preload(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var lastActivity = Now(host);
        host.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(60));
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        var promoted = new TaskCompletionSource();
        using var subscription = host.Service<IEventBus>().Subscribe<PlaybackSessionChanged>(change =>
        {
            if (change.SessionId == preload.SessionId && change.Kind == PlaybackSessionChangeKind.DecisionChanged)
                promoted.TrySetResult();
        });

        // The session-timeout timer may close it first; either way the preload takes over.
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        var liveness = await host.Service<ISessionLiveness>().CheckAsync(current.SessionId, Ct);
        await promoted.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((SessionLivenessState.Ended, (SessionEndReason?)SessionEndReason.Timeout), (liveness.State, liveness.EndReason));
        var ended = await RowAsync(host, current.SessionId);
        Assert.Equal((SessionEndReason.Timeout, (DateTimeOffset?)lastActivity), (ended.EndReason, ended.EndedAt));
        var row = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (row.Role, row.EndedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Replaced_and_revoked_current_sessions_do_not_promote_the_preload(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        await DecideOkAsync(host, admin, media.ItemId);
        var replacedPreload = await OpenOkAsync(host, Preload(admin, media, channel));

        var current = await DecideOkAsync(host, admin, media.ItemId);
        var replaced = await RowAsync(host, replacedPreload.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, (SessionEndReason?)SessionEndReason.Replaced), (replaced.Role, replaced.EndReason));

        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        await using (var db = await host.DbAsync(Ct))
        {
            await db.PlaybackSessions.Where(s => s.Id == current.SessionId).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.EndedAt, Now(host))
                .SetProperty(s => s.EndReason, SessionEndReason.Revoked), Ct);
        }
        host.Service<ISessionRegistry>().ApplyEnded([new SessionEnding(current.SessionId, SessionEndingKind.Ended, SessionEndReason.Revoked)]);

        var row = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, (DateTimeOffset?)null), (row.Role, row.EndedAt));
        Assert.Equal([preload.SessionId], host.Service<IActiveSessions>().Snapshot().Select(s => s.SessionId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Promote_is_false_for_a_normal_an_ended_an_unknown_and_a_preload_ended_in_between(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var stopped = await DecideOkAsync(host, admin, media.ItemId);
        await PlaybackHarness.StopAsync(host, admin, stopped.SessionId, Ct);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        await using (var db = await host.DbAsync(Ct))
        {
            await db.PlaybackSessions.Where(s => s.Id == preload.SessionId).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.EndedAt, Now(host))
                .SetProperty(s => s.EndReason, SessionEndReason.Stopped), Ct);
        }

        Assert.False(await Transitions(host).PromoteAsync(current.SessionId, Ct));
        Assert.False(await Transitions(host).PromoteAsync(stopped.SessionId, Ct));
        Assert.False(await Transitions(host).PromoteAsync(Guid.NewGuid(), Ct));
        Assert.False(await Transitions(host).PromoteAsync(preload.SessionId, Ct));

        var row = await RowAsync(host, current.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (row.Role, row.EndedAt));
        Assert.NotNull(host.Service<IActiveSessions>().Find(current.SessionId));
        Assert.Equal(PlaybackSessionRole.Preloaded, (await RowAsync(host, preload.SessionId)).Role);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_promoted_session_takes_over_a_dormant_current_session_and_does_not_become_active_above_the_limit(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var dormantSince = Now(host);
        host.Clock.Advance(TimeSpan.FromSeconds(121));
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel, maxStreams: 1));

        Assert.True(await Transitions(host).PromoteAsync(preload.SessionId, Ct));
        host.Service<ISessionRegistry>().Touch(preload.SessionId);

        Assert.Equal(dormantSince, (await RowAsync(host, preload.SessionId)).LastStreamedAt);
        var view = await GetAsync(host, admin, preload.SessionId);
        Assert.Equal((SessionState.Dormant, SessionView.BlockedByLimit), (view.State, view.BlockedBy));
        Assert.Equal(SessionLivenessState.Blocked, (await host.Service<ISessionLiveness>().CheckAsync(preload.SessionId, Ct)).State);
        Assert.Equal(SessionEndReason.Advanced, (await RowAsync(host, current.SessionId)).EndReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_preload_promoted_by_a_stop_while_another_device_holds_the_limit_is_dormant_and_blocked(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        host.Clock.Advance(TimeSpan.FromSeconds(121));
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel, maxStreams: 1));

        await PlaybackHarness.StopAsync(host, admin, current.SessionId, Ct);

        await AssertPromotedAndBlockedAsync(host, admin, preload.SessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_preload_promoted_by_a_timeout_while_another_device_holds_the_limit_is_dormant_and_blocked(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        host.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(60));
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel, maxStreams: 1));
        var promoted = new TaskCompletionSource();
        using var subscription = host.Service<IEventBus>().Subscribe<PlaybackSessionChanged>(change =>
        {
            if (change.SessionId == preload.SessionId && change.Kind == PlaybackSessionChangeKind.DecisionChanged)
                promoted.TrySetResult();
        });

        // The session-timeout timer may close it first; either way the preload takes over.
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        await host.Service<ISessionLiveness>().CheckAsync(current.SessionId, Ct);
        await promoted.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(SessionEndReason.Timeout, (await RowAsync(host, current.SessionId)).EndReason);
        await AssertPromotedAndBlockedAsync(host, await FreshAsync(host, admin), preload.SessionId);
    }

    private static async Task AssertPromotedAndBlockedAsync(AuthHost host, AuthTokens owner, Guid sessionId)
    {
        var row = await RowAsync(host, sessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (row.Role, row.EndedAt));
        host.Service<ISessionRegistry>().Touch(sessionId);
        var view = await GetAsync(host, owner, sessionId);
        Assert.Equal((SessionState.Dormant, SessionView.BlockedByLimit), (view.State, view.BlockedBy));
        Assert.Equal(SessionLivenessState.Blocked, (await host.Service<ISessionLiveness>().CheckAsync(sessionId, Ct)).State);
        Assert.Equal(1, host.Service<IActiveSessions>().Snapshot().Count(s => s.State == SessionState.Active));
    }

    // --- Preload timeout --------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unpromoted_preload_ends_timeout_at_its_last_activity_in_the_timer_round_and_a_promoted_one_does_not(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var current = await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        host.Service<ISessionRegistry>().Touch(preload.SessionId);
        var lastActivity = Now(host);

        host.Clock.Advance(TimeSpan.FromSeconds(90));
        await host.Service<ISessionRegistry>().CloseIdleAsync(Ct);
        Assert.Null((await RowAsync(host, preload.SessionId)).EndedAt);

        host.Clock.Advance(TimeSpan.FromSeconds(1));
        await host.Service<ISessionRegistry>().CloseIdleAsync(Ct);

        var ended = await RowAsync(host, preload.SessionId);
        Assert.Equal((SessionEndReason.Timeout, (DateTimeOffset?)lastActivity), (ended.EndReason, ended.EndedAt));
        Assert.Null((await RowAsync(host, current.SessionId)).EndedAt);

        var next = await OpenOkAsync(host, Preload(admin, media, channel));
        Assert.True(await Transitions(host).PromoteAsync(next.SessionId, Ct));
        host.Clock.Advance(TimeSpan.FromSeconds(121));
        await host.Service<ISessionRegistry>().CloseIdleAsync(Ct);

        var promoted = await RowAsync(host, next.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (promoted.Role, promoted.EndedAt));
        Assert.NotNull(host.Service<IActiveSessions>().Find(next.SessionId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_check_of_a_preload_past_the_timeout_answers_ended_timeout(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, null, ("LiveTv:PreloadTimeoutSeconds", "30"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        await DecideOkAsync(host, admin, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));
        var liveness = host.Service<ISessionLiveness>();

        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(SessionLivenessState.Alive, (await liveness.CheckAsync(preload.SessionId, Ct)).State);
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var ended = await liveness.CheckAsync(preload.SessionId, Ct);

        Assert.Equal((SessionLivenessState.Ended, (SessionEndReason?)SessionEndReason.Timeout), (ended.State, ended.EndReason));
        Assert.Equal(SessionEndReason.Timeout, (await RowAsync(host, preload.SessionId)).EndReason);
    }

    // --- Re-decide by role ------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Re_deciding_a_preload_under_max_streams_one_passes_and_keeps_the_role(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await DecideOkAsync(host, phone, media.ItemId);
        var preload = await OpenOkAsync(host, Preload(admin, media, channel));

        var redecided = await host.Service<ISessionRegistry>().StartOrReplaceAsync(
            StartOf(admin, media, PlaybackMode.Remux, maxStreams: 1) with { SessionId = preload.SessionId }, Ct);

        Assert.Equal((preload.SessionId, PlaybackSessionChangeKind.DecisionChanged), (redecided.Value!.SessionId, redecided.Value.Kind));
        var row = await RowAsync(host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, PlaybackMode.Remux, (Guid?)channel, (DateTimeOffset?)null), (row.Role, row.Mode, row.ChannelId, row.EndedAt));
        Assert.True(await Transitions(host).PromoteAsync(preload.SessionId, Ct));
    }

    // --- Mode change ------------------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mode_change_to_transcode_respects_max_transcodes_to_live_always_passes_and_a_restart_ends_the_session_timeout(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await OpenOkAsync(host, new SessionOpen(StartOf(phone, media, PlaybackMode.Transcode), PlaybackSessionRole.Normal, SessionReplacement.Device));
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, Guid.NewGuid()));

        var refused = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, 1, Ct);
        Assert.Equal((429, PlaybackErrors.LimitReached), (refused.Failure!.Status, refused.Failure.Code));
        Assert.Equal(PlaybackMode.Live, host.Service<IActiveSessions>().Find(live.SessionId)!.Decision.Mode);
        Assert.Equal(PlaybackMode.Live, (await RowAsync(host, live.SessionId)).Mode);

        var changed = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, 2, Ct);
        Assert.Equal((live.SessionId, PlaybackSessionChangeKind.DecisionChanged), (changed.Value!.SessionId, changed.Value.Kind));
        var row = await RowAsync(host, live.SessionId);
        Assert.Equal((PlaybackMode.Transcode, PlaybackMode.Transcode), (row.Mode, PlaybackJson.ReadDecision(row.Decision)!.Mode));

        Assert.Equal(PlaybackMode.Transcode, host.Service<IActiveSessions>().Find(live.SessionId)!.Decision.Mode);

        host.Service<ISessionRegistry>().ApplyUserLimits(admin.UserId, 1, 1);
        var back = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Live, null, Ct);
        Assert.Equal(live.SessionId, back.Value!.SessionId);
        Assert.Equal(PlaybackMode.Live, (await RowAsync(host, live.SessionId)).Mode);
        Assert.Equal(PlaybackMode.Live, host.Service<IActiveSessions>().Find(live.SessionId)!.Decision.Mode);

        // D-14: no live session survives a restart, a mode change afterwards finds nothing.
        await host.RestartAsync(Ct);
        var ended = await RowAsync(host, live.SessionId);
        Assert.Equal((SessionEndReason.Timeout, (DateTimeOffset?)Now(host)), (ended.EndReason, ended.EndedAt));
        Assert.Null(host.Service<IActiveSessions>().Find(live.SessionId));
        var gone = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, null, Ct);
        Assert.Equal((404, PlaybackErrors.SessionNotFound), (gone.Failure!.Status, gone.Failure.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mode_change_to_transcode_is_refused_over_server_max_transcodes(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, null, ("Playback:ServerMaxTranscodes", "1"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var second = await AddAdminAsync(host, "second");
        var transcoding = await OpenOkAsync(host,
            new SessionOpen(StartOf(second, media, PlaybackMode.Transcode), PlaybackSessionRole.Normal, SessionReplacement.Device));
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, Guid.NewGuid()));

        var refused = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, null, Ct);
        Assert.Equal((429, PlaybackErrors.LimitReached), (refused.Failure!.Status, refused.Failure.Code));

        await PlaybackHarness.StopAsync(host, second, transcoding.SessionId, Ct);
        var changed = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, null, Ct);
        Assert.Equal(live.SessionId, changed.Value!.SessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mode_change_and_a_transcode_start_of_another_user_under_server_max_one_let_exactly_one_win(DatabaseKind kind)
    {
        var hook = new SessionStoreHook();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, hook.Use, ("Playback:ServerMaxTranscodes", "1"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var second = await AddAdminAsync(host, "second");
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, Guid.NewGuid()));
        var transcodeStart = new SessionOpen(StartOf(second, media, PlaybackMode.Transcode), PlaybackSessionRole.Normal, SessionReplacement.Device);

        // The mode change waits inside its store write while the other user's start checks the limit.
        PlaybackResult<SessionStarted>? start = null;
        hook.Rendezvous = async () => start = await Transitions(host).OpenAsync(transcodeStart, Ct);
        var changed = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, null, Ct);

        Assert.Equal(live.SessionId, changed.Value!.SessionId);
        Assert.Equal((429, PlaybackErrors.LimitReached), (start!.Failure!.Status, start.Failure.Code));
        Assert.Empty(await OpenOfDeviceAsync(host, second.DeviceId));

        // The other way round: the start waits inside its insert while the mode change checks the limit.
        Assert.NotNull((await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Live, null, Ct)).Value);
        PlaybackResult<SessionStarted>? change = null;
        hook.Rendezvous = async () => change = await Transitions(host).SetModeAsync(live.SessionId, PlaybackMode.Transcode, null, Ct);
        var started = await Transitions(host).OpenAsync(transcodeStart, Ct);

        Assert.NotNull(started.Value);
        Assert.Equal((429, PlaybackErrors.LimitReached), (change!.Failure!.Status, change.Failure.Code));
        Assert.Equal(PlaybackMode.Live, (await RowAsync(host, live.SessionId)).Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mode_change_of_a_session_that_is_not_live_throws_and_of_an_ended_one_gives_404(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var normal = await DecideOkAsync(host, admin, media.ItemId);

        await Assert.ThrowsAsync<ArgumentException>(() => Transitions(host).SetModeAsync(normal.SessionId, PlaybackMode.Transcode, null, Ct));
        await PlaybackHarness.StopAsync(host, admin, normal.SessionId, Ct);
        var gone = await Transitions(host).SetModeAsync(normal.SessionId, PlaybackMode.Live, null, Ct);

        Assert.Equal((404, PlaybackErrors.SessionNotFound), (gone.Failure!.Status, gone.Failure.Code));
        Assert.Equal(PlaybackMode.DirectPlay, (await RowAsync(host, normal.SessionId)).Mode);
    }

    // --- Viewer and run slots ---------------------------------------------------------------------------------------

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Find_by_viewer_finds_the_open_session_and_nothing_after_a_restart_or_a_stop(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var channel = await AddChannelAsync(host, admin.UserId);
        var viewer = Guid.NewGuid();
        var live = await OpenOkAsync(host, LiveOpen(admin, media, channel, viewer));

        Assert.Equal(live.SessionId, Transitions(host).FindByViewer(viewer));
        Assert.Null(Transitions(host).FindByViewer(Guid.NewGuid()));
        await host.RestartAsync(Ct);
        Assert.Null(Transitions(host).FindByViewer(viewer));
        Assert.Equal(SessionEndReason.Timeout, (await RowAsync(host, live.SessionId)).EndReason);

        admin = await FreshAsync(host, admin);
        var second = Guid.NewGuid();
        var replayed = await OpenOkAsync(host, LiveOpen(admin, media, channel, second));
        Assert.Equal(replayed.SessionId, Transitions(host).FindByViewer(second));
        await PlaybackHarness.StopAsync(host, admin, replayed.SessionId, Ct);
        Assert.Null(Transitions(host).FindByViewer(second));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_run_slot_counts_as_a_server_transcode_until_it_is_released(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, null, ("Playback:ServerMaxTranscodes", "1"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var transitions = Transitions(host);
        var transcode = new SessionOpen(StartOf(admin, media, PlaybackMode.Transcode), PlaybackSessionRole.Normal, SessionReplacement.Device);

        Assert.True(transitions.TryAcquireRunSlot("channel-a"));
        Assert.True(transitions.TryAcquireRunSlot("channel-a"));
        Assert.False(transitions.TryAcquireRunSlot("channel-b"));
        Assert.Equal(["channel-a"], host.Service<SessionRegistry>().HeldRunSlots);
        var refused = await transitions.OpenAsync(transcode, Ct);
        Assert.Equal((429, PlaybackErrors.LimitReached), (refused.Failure!.Status, refused.Failure.Code));

        transitions.ReleaseRunSlot("channel-a");
        Assert.Empty(host.Service<SessionRegistry>().HeldRunSlots);
        Assert.True(transitions.TryAcquireRunSlot("channel-b"));
        transitions.ReleaseRunSlot("channel-b");
        Assert.NotNull((await transitions.OpenAsync(transcode, Ct)).Value);
        Assert.False(transitions.TryAcquireRunSlot("channel-c"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_server_max_transcodes_every_run_slot_is_granted(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, null, ("Playback:ServerMaxTranscodes", "0"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var transitions = Transitions(host);

        Assert.True(transitions.TryAcquireRunSlot("a"));
        Assert.True(transitions.TryAcquireRunSlot("b"));
        Assert.True(transitions.TryAcquireRunSlot("c"));

        Assert.Equal(["a", "b", "c"], host.Service<SessionRegistry>().HeldRunSlots);
        var start = new SessionOpen(StartOf(admin, media, PlaybackMode.Transcode), PlaybackSessionRole.Normal, SessionReplacement.Device);
        Assert.NotNull((await transitions.OpenAsync(start, Ct)).Value);
    }

    // --- Helpers ----------------------------------------------------------------------------------------------------

    private static ISessionTransitions Transitions(AuthHost host) => host.Service<ISessionTransitions>();

    private static DateTimeOffset Now(AuthHost host) => SnugshelfDbContext.TruncateToMicroseconds(host.Clock.GetUtcNow());

    private static PlaybackStart StartOf(AuthTokens device, PlaybackMedia media, PlaybackMode mode = PlaybackMode.DirectPlay, int? maxStreams = null,
        long position = 0) =>
        new(device.UserId, device.DeviceId, media.ItemId, media.VersionId, new PlaybackDecision(mode, [], null, null, null, false), false, position,
            null, maxStreams);

    private static SessionOpen Preload(AuthTokens device, PlaybackMedia media, Guid channel, int? maxStreams = null) =>
        new(StartOf(device, media, maxStreams: maxStreams), PlaybackSessionRole.Preloaded, SessionReplacement.PreloadedOfDevice, channel);

    private static SessionOpen LiveOpen(AuthTokens device, PlaybackMedia media, Guid channel, Guid viewer) =>
        new(StartOf(device, media, PlaybackMode.Live), PlaybackSessionRole.Live, SessionReplacement.Device, channel, viewer);

    private static SessionOpen Advance(AuthTokens device, PlaybackMedia media, Guid channel, Guid viewer, Guid from, long position = 0) =>
        new(StartOf(device, media, PlaybackMode.Live, position: position), PlaybackSessionRole.Live, SessionReplacement.Advance, channel, viewer, from);

    private static async Task<SessionStarted> OpenOkAsync(AuthHost host, SessionOpen open)
    {
        var result = await Transitions(host).OpenAsync(open, Ct);
        Assert.True(result.Value is not null, $"{result.Failure?.Status} {result.Failure?.Code}");
        return result.Value;
    }

    private static async Task<PlaybackSession> RowAsync(AuthHost host, Guid sessionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct);
    }

    private static async Task<int> RowCountAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.CountAsync(Ct);
    }

    /// <summary>Open sessions of the device, the current one first, then the preloaded one.</summary>
    private static async Task<List<Guid>> OpenOfDeviceAsync(AuthHost host, Guid deviceId)
    {
        await using var db = await host.DbAsync(Ct);
        var open = await db.PlaybackSessions.AsNoTracking().Where(s => s.DeviceId == deviceId && s.EndedAt == null).ToListAsync(Ct);
        Assert.True(open.Count(s => s.Role != PlaybackSessionRole.Preloaded) <= 1, "more than one current session");
        Assert.True(open.Count(s => s.Role == PlaybackSessionRole.Preloaded) <= 1, "more than one preloaded session");
        return [.. open.OrderBy(s => s.Role == PlaybackSessionRole.Preloaded).Select(s => s.Id)];
    }

    private static async Task<Guid> AddChannelAsync(AuthHost host, Guid ownerId)
    {
        var now = host.Clock.GetUtcNow();
        await using var db = await host.DbAsync(Ct);
        var channel = new Channel
        {
            Number = 1, Name = "One", OwnerUserId = ownerId, Visibility = ChannelVisibility.AllUsers, Epoch = now, TimeZone = "UTC",
            ProfileKey = "1080p", CreatedAt = now, UpdatedAt = now,
        };
        db.Channels.Add(channel);
        await db.SaveChangesAsync(Ct);
        return channel.Id;
    }
}
