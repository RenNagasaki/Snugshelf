using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// One run for many viewers (work package Scope 3, plan D-9, D-13): two viewers share one FFmpeg and get byte-identical
/// segments, the run stops <c>IdleSeconds</c> after the last counting viewer (left, or inactive although its session is
/// open), a join in between keeps it, and the run counts against <c>MaxActiveChannels</c> and <c>ServerMaxTranscodes</c>
/// until it stopped. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class ChannelRunSharingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_viewers_share_one_run_with_identical_segments_and_it_stops_60_s_after_both_left(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var admin = await rig.PlayLiveAsync();
        var adminPlaylist = await rig.PlaylistUntilAsync(admin.Url, p => p.Segments[^1].Sequence == 3);
        var startedBefore = rig.Inspect().StartedProcessIds;
        var second = await rig.PlayLiveAsync(rig.Play.Second);
        var secondPlaylist = await rig.PlaylistAsync(second.Url);

        Assert.Equal(startedBefore, rig.Inspect().StartedProcessIds);
        var run = Assert.Single(rig.Inspect().Runs);
        Assert.Equal([admin.ViewerId, second.ViewerId], run.CountingViewers.Order());
        Assert.True(run.PeakProcesses <= 2);
        Assert.Equal(adminPlaylist.Segments.Select(s => s.Sequence), secondPlaylist.Segments.Select(s => s.Sequence));
        foreach (var segment in secondPlaylist.Segments)
            Assert.Equal(await rig.BytesAsync(LiveRunRig.Sibling(admin.Url, $"seg/{segment.Sequence}.m4s")),
                await rig.BytesAsync(LiveRunRig.Sibling(second.Url, $"seg/{segment.Sequence}.m4s")));

        await LeaveAsync(rig, admin);
        await LeaveAsync(rig, second, rig.Play.Second);
        var folder = run.Folder;
        await rig.MoveToAsync(rig.At(64));
        Assert.Single(rig.Inspect().Runs);
        await rig.MoveToAsync(rig.At(65));

        Assert.Empty(rig.Inspect().Runs);
        await LiveRunRig.AssertExitedAsync(rig.Inspect().StartedProcessIds);
        // The hosted sweeper may be the one stopping it: the folder and the slot go right after the processes ended.
        await LiveRunRig.WaitForAsync(() => Task.FromResult(!Directory.Exists(folder) && rig.Host.Service<SessionRegistry>().HeldRunSlots.Count == 0),
            "the folder removal and the slot release", 10);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_inactive_viewer_stops_counting_and_the_run_stops_IdleSeconds_later_although_its_session_is_open(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistAsync(live.Url);

        await rig.MoveToAsync(rig.At(65));
        Assert.Empty(rig.Run().CountingViewers);
        await rig.MoveToAsync(rig.At(124));
        Assert.Single(rig.Inspect().Runs);
        await rig.MoveToAsync(rig.At(125));

        Assert.Empty(rig.Inspect().Runs);
        var sessions = await SessionsAsync(rig, live.ViewerId);
        Assert.Null(Assert.Single(sessions).EndedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_join_30_s_after_the_last_leave_keeps_the_run_until_60_s_after_that_viewer_left(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var first = await rig.PlayLiveAsync();
        await rig.PlaylistAsync(first.Url);
        await LeaveAsync(rig, first);

        await rig.MoveToAsync(rig.At(35));
        var second = await rig.PlayLiveAsync(rig.Play.Second);
        await rig.PlaylistAsync(second.Url);
        await rig.MoveToAsync(rig.At(66));
        Assert.Equal([second.ViewerId], rig.Run().CountingViewers);
        await LeaveAsync(rig, second, rig.Play.Second);
        await rig.MoveToAsync(rig.At(125));
        Assert.Single(rig.Inspect().Runs);
        await rig.MoveToAsync(rig.At(126));

        Assert.Empty(rig.Inspect().Runs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task MaxActiveChannels_refuses_a_second_profile_without_leaving_a_session(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, settings: ("LiveTv:MaxActiveChannels", "1"));
        await rig.MoveToAsync(rig.At(5));
        await rig.PlayLiveAsync();

        using var refused = await rig.PlayResponseAsync(rig.Play.Second, LiveRunRig.Low);

        Assert.Equal((HttpStatusCode.TooManyRequests, LiveTvErrors.Capacity), (refused.StatusCode, await LiveViewerRig.CodeAsync(refused)));
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.False(await db.PlaybackSessions.AnyAsync(s => s.UserId == rig.Play.Second.UserId && s.EndedAt == null, Ct));
        Assert.Single(rig.Inspect().Runs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_holds_a_server_transcode_slot_until_it_stopped(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, services: TestDoubles.UseMode(PlaybackMode.Transcode),
            settings: ("Playback:ServerMaxTranscodes", "1"));
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        var transcode = new { itemId = rig.Play.Movies[1].ItemId, deviceProfile = Profiles.Mkv };

        using (var refused = await PlaybackHarness.SendDecideAsync(rig.Host, rig.Play.Second, transcode, Ct))
            Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), (refused.StatusCode, await LiveViewerRig.CodeAsync(refused)));
        await LeaveAsync(rig, live);
        await rig.MoveToAsync(rig.At(65));
        Assert.Empty(rig.Inspect().Runs);
        await LiveRunRig.WaitForAsync(() => Task.FromResult(rig.Host.Service<SessionRegistry>().HeldRunSlots.Count == 0),
            "the stopping run to release its slot", 10);

        using var passed = await PlaybackHarness.SendDecideAsync(rig.Host, rig.Play.Second, transcode, Ct);
        Assert.True(passed.StatusCode == HttpStatusCode.OK, await passed.Content.ReadAsStringAsync(Ct));
    }

    private static async Task LeaveAsync(LiveRunRig rig, LivePlay live, Server.Auth.AuthTokens? tokens = null)
    {
        using var left = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/v1/live/{rig.ChannelId}/viewers/{live.ViewerId}",
            (tokens ?? rig.Play.Admin).AccessToken, Ct);
        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
    }

    private static async Task<List<Core.Entities.PlaybackSession>> SessionsAsync(LiveRunRig rig, Guid viewerId)
    {
        await using var db = await rig.Host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.ViewerId == viewerId).ToListAsync(Ct);
    }
}
