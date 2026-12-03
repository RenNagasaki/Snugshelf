using System.Net;
using System.Net.Http.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// The signed-in viewer routes (work package Scope 7 and 8, plan D-7): timeshift in the current program and in the last
/// content program behind a filler, its range and limits, a failing timeshift start, back to live with the joining mark,
/// leave, foreign viewers, and the stream routes after the viewer lost access by rating. Both providers, runtime faked.
/// </summary>
public sealed class LiveViewerRouteTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<LiveTimeshiftView> ShiftOkAsync(LiveViewerRig rig, LivePlay live, DateTimeOffset at)
    {
        using var response = await rig.StartTimeshiftAsync(live, at);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<LiveTimeshiftView>(PlaybackHarness.Json, Ct))!;
    }

    private static async Task<PlaybackMode> ModeAsync(LiveViewerRig rig, Guid viewerId) =>
        (await rig.SessionsOfAsync(viewerId)).Single(s => s.EndedAt is null).Mode;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timeshift_in_the_current_program_sets_transcode_starts_the_stream_and_leaves_the_run(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(12));

        var shift = await ShiftOkAsync(rig, live, rig.At(8));
        using var playlist = await rig.GetAsync(shift.Url);

        var rev = FakeLiveStreams.ShiftRevision(live.ViewerId, rig.At(8));
        Assert.Equal((rev, rig.At(8)), (shift.Rev, shift.StartsAt));
        Assert.Equal(LivePaths.ShiftPlaylist(rig.ChannelId, LiveViewerRig.TokenOf(live.Url), rev), shift.Url);
        Assert.Equal(PlaybackMode.Transcode, await ModeAsync(rig, live.ViewerId));
        Assert.Single((await rig.SessionsOfAsync(live.ViewerId)));
        Assert.Equal([(rig.ChannelId, live.ViewerId, rig.At(8))], rig.Streams.ShiftStarts);
        Assert.Equal(new RunCall("leave", rig.ChannelId, "1080p", live.ViewerId, false), Assert.Single(rig.Runs.Of("leave")));
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        Assert.Equal(new LiveStreamKey(rig.ChannelId, live.ViewerId, null, rev), rig.Streams.Playlists[^1]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timeshift_into_the_last_content_program_behind_a_filler_opens_a_session_for_it(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("LiveTv:SegmentSeconds", "2"));
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        using (var clip = await rig.GetAsync(LiveViewerRig.Segment(live, 10)))
            Assert.Equal(HttpStatusCode.OK, clip.StatusCode);
        using (var movie = await rig.GetAsync(LiveViewerRig.Segment(live, 12)))
            Assert.Equal(HttpStatusCode.OK, movie.StatusCode);
        await rig.Play.AdvanceClockToAsync(rig.At(30));

        var shift = await ShiftOkAsync(rig, live, rig.At(15));

        var rows = await rig.SessionsOfAsync(live.ViewerId);
        Assert.Equal([rig.Play.Movies[0].ItemId, rig.Play.Clip.ItemId, rig.Play.Movies[1].ItemId, rig.Play.Movies[0].ItemId], rows.Select(r => r.ItemId));
        Assert.Equal([SessionEndReason.Advanced, SessionEndReason.Advanced, SessionEndReason.Replaced, null], rows.Select(r => r.EndReason));
        var shifted = rows[3];
        Assert.Equal((PlaybackMode.Transcode, PlaybackSessionRole.Live, rig.ChannelId, TimeSpan.FromSeconds(15).Ticks),
            (shifted.Mode, shifted.Role, shifted.ChannelId, shifted.PositionTicks));
        Assert.Equal(rig.At(15), shift.StartsAt);
        Assert.Single(rig.Runs.Of("leave"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timeshift_before_the_last_content_program_or_in_the_future_is_404_and_starts_nothing(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(30));
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(31));

        using var older = await rig.StartTimeshiftAsync(live, rig.At(15));
        using var future = await rig.StartTimeshiftAsync(live, rig.At(32));

        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.NotFound), (older.StatusCode, await LiveViewerRig.CodeAsync(older)));
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.NotFound), (future.StatusCode, await LiveViewerRig.CodeAsync(future)));
        Assert.Equal(PlaybackMode.Live, await ModeAsync(rig, live.ViewerId));
        Assert.Empty(rig.Streams.ShiftStarts);
        Assert.Empty(rig.Runs.Of("leave"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Over_the_server_transcode_limit_a_timeshift_is_429_and_the_viewer_stays_live_in_the_run(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("Playback:ServerMaxTranscodes", "1"));
        var live = await rig.PlayLiveAsync();
        Assert.True(rig.Host.Service<ISessionTransitions>().TryAcquireRunSlot("live:other:1080p"));
        await rig.Play.AdvanceClockToAsync(rig.At(4));

        using var response = await rig.StartTimeshiftAsync(live, rig.At(2));

        Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(PlaybackMode.Live, await ModeAsync(rig, live.ViewerId));
        Assert.Empty(rig.Streams.ShiftStarts);
        Assert.Empty(rig.Runs.Of("leave"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_timeshift_start_leaves_the_mode_live_and_the_viewer_in_the_run(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(4));
        rig.Streams.ShiftAnswer = LiveTvResult<LiveShiftStarted>.Fail(503, LiveStreamCodes.Unavailable, "No transcode.");

        using var response = await rig.StartTimeshiftAsync(live, rig.At(2));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveStreamCodes.Unavailable), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(PlaybackMode.Live, await ModeAsync(rig, live.ViewerId));
        Assert.Single(rig.Streams.ShiftStarts);
        Assert.Empty(rig.Runs.Of("leave"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Over_the_users_own_transcode_limit_a_timeshift_is_429_and_the_viewer_stays_live_in_the_run(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.PatchUserAsync(rig.Play.Admin.UserId, new { maxTranscodes = 1 });
        var first = await rig.PlayLiveAsync();
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, PlaybackHarness.AdminName, Ct);
        var second = await rig.PlayLiveAsync(otherDevice);
        await rig.Play.AdvanceClockToAsync(rig.At(4));
        await ShiftOkAsync(rig, first, rig.At(2));

        using var response = await rig.StartTimeshiftAsync(second, rig.At(3), otherDevice);

        Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(PlaybackMode.Live, await ModeAsync(rig, second.ViewerId));
        Assert.Equal(PlaybackMode.Transcode, await ModeAsync(rig, first.ViewerId));
        Assert.Equal([first.ViewerId], rig.Streams.ShiftStarts.Select(s => s.ViewerId));
        Assert.Equal([first.ViewerId], rig.Runs.Of("leave").Select(c => c.ViewerId!.Value));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_timeshift_start_into_the_last_content_program_restores_a_live_session_at_the_current_program(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("LiveTv:SegmentSeconds", "2"));
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        using (var clip = await rig.GetAsync(LiveViewerRig.Segment(live, 10)))
            Assert.Equal(HttpStatusCode.OK, clip.StatusCode);
        using (var movie = await rig.GetAsync(LiveViewerRig.Segment(live, 12)))
            Assert.Equal(HttpStatusCode.OK, movie.StatusCode);
        await rig.Play.AdvanceClockToAsync(rig.At(30));
        rig.Streams.ShiftAnswer = LiveTvResult<LiveShiftStarted>.Fail(503, LiveStreamCodes.Unavailable, "No transcode.");

        using var response = await rig.StartTimeshiftAsync(live, rig.At(15));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveStreamCodes.Unavailable), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        var rows = await rig.SessionsOfAsync(live.ViewerId);
        Assert.Equal([rig.Play.Movies[0].ItemId, rig.Play.Clip.ItemId, rig.Play.Movies[1].ItemId, rig.Play.Movies[0].ItemId, rig.Play.Movies[1].ItemId],
            rows.Select(r => r.ItemId));
        Assert.Equal([SessionEndReason.Advanced, SessionEndReason.Advanced, SessionEndReason.Replaced, SessionEndReason.Replaced, null],
            rows.Select(r => r.EndReason));
        var restored = rows[4];
        Assert.Equal((PlaybackMode.Live, PlaybackSessionRole.Live, rig.ChannelId, TimeSpan.FromSeconds(7).Ticks),
            (restored.Mode, restored.Role, restored.ChannelId, restored.PositionTicks));
        Assert.Empty(rig.Runs.Of("leave"));
        Assert.Equal(2, rig.Runs.Of("join").Count(c => c.ViewerId == live.ViewerId));

        using (var next = await rig.GetAsync(LiveViewerRig.Segment(live, 27)))
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(rig.Play.Clip.ItemId, (await rig.SessionsOfAsync(live.ViewerId))[^1].ItemId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Back_to_live_joins_as_joining_stops_the_timeshift_and_sets_live_and_a_refused_join_keeps_the_timeshift(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(4));
        await ShiftOkAsync(rig, live, rig.At(2));

        rig.Runs.JoinAnswer = LiveTvResult<ChannelRunInfo>.Fail(429, LiveTvErrors.Capacity, "No run can start.");
        using var refused = await rig.StopTimeshiftAsync(live);
        var modeAfterRefused = await ModeAsync(rig, live.ViewerId);
        var stopsAfterRefused = rig.Streams.ShiftStops.Count;
        rig.Runs.JoinAnswer = null;
        using var back = await rig.StopTimeshiftAsync(live);

        Assert.Equal((HttpStatusCode.TooManyRequests, LiveTvErrors.Capacity), (refused.StatusCode, await LiveViewerRig.CodeAsync(refused)));
        Assert.Equal(PlaybackMode.Transcode, modeAfterRefused);
        Assert.Equal(0, stopsAfterRefused);
        Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);
        Assert.Equal(PlaybackMode.Live, await ModeAsync(rig, live.ViewerId));
        Assert.Equal([live.ViewerId], rig.Streams.ShiftStops);
        var joins = rig.Runs.Of("join");
        Assert.Equal([false, true, true], joins.Select(j => j.ViewerJoining));
        Assert.False(rig.Host.Service<LiveSessions>().IsJoining(live.ViewerId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Leave_ends_the_session_stopped_and_foreign_or_unknown_viewers_are_404(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(4));
        var unknown = live with { ViewerId = Guid.CreateVersion7() };

        using var foreignShift = await rig.StartTimeshiftAsync(live, rig.At(2), rig.Play.Second);
        using var foreignStop = await rig.StopTimeshiftAsync(live, rig.Play.Second);
        using var foreignLeave = await rig.LeaveAsync(live, rig.Play.Second);
        using var unknownLeave = await rig.LeaveAsync(unknown);
        using var unknownShift = await rig.StartTimeshiftAsync(unknown, rig.At(2));
        using var left = await rig.LeaveAsync(live);

        foreach (var response in new[] { foreignShift, foreignStop, foreignLeave, unknownLeave, unknownShift })
            Assert.Equal((HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        Assert.Equal(SessionEndReason.Stopped, Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).EndReason);
        Assert.Equal(new RunCall("leave", rig.ChannelId, "1080p", live.ViewerId, false), Assert.Single(rig.Runs.Of("leave")));
        Assert.Empty(rig.Streams.ShiftStarts);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_viewer_below_the_channel_rating_gets_404_from_every_stream_route_within_one_segment_and_an_admin_keeps_access(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => (c.AgeRating, c.HasUnrated, c.RatingStale) = (16, false, false));
        var viewer = await rig.PlayLiveAsync(rig.Play.Second);
        var admin = await rig.PlayLiveAsync();
        using (var before = await rig.GetAsync(viewer.Url))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxAge = 12 });
        await rig.PatchUserAsync(rig.Play.Admin.UserId, new { maxAge = 12 });
        await rig.Play.AdvanceClockToAsync(rig.At(6));
        using var playlist = await rig.GetAsync(viewer.Url);
        using var init = await rig.GetAsync(LiveViewerRig.Init(viewer));
        using var segment = await rig.GetAsync(LiveViewerRig.Segment(viewer, 1));
        using var adminPlaylist = await rig.GetAsync(admin.Url);

        foreach (var response in new[] { playlist, init, segment })
            Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(HttpStatusCode.OK, adminPlaylist.StatusCode);
    }
}
