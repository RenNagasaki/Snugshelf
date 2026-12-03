using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// Live sessions of a viewer (work package Scope 5, plan D-5): play opens one <c>Live</c> session at the item position of
/// the server time, a segment whose first fragment lies in a later program advances the session there (skipped programs
/// and earlier segments change nothing), parallel boundary requests advance once, a second play on the device replaces the
/// first viewer, and the playlist rejoins a missing run but never a failed one. Both providers, runtime faked.
/// </summary>
public sealed class LiveSessionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Play_opens_one_live_session_at_the_item_position_of_the_server_time(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(5.25));

        var live = await rig.PlayLiveAsync();

        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal(PlaybackSessionRole.Live, session.Role);
        Assert.Equal(PlaybackMode.Live, session.Mode);
        Assert.Equal(rig.ChannelId, session.ChannelId);
        Assert.Equal(live.ViewerId, session.ViewerId);
        Assert.Equal(rig.Play.Movies[0].ItemId, session.ItemId);
        Assert.Equal(rig.Play.Movies[0].VersionId, session.MediaVersionId);
        Assert.Equal(TimeSpan.FromSeconds(5.25).Ticks, session.PositionTicks);
        Assert.Equal(rig.Play.Admin.DeviceId, session.DeviceId);
        Assert.Null(session.EndedAt);
        Assert.Equal(rig.At(5.25), live.ServerTime);
        Assert.StartsWith($"api/v1/live/{rig.ChannelId}/l1.{live.ViewerId:N}.", live.Url, StringComparison.Ordinal);
        Assert.EndsWith("/1080p/live.m3u8", live.Url, StringComparison.Ordinal);
        var join = Assert.Single(rig.Runs.Calls);
        Assert.Equal(new RunCall("join", rig.ChannelId, "1080p", live.ViewerId, false), join);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_segment_in_a_later_program_advances_there_skipping_the_short_clip_and_earlier_segments_never_move_back(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        rig.Streams.SegmentTimes[4] = rig.At(23);

        using var sameProgram = await rig.GetAsync(LiveViewerRig.Segment(live, 3));
        var afterSame = await rig.SessionsOfAsync(live.ViewerId);
        using var boundary = await rig.GetAsync(LiveViewerRig.Segment(live, 4));
        using var earlier = await rig.GetAsync(LiveViewerRig.Segment(live, 2));
        var rows = await rig.SessionsOfAsync(live.ViewerId);

        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
        var body = await boundary.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal(FakeLiveStreams.FragmentBytes.Concat(FakeLiveStreams.FragmentBytes), body);
        Assert.Equal((true, TimeSpan.FromSeconds(48)), (boundary.Headers.CacheControl!.Private, boundary.Headers.CacheControl.MaxAge));
        Assert.Equal(HttpStatusCode.OK, earlier.StatusCode);
        Assert.Single(afterSame);
        Assert.Equal(2, rows.Count);
        Assert.Equal((rig.Play.Movies[0].ItemId, SessionEndReason.Advanced), (rows[0].ItemId, rows[0].EndReason));
        var next = rows[1];
        Assert.Equal((rig.Play.Movies[1].ItemId, rig.Play.Movies[1].VersionId), (next.ItemId, next.MediaVersionId));
        Assert.Equal((PlaybackSessionRole.Live, PlaybackMode.Live, rig.ChannelId, live.ViewerId), (next.Role, next.Mode, next.ChannelId, next.ViewerId));
        Assert.Equal(rows[0].DeviceId, next.DeviceId);
        Assert.Equal(0, next.PositionTicks);
        Assert.Null(next.EndedAt);
        Assert.DoesNotContain(rows, r => r.ItemId == rig.Play.Clip.ItemId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_segment_requests_at_a_boundary_advance_once(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        rig.Streams.SegmentTimes[4] = rig.At(24.5);

        var responses = await Task.WhenAll(rig.GetAsync(LiveViewerRig.Segment(live, 4)), rig.GetAsync(LiveViewerRig.Segment(live, 4)));
        var rows = await rig.SessionsOfAsync(live.ViewerId);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, r => r.EndReason == SessionEndReason.Advanced);
        Assert.Equal((rig.Play.Movies[1].ItemId, TimeSpan.FromSeconds(1.5).Ticks), (rows[1].ItemId, rows[1].PositionTicks));
        foreach (var response in responses)
            response.Dispose();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_program_without_item_opens_no_session_and_the_viewer_keeps_its_session_until_the_next_item(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditProgramAsync(rig.At(23), p => (p.ItemId, p.MediaVersionId) = (null, null));
        var live = await rig.PlayLiveAsync();
        rig.Streams.SegmentTimes[4] = rig.At(24);
        rig.Streams.SegmentTimes[10] = rig.At(60);

        using (var padding = await rig.GetAsync(LiveViewerRig.Segment(live, 4)))
            Assert.Equal(HttpStatusCode.OK, padding.StatusCode);
        var duringPadding = await rig.SessionsOfAsync(live.ViewerId);
        using (var next = await rig.GetAsync(LiveViewerRig.Segment(live, 10)))
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var rows = await rig.SessionsOfAsync(live.ViewerId);

        Assert.Equal((rig.Play.Movies[0].ItemId, (DateTimeOffset?)null), (Assert.Single(duringPadding).ItemId, duringPadding[0].EndedAt));
        Assert.Equal([rig.Play.Movies[0].ItemId, rig.Play.Movies[2].ItemId], rows.Select(r => r.ItemId));
        Assert.Equal(SessionEndReason.Advanced, rows[0].EndReason);
        Assert.Equal(TimeSpan.FromSeconds(4).Ticks, rows[1].PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_play_on_the_same_device_ends_the_first_viewers_session_replaced(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);

        var first = await rig.PlayLiveAsync();
        var second = await rig.PlayLiveAsync();
        using var oldPlaylist = await rig.GetAsync(first.Url);

        Assert.NotEqual(first.ViewerId, second.ViewerId);
        Assert.Equal(SessionEndReason.Replaced, Assert.Single(await rig.SessionsOfAsync(first.ViewerId)).EndReason);
        Assert.Null(Assert.Single(await rig.SessionsOfAsync(second.ViewerId)).EndedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPlaylist.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_playlist_answers_503_for_a_failed_run_without_a_join_and_joins_a_missing_run_once(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();

        rig.Streams.State = LiveRunState.Failed;
        using var failed = await rig.GetAsync(live.Url);
        var joinsAfterFailed = rig.Runs.Of("join").Count;
        rig.Streams.State = LiveRunState.None;
        using var missing = await rig.GetAsync(live.Url);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "server.unavailable"), (failed.StatusCode, await LiveViewerRig.CodeAsync(failed)));
        Assert.NotNull(failed.Headers.RetryAfter);
        Assert.Equal(1, joinsAfterFailed);
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        Assert.Equal(2, rig.Runs.Of("join").Count);
        Assert.Equal(new RunCall("join", rig.ChannelId, "1080p", live.ViewerId, false), rig.Runs.Of("join")[1]);
    }
}
