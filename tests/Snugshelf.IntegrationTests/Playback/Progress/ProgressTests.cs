using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.Server.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Progress;
using static Snugshelf.IntegrationTests.Playback.Progress.ProgressKit;

namespace Snugshelf.IntegrationTests.Playback.Progress;

/// <summary>
/// Fortschritt und Gesehen-Schwelle (Plan <c>m3-progress</c>, D28, D84): Fortsetzen-Punkt, Anspielen, genau ein
/// <c>PlayEvent(Origin=Session)</c> je Session, Ausnahmen (Fortsetzen ab der Schwelle, keine Laufzeit, <c>Manual</c> seit
/// Start), zwei Devices, Stopp (auch durch einen Admin), Konflikt mit <c>PUT /items/{id}/state</c>, Aufbewahrung, Last unter SQLite.
/// </summary>
public sealed class ProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly long Runtime = PlaybackHarness.MovieRuntime.Ticks;

    private static long Threshold(AuthHost host) =>
        ProgressRules.ThresholdTicks(host.Service<SnugshelfSettings>().Playback, PlaybackHarness.MovieRuntime)!.Value;

    private static async Task<Guid> DecideAtAsync(AuthHost host, AuthTokens tokens, Guid itemId, long positionTicks)
    {
        using var response = await PlaybackHarness.SendDecideAsync(host, tokens, new { itemId, positionTicks, deviceProfile = Profiles.Mkv }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!.SessionId;
    }

    private static async Task<(Guid AdminId, Guid ItemId)> MovieWithStoredPositionAsync(AuthHost host, AuthTokens admin, long positionTicks)
    {
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await using var db = await host.DbAsync(Ct);
        db.UserItemStates.Add(new UserItemState { UserId = adminId, ItemId = media.ItemId, PositionTicks = positionTicks });
        await db.SaveChangesAsync(Ct);
        return (adminId, media.ItemId);
    }

    private static async Task<AuthTokens> RestartFlushedAsync(AuthHost host, AuthTokens tokens)
    {
        await host.Service<IPlaybackWriteBuffer>().FlushAsync(Ct);
        await host.RestartAsync(Ct);
        return await host.RefreshAsync(tokens.RefreshToken, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Below_two_minutes_stores_no_position_and_above_stores_it_and_the_resume(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(1.5), paused: false, Ct);
        Assert.True((await StateAsync(host, adminId, media.ItemId, Ct))?.PositionTicks is null or 0);

        host.Clock.Advance(TimeSpan.FromSeconds(30));
        var resumedAt = host.Clock.GetUtcNow();
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(3), paused: false, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(4), paused: true, Ct);

        var state = await StateAsync(host, adminId, media.ItemId, Ct);
        Assert.NotNull(state);
        Assert.Equal(Minutes(4), state.PositionTicks);
        // Einmal je Session: die zweite Meldung über 2 min verschiebt das Anspielen nicht.
        Assert.Equal(resumedAt, state.LastResumedAt);
        Assert.Equal(resumedAt, state.LastPlayedAt);
        Assert.Equal((0, false), (state.PlayCount, state.Watched));
        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Seek_over_the_threshold_writes_exactly_one_event_also_after_a_track_change(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var bus = host.Service<IEventBus>();
        var progressEvents = new List<ProgressClientEvent>();
        var stateEvents = new List<ItemStateChangedEvent>();
        using var a = bus.Subscribe<ProgressClientEvent>(e => { lock (progressEvents) progressEvents.Add(e); });
        using var b = bus.Subscribe<ItemStateChangedEvent>(e => { lock (stateEvents) stateEvents.Add(e); });
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(10), paused: false, Ct);

        host.Clock.Advance(TimeSpan.FromSeconds(10));
        var watchedAt = host.Clock.GetUtcNow();
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(95), paused: false, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(96), paused: false, Ct);
        // Spurwechsel: decide mit sessionId behält die Session (ARCHITECTURE §10), kein zweites Event.
        var changed = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct, sessionId: decided.SessionId);
        Assert.Equal(decided.SessionId, changed.SessionId);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(97), paused: false, Ct);

        var played = Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.Equal((PlayOrigin.Session, (Guid?)decided.SessionId, (long?)Runtime, watchedAt), (played.Origin, played.PlaybackSessionId, played.DurationTicks, played.PlayedAt));
        var state = (await StateAsync(host, adminId, media.ItemId, Ct))!;
        Assert.Equal((true, (DateTimeOffset?)watchedAt, 1, 0L, (DateTimeOffset?)watchedAt), (state.Watched, state.WatchedChangedAt, state.PlayCount, state.PositionTicks, state.LastPlayedAt));
        lock (progressEvents)
        {
            Assert.Equal([false, true, true, true], progressEvents.Select(e => e.Watched));
            Assert.Equal(Minutes(10), progressEvents[0].PositionTicks);
            Assert.All(progressEvents.Skip(1), e => Assert.Equal(0, e.PositionTicks));
        }
        lock (stateEvents)
            Assert.Equal([media.ItemId], Assert.Single(stateEvents).ItemIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Concurrent_reports_over_the_threshold_write_one_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(95 + i), paused: false, Ct)));

        Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        var state = (await StateAsync(host, adminId, media.ItemId, Ct))!;
        Assert.Equal((true, 1), (state.Watched, state.PlayCount));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resuming_from_beyond_the_threshold_writes_no_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await using (var db = await host.DbAsync(Ct))
        {
            db.UserItemStates.Add(new UserItemState { UserId = adminId, ItemId = media.ItemId, PositionTicks = Minutes(92) });
            await db.SaveChangesAsync(Ct);
        }
        // D140: a resume declares its start; decide without positionTicks starts at 0.
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, Minutes(92));

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(92), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(96), paused: false, Ct);

        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.False((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_session_started_past_the_threshold_without_a_stored_position_writes_no_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var threshold = Threshold(host);
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, threshold + Minutes(1));

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, threshold + Minutes(2), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Runtime / 100 * 99, paused: false, Ct);

        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.False((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_session_started_exactly_at_the_threshold_writes_no_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, Threshold(host));

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Runtime / 100 * 99, paused: false, Ct);

        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.False((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_session_started_one_tick_below_the_threshold_writes_exactly_one_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var threshold = Threshold(host);
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, threshold - 1);

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, threshold, paused: false, Ct);

        var played = Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.Equal((PlayOrigin.Session, (Guid?)sessionId), (played.Origin, played.PlaybackSessionId));
        Assert.True((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_a_stored_position_below_the_threshold_a_restart_from_zero_writes_exactly_one_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var (adminId, itemId) = await MovieWithStoredPositionAsync(host, admin, Minutes(30));
        var sessionId = await DecideAtAsync(host, admin, itemId, 0);

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(95), paused: false, Ct);

        Assert.Equal(sessionId, Assert.Single(await EventsAsync(host, adminId, itemId, Ct)).PlaybackSessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_a_stored_position_below_the_threshold_a_resume_writes_exactly_one_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var (adminId, itemId) = await MovieWithStoredPositionAsync(host, admin, Minutes(30));
        var sessionId = await DecideAtAsync(host, admin, itemId, Minutes(30));

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(95), paused: false, Ct);

        Assert.Equal(sessionId, Assert.Single(await EventsAsync(host, adminId, itemId, Ct)).PlaybackSessionId);
    }

    /// <summary>D140: only the history import (Plex <c>viewOffset</c>) stores a position at or past the threshold.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_an_imported_position_past_the_threshold_a_restart_from_zero_writes_exactly_one_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var (adminId, itemId) = await MovieWithStoredPositionAsync(host, admin, Threshold(host) + Minutes(1));
        var sessionId = await DecideAtAsync(host, admin, itemId, 0);

        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(30), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(95), paused: false, Ct);

        var played = Assert.Single(await EventsAsync(host, adminId, itemId, Ct));
        Assert.Equal((PlayOrigin.Session, (Guid?)sessionId), (played.Origin, played.PlaybackSessionId));
        var state = (await StateAsync(host, adminId, itemId, Ct))!;
        Assert.Equal((true, 0L), (state.Watched, state.PositionTicks));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_flushed_session_below_the_threshold_writes_exactly_one_event_after_a_host_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, 0);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(50), paused: false, Ct);

        admin = await RestartFlushedAsync(host, admin);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(95), paused: false, Ct);

        Assert.Equal(sessionId, Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct)).PlaybackSessionId);
        Assert.True((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);
    }

    /// <summary>D-8 accepted limitation: after a restart the session row holds the flushed position past the threshold.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_event_of_a_flushed_session_past_the_threshold_is_not_caught_up_after_a_host_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var sessionId = await DecideAtAsync(host, admin, media.ItemId, 0);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(91), paused: false, Ct);
        Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        await using (var db = await host.DbAsync(Ct))
            await db.PlayEvents.Where(e => e.PlaybackSessionId == sessionId).ExecuteDeleteAsync(Ct);

        admin = await RestartFlushedAsync(host, admin);
        await PlaybackHarness.ProgressOkAsync(host, admin, sessionId, Minutes(95), paused: false, Ct);

        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_runtime_there_is_no_event_but_the_position_is_stored(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await using (var db = await host.DbAsync(Ct))
            await db.MediaVersions.Where(v => v.ItemId == media.ItemId).ExecuteUpdateAsync(u => u.SetProperty(v => v.Runtime, (TimeSpan?)null), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(99), paused: false, Ct);

        Assert.Empty(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.Equal(Minutes(99), (await StateAsync(host, adminId, media.ItemId, Ct))!.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Manual_watched_during_the_session_wins_and_both_writers_succeed(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(80), paused: false, Ct);

        host.Clock.Advance(TimeSpan.FromSeconds(5));
        await SetStateAsync(host, admin, media.ItemId, new { watched = true }, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(85), paused: false, Ct);
        Assert.True((await StateAsync(host, adminId, media.ItemId, Ct))!.Watched);

        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(95), paused: false, Ct);

        // M-7: das Manual-Event seit Start der Session zählt, kein zweites Play.
        var only = Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.Equal(PlayOrigin.Manual, only.Origin);
        var state = (await StateAsync(host, adminId, media.ItemId, Ct))!;
        Assert.Equal((true, 1, 0L), (state.Watched, state.PlayCount, state.PositionTicks));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_devices_write_two_events(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var second = await PlaybackHarness.NewDeviceAsync(host, PlaybackHarness.AdminName, Ct);
        var first = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var other = await PlaybackHarness.DecideAsync(host, second, media.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, first.SessionId, Minutes(50), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, second, other.SessionId, Minutes(60), paused: false, Ct);

        await PlaybackHarness.ProgressOkAsync(host, admin, first.SessionId, Minutes(95), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, second, other.SessionId, Minutes(95), paused: false, Ct);

        var events = await EventsAsync(host, adminId, media.ItemId, Ct);
        Assert.Equal(new HashSet<Guid?> { first.SessionId, other.SessionId }, events.Select(e => e.PlaybackSessionId).ToHashSet());
        Assert.Equal(2, (await StateAsync(host, adminId, media.ItemId, Ct))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stop_saves_the_last_position_also_when_an_admin_stops_a_foreign_session(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [2], Ct);
        var (userId, user) = await PlaybackHarness.AddUserAsync(host, admin, "viewer", [show.LibraryId], Ct);
        var device = await PlaybackHarness.NewDeviceAsync(host, "viewer", Ct);
        var own = await PlaybackHarness.DecideAsync(host, user, show.Episodes[0].ItemId, Ct);
        var foreign = await PlaybackHarness.DecideAsync(host, device, show.Episodes[1].ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, user, own.SessionId, Minutes(10), paused: false, Ct);
        await PlaybackHarness.ProgressOkAsync(host, device, foreign.SessionId, Minutes(20), paused: true, Ct);
        // Zurücksetzen, damit nur der Stopp die Position schreiben kann.
        await using (var db = await host.DbAsync(Ct))
            await db.UserItemStates.Where(s => s.UserId == userId).ExecuteUpdateAsync(u => u.SetProperty(s => s.PositionTicks, 0L), Ct);

        await PlaybackHarness.StopAsync(host, user, own.SessionId, Ct);
        await PlaybackHarness.StopAsync(host, admin, foreign.SessionId, Ct);

        Assert.Equal(Minutes(10), (await StateAsync(host, userId, show.Episodes[0].ItemId, Ct))!.PositionTicks);
        Assert.Equal(Minutes(20), (await StateAsync(host, userId, show.Episodes[1].ItemId, Ct))!.PositionTicks);
        Assert.Null(await StateAsync(host, await UserIdAsync(host, PlaybackHarness.AdminName, Ct), show.Episodes[1].ItemId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watched_episode_announces_item_season_and_show(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct);
        var episode = show.Episodes[0];
        var received = new List<ItemStateChangedEvent>();
        using var subscription = host.Service<IEventBus>().Subscribe<ItemStateChangedEvent>(e => { lock (received) received.Add(e); });
        var decided = await PlaybackHarness.DecideAsync(host, admin, episode.ItemId, Ct);

        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(44), paused: false, Ct);

        lock (received)
            Assert.Equal(new HashSet<Guid> { episode.ItemId, episode.SeasonId, show.ShowId }, Assert.Single(received).ItemIds.ToHashSet());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_removes_the_session_but_keeps_the_event(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(95), paused: false, Ct);
        await PlaybackHarness.StopAsync(host, admin, decided.SessionId, Ct);

        var step = host.Host.Services.GetServices<IHousekeepingStep>().Single(s => s.Name == "playback-sessions");
        HousekeepingStepResult result;
        do
        {
            await using var db = await host.DbAsync(Ct);
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            result = await step.RunAsync(db, new HousekeepingContext(host.Clock.GetUtcNow().AddDays(400)), Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }
        while (result.More);

        await using var check = await host.DbAsync(Ct);
        Assert.False(await check.PlaybackSessions.AnyAsync(s => s.Id == decided.SessionId, Ct));
        var kept = Assert.Single(await EventsAsync(host, adminId, media.ItemId, Ct));
        Assert.Null(kept.PlaybackSessionId);
    }

    /// <summary>
    /// H-3: 10 Sessions melden je 10 s über 2 min (Fake-Uhr) parallel zu einem <c>scan</c>, kein <c>SQLITE_BUSY</c> (jede
    /// Meldung 200), p95 im Testlog. Benchmark B1 mit dem echten Weg bleibt im Nachzug von M3.
    /// </summary>
    [Fact]
    public async Task Sqlite_ten_sessions_reporting_during_a_scan_never_fail()
    {
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [10], Ct);
        var devices = new List<(AuthTokens Tokens, Guid SessionId)>();
        for (var i = 0; i < 10; i++)
        {
            var tokens = i == 0 ? admin : await PlaybackHarness.NewDeviceAsync(host, PlaybackHarness.AdminName, Ct);
            devices.Add((tokens, (await PlaybackHarness.DecideAsync(host, tokens, show.Episodes[i].ItemId, Ct)).SessionId));
        }
        var (libraryId, folder) = await PlaybackHarness.AddMovieLibraryAsync(host, admin, Ct);
        for (var i = 0; i < 200; i++)
        {
            var movie = Path.Combine(folder, $"Film {i} ({2000 + (i % 20)})");
            Directory.CreateDirectory(movie);
            await File.WriteAllBytesAsync(Path.Combine(movie, $"Film {i}.mkv"), [], Ct);
        }
        using var accepted = await host.SendJsonAsync(HttpMethod.Post, $"/api/v1/libraries/{libraryId}/scan", admin.AccessToken, new { }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var jobId = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("jobId").GetGuid();

        var durations = new List<double>();
        var rounds = new List<double>();
        for (var round = 1; round <= 12; round++)
        {
            host.Clock.Advance(TimeSpan.FromSeconds(10));
            var position = TimeSpan.FromSeconds(110 + round * 10).Ticks;
            var timings = await Task.WhenAll(devices.Select(async d =>
            {
                var watch = Stopwatch.StartNew();
                using var response = await PlaybackHarness.ProgressAsync(host, d.Tokens, d.SessionId, position, paused: false, Ct);
                Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
                return watch.Elapsed.TotalMilliseconds;
            }));
            durations.AddRange(timings);
            rounds.Add(timings.Max());
        }

        JobState state;
        var wait = Stopwatch.StartNew();
        do
        {
            await using var db = await host.DbAsync(Ct);
            state = await db.Jobs.Where(j => j.Id == jobId).Select(j => j.State).SingleAsync(Ct);
            if (state is JobState.Succeeded or JobState.Failed)
                break;
            await Task.Delay(100, Ct);
        }
        while (wait.Elapsed < TimeSpan.FromMinutes(2));
        Assert.Equal(JobState.Succeeded, state);
        // Runde 1 enthält die erste Meldung je Session (Laufzeit laden, Anspielen mit Neuaufbau, JIT): getrennt ausweisen.
        var warm = durations.Skip(devices.Count).Order().ToList();
        var warmP95 = warm[(int)Math.Ceiling(warm.Count * 0.95) - 1];
        durations.Sort();
        var p95 = durations[(int)Math.Ceiling(durations.Count * 0.95) - 1];
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Sqlite: {durations.Count} progress reports during a scan of 200 files, p50 {durations[durations.Count / 2]:F1} ms, p95 {p95:F1} ms, max {durations[^1]:F1} ms, p95 without round 1 {warmP95:F1} ms, slowest per round {string.Join(" / ", rounds.Select(r => r.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)))} ms");
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        foreach (var episode in show.Episodes)
            Assert.Equal(TimeSpan.FromSeconds(230).Ticks, (await StateAsync(host, adminId, episode.ItemId, Ct))?.PositionTicks);
    }
}
