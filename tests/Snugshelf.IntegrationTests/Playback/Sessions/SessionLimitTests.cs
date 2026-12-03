using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Sessions;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>
/// Limits des Registers (D30, D39, B-1, H-2, H-3): <c>MaxStreams</c>, <c>MaxTranscodes</c>, <c>Playback:ServerMaxTranscodes</c>,
/// eine Session pro Device, ruhende Sessions über dem Limit (429 für Medien, Progress gespeichert, <c>blockedBy=limit</c>).
/// </summary>
public sealed class SessionLimitTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Same_device_replaces_and_two_devices_get_two_sessions(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var next = await AddSecondMovieAsync(host, media);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);

        // „Nächste Folge“ unter MaxStreams=1 auf demselben Device: 200, die vorige endet mit Replaced (H-3).
        var first = await DecideOkAsync(host, admin, media.ItemId);
        var second = await DecideOkAsync(host, admin, next);
        Assert.Equal(SessionEndReason.Replaced, (await GetAsync(host, admin, first.SessionId)).EndReason);
        await AssertCodeAsync(await DecideAsync(host, admin, media.ItemId, first.SessionId), HttpStatusCode.Conflict, PlaybackErrors.SessionNotReplaceable);
        await AssertCodeAsync(await DecideAsync(host, admin, media.ItemId, second.SessionId), HttpStatusCode.Conflict, PlaybackErrors.SessionNotReplaceable);

        // Ohne Limit: zwei Devices desselben Users, zwei Sessions.
        await SetLimitsAsync(host, admin.UserId, maxStreams: null);
        var other = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var third = await DecideOkAsync(host, other, next);
        var open = host.Service<IActiveSessions>().Snapshot();
        Assert.Equal(new[] { second.SessionId, third.SessionId }.Order(), open.Select(s => s.SessionId).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_closed_tab_blocks_max_streams_only_until_it_is_dormant_and_cannot_come_back_over_the_limit(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);

        var tab = await DecideOkAsync(host, admin, media.ItemId);
        await AssertCodeAsync(await DecideAsync(host, phone, media.ItemId), HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);

        // Tab ohne Stop zu: nach ActiveStreamSeconds ruhend, das zweite Gerät darf.
        host.Clock.Advance(TimeSpan.FromSeconds(121));
        var played = await DecideOkAsync(host, phone, media.ItemId);

        // Die ruhende Session über dem Limit: Medien 429, Progress gespeichert, aber nicht aktiv, GET dormant/limit.
        await AssertCodeAsync(await PlaybackHarness.GetAnonymousAsync(host, tab.StreamUrl, Ct), HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);
        var progress = await ProgressOkAsync(host, admin, tab.SessionId, 777, paused: false);
        Assert.Equal(SessionState.Dormant, progress.State);
        Assert.Equal(SessionView.BlockedByLimit, progress.BlockedBy);
        Assert.Equal(777, host.Service<IActiveSessions>().Find(tab.SessionId)!.PositionTicks);
        var view = await GetAsync(host, admin, tab.SessionId);
        Assert.Equal(SessionState.Dormant, view.State);
        Assert.Equal(SessionView.BlockedByLimit, view.BlockedBy);
        await AssertCodeAsync(await DecideAsync(host, admin, media.ItemId, tab.SessionId), HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);

        // Ruhende Sessions fehlen in /activity.
        using var activity = await host.SendAsync(HttpMethod.Get, "/api/v1/activity", admin.AccessToken, Ct);
        var listed = (await activity.Content.ReadFromJsonAsync<List<ActivityView>>(PlaybackHarness.Json, Ct))!;
        Assert.Equal(played.SessionId, Assert.Single(listed).SessionId);

        // Stoppt das zweite Gerät, wird der Tab wieder aktiv.
        using (var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{played.SessionId}", phone.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        await AssertMediaPassesAsync(host, tab.StreamUrl);
        Assert.Equal(SessionState.Active, (await GetAsync(host, admin, tab.SessionId)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Switching_to_transcode_over_max_transcodes_keeps_the_old_mode(DatabaseKind kind)
    {
        // maxBitrate im Request → Transcode, sonst Direct Play (feste Regel statt des echten Deciders, H-4).
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, TestDoubles.UseDecision(input =>
            FixedDecider.For(input, input.Context.RequestedMaxBitrate is null ? PlaybackMode.DirectPlay : PlaybackMode.Transcode)));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: null, maxTranscodes: 1);
        var tv = await NewDeviceAsync(host, PlaybackHarness.AdminName);

        var transcoding = await DecideOkAsync(host, tv, media.ItemId, maxBitrate: 4_000_000);
        Assert.Equal(PlaybackMode.Transcode, transcoding.Mode);
        var direct = await DecideOkAsync(host, admin, media.ItemId);
        Assert.Equal(PlaybackMode.DirectPlay, direct.Mode);

        await AssertCodeAsync(await DecideAsync(host, admin, media.ItemId, direct.SessionId, maxBitrate: 4_000_000),
            HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);
        var view = await GetAsync(host, admin, direct.SessionId);
        Assert.Equal(PlaybackMode.DirectPlay, view.Mode);
        Assert.Equal(SessionState.Active, view.State);
        await AssertMediaPassesAsync(host, direct.StreamUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_users_starting_together_under_server_max_transcodes_one_get_exactly_one_429(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, TestDoubles.UseMode(PlaybackMode.Transcode),
            ("Playback:ServerMaxTranscodes", "1"));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var other = await AddAdminAsync(host, "second");

        var responses = await Task.WhenAll(DecideAsync(host, admin, media.ItemId), DecideAsync(host, other, media.ItemId));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var rejected = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK);
        await AssertCodeAsync(rejected, HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);
        foreach (var response in responses)
            response.Dispose();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Simultaneous_starts_on_four_devices_under_max_streams_one_let_exactly_one_win(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var devices = new[] { admin, await NewDeviceAsync(host, PlaybackHarness.AdminName), await NewDeviceAsync(host, PlaybackHarness.AdminName),
            await NewDeviceAsync(host, PlaybackHarness.AdminName) };

        var responses = await Task.WhenAll(devices.Select(d => DecideAsync(host, d, media.ItemId)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode));
        Assert.Single(host.Service<IActiveSessions>().Snapshot());
        foreach (var response in responses)
            response.Dispose();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_registry_counts_loaded_channel_sessions_by_their_role(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        var channelId = await AddChannelAsync(host, admin.UserId);

        // A preloaded row survives the restart and counts against no limit; a live row ends Timeout at the restart (D-14).
        var preloaded = await AddOpenChannelSessionAsync(host, admin, media, channelId, PlaybackSessionRole.Preloaded, PlaybackMode.DirectPlay);
        var live = await AddOpenChannelSessionAsync(host, admin, media, channelId, PlaybackSessionRole.Live, PlaybackMode.Live);
        await host.RestartAsync(Ct);
        Assert.Equal((SessionEndReason?)null, (await SessionRowAsync(host, preloaded)).EndReason);
        Assert.Equal(SessionEndReason.Timeout, (await SessionRowAsync(host, live)).EndReason);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var played = await DecideOkAsync(host, phone, media.ItemId);
        using (var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{played.SessionId}", phone.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, stop.StatusCode);

        // A stitch current session (Normal with a channel) survives the restart and counts.
        var stitched = await AddOpenChannelSessionAsync(host, admin, media, channelId, PlaybackSessionRole.Normal, PlaybackMode.DirectPlay);
        await host.RestartAsync(Ct);
        Assert.Equal((SessionEndReason?)null, (await SessionRowAsync(host, stitched)).EndReason);
        var tablet = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        await AssertCodeAsync(await DecideAsync(host, tablet, media.ItemId), HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);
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

    /// <summary>Inserted directly, so only the registry load after a restart knows it.</summary>
    private static async Task<Guid> AddOpenChannelSessionAsync(AuthHost host, AuthTokens device, PlaybackMedia media, Guid channelId,
        PlaybackSessionRole role, PlaybackMode mode)
    {
        var now = host.Clock.GetUtcNow();
        await using var db = await host.DbAsync(Ct);
        var session = new PlaybackSession
        {
            UserId = device.UserId, DeviceId = device.DeviceId, ItemId = media.ItemId, MediaVersionId = media.VersionId, Mode = mode,
            Role = role, ChannelId = channelId, StartedAt = now, LastStreamedAt = now,
        };
        db.PlaybackSessions.Add(session);
        await db.SaveChangesAsync(Ct);
        return session.Id;
    }

    private static async Task<PlaybackSession> SessionRowAsync(AuthHost host, Guid sessionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patching_max_streams_lowers_the_limit_for_open_sessions_at_once(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var viewer = await AddAdminAsync(host, "viewer");
        var phone = await NewDeviceAsync(host, "viewer");
        var tab = await DecideOkAsync(host, viewer, media.ItemId);
        var played = await DecideOkAsync(host, phone, media.ItemId);

        using (var patched = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{viewer.UserId}", admin.AccessToken, new { maxStreams = 1 }, Ct))
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal((1, (int?)null), host.Service<SessionRegistry>().LimitsOf(viewer.UserId));

        // Beide laufen weiter, solange sie aktiv sind; der ruhende Tab kommt über der neuen Grenze nicht zurück.
        host.Clock.Advance(TimeSpan.FromSeconds(100));
        await AssertMediaPassesAsync(host, played.StreamUrl);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        await AssertCodeAsync(await PlaybackHarness.GetAnonymousAsync(host, tab.StreamUrl, Ct), HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);
        await AssertMediaPassesAsync(host, played.StreamUrl);
    }
}
