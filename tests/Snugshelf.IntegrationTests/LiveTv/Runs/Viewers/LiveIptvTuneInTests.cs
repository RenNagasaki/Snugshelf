using System.Net;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Data;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// The IPTV tune-in (plan <c>m6-iptv</c> T1, work package decisions 1 and 6): always live HLS, serialized per device,
/// reuse of the device's live viewer, an abandoned run stops at once on zapping unless another viewer still counts, a
/// viewer in timeshift is not reused, and IPTV viewers are checked with the key's non-admin view. Both providers, runtime faked.
/// </summary>
public sealed class LiveIptvTuneInTests(PostgresFixture postgres)
{
    private const string Profile = "1080p";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_client_stitching_channel_tunes_in_as_live_hls(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => c.Playback = ChannelPlayback.ClientStitching);
        await rig.Play.AdvanceClockToAsync(rig.At(5));

        var live = await rig.TuneIptvOkAsync(rig.Play.Admin);
        using var playlist = await rig.GetAsync(live.Url);

        Assert.StartsWith($"api/v1/live/{rig.ChannelId}/", live.Url, StringComparison.Ordinal);
        Assert.EndsWith($"/{Profile}/live.m3u8", live.Url, StringComparison.Ordinal);
        Assert.Equal((Profile, rig.At(5)), (live.Profile, live.ServerTime));
        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal((rig.Play.Movies[0].ItemId, PlaybackMode.Live, PlaybackSessionRole.Live, (Guid?)rig.ChannelId, TimeSpan.FromSeconds(5).Ticks),
            (session.ItemId, session.Mode, session.Role, session.ChannelId, session.PositionTicks));
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        Assert.Equal([new RunCall("join", rig.ChannelId, Profile, live.ViewerId, false)], rig.Runs.Calls);
        Assert.True(rig.Host.Service<LiveSessions>().IsIptv(live.ViewerId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_device_and_channel_twice_reuses_the_viewer_with_one_open_session(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);

        var first = await rig.TuneIptvOkAsync(rig.Play.Admin);
        await rig.Play.AdvanceClockToAsync(rig.At(3));
        var second = await rig.TuneIptvOkAsync(rig.Play.Admin);
        using var playlist = await rig.GetAsync(second.Url);

        Assert.Equal(first.ViewerId, second.ViewerId);
        Assert.Equal(rig.At(3), second.ServerTime);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(rig.Play.Admin.DeviceId));
        Assert.Equal(first.ViewerId, open.ViewerId);
        Assert.Single(await rig.SessionsOfAsync(first.ViewerId));
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        Assert.Equal([first.ViewerId, first.ViewerId], rig.Runs.Of("join").Select(c => c.ViewerId!.Value));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_tune_ins_of_one_device_and_channel_give_the_same_viewer(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);

        var results = await Task.WhenAll(rig.TuneIptvOkAsync(rig.Play.Admin), rig.TuneIptvOkAsync(rig.Play.Admin));

        Assert.Equal(results[0].ViewerId, results[1].ViewerId);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(rig.Play.Admin.DeviceId));
        Assert.Equal(results[0].ViewerId, open.ViewerId);
        Assert.Single(await rig.SessionsOfAsync(results[0].ViewerId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_channel_replaces_the_session_and_stops_the_abandoned_run_at_once(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var other = await rig.AddChannelCopyAsync(902);

        var first = await rig.TuneIptvOkAsync(rig.Play.Admin);
        var second = await rig.TuneIptvOkAsync(rig.Play.Admin, other);

        Assert.NotEqual(first.ViewerId, second.ViewerId);
        Assert.Equal(SessionEndReason.Replaced, Assert.Single(await rig.SessionsOfAsync(first.ViewerId)).EndReason);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(rig.Play.Admin.DeviceId));
        Assert.Equal((second.ViewerId, (Guid?)other), (open.ViewerId!.Value, open.ChannelId));
        Assert.Equal(
            [new RunCall("join", rig.ChannelId, Profile, first.ViewerId, false), new RunCall("stop", rig.ChannelId, Profile, null, false),
                new RunCall("join", other, Profile, second.ViewerId, false)],
            rig.Runs.Calls);
        Assert.Equal([(other, Profile)], rig.Runs.Active);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_abandoned_run_another_devices_viewer_watches_keeps_running(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var other = await rig.AddChannelCopyAsync(902);
        var web = await rig.PlayLiveAsync(rig.Play.Second);

        var first = await rig.TuneIptvOkAsync(rig.Play.Admin);
        await rig.TuneIptvOkAsync(rig.Play.Admin, other);

        Assert.Empty(rig.Runs.Of("stop"));
        Assert.Equal(SessionEndReason.Replaced, Assert.Single(await rig.SessionsOfAsync(first.ViewerId)).EndReason);
        Assert.Null(Assert.Single(await rig.SessionsOfAsync(web.ViewerId)).EndedAt);
        Assert.Equal([(other, Profile), (rig.ChannelId, Profile)], rig.Runs.Active.OrderBy(a => a.ChannelId == rig.ChannelId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Zapping_over_three_channels_with_two_active_channels_succeeds(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("LiveTv:MaxActiveChannels", "2"));
        rig.Runs.MaxActive = 2;
        var b = await rig.AddChannelCopyAsync(902);
        var c = await rig.AddChannelCopyAsync(903);

        await rig.TuneIptvOkAsync(rig.Play.Admin);
        await rig.TuneIptvOkAsync(rig.Play.Admin, b);
        var last = await rig.TuneIptvAsync(rig.Play.Admin, c);

        Assert.True(last.Succeeded, $"{last.Status} {last.Code}");
        Assert.Equal([rig.ChannelId, b], rig.Runs.Of("stop").Select(s => s.ChannelId));
        Assert.Equal([(c, Profile)], rig.Runs.Active);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(rig.Play.Admin.DeviceId));
        Assert.Equal(last.Value!.ViewerId, open.ViewerId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_reuse_after_the_run_stopped_joins_it_again_and_a_refused_join_keeps_the_viewer(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var first = await rig.TuneIptvOkAsync(rig.Play.Admin);
        await rig.Runs.StopAsync(rig.ChannelId, Profile, Ct);

        var again = await rig.TuneIptvOkAsync(rig.Play.Admin);
        rig.Runs.JoinAnswer = LiveTvResult<ChannelRunInfo>.Fail(429, LiveTvErrors.Capacity, "No channel run can start.");
        var refused = await rig.TuneIptvAsync(rig.Play.Admin);

        Assert.Equal(first.ViewerId, again.ViewerId);
        Assert.Equal([(rig.ChannelId, Profile)], rig.Runs.Active);
        Assert.Equal([first.ViewerId, first.ViewerId, first.ViewerId], rig.Runs.Of("join").Select(c => c.ViewerId!.Value));
        Assert.Equal((429, LiveTvErrors.Capacity), (refused.Status, refused.Code));
        var session = Assert.Single(await rig.SessionsOfAsync(first.ViewerId));
        Assert.Null(session.EndedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_viewer_in_timeshift_is_not_reused(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(4));
        var first = await rig.TuneIptvOkAsync(rig.Play.Admin);
        await rig.Play.AdvanceClockToAsync(rig.At(8));
        using (var shifted = await rig.StartTimeshiftAsync(first, rig.At(2)))
            Assert.Equal(HttpStatusCode.OK, shifted.StatusCode);

        var second = await rig.TuneIptvOkAsync(rig.Play.Admin);

        Assert.NotEqual(first.ViewerId, second.ViewerId);
        Assert.Equal(SessionEndReason.Replaced, Assert.Single(await rig.SessionsOfAsync(first.ViewerId)).EndReason);
        Assert.Equal(second.ViewerId, Assert.Single(await rig.OpenSessionsOfDeviceAsync(rig.Play.Admin.DeviceId)).ViewerId);
        Assert.Empty(rig.Runs.Of("stop"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admins_iptv_viewer_gets_404_within_one_segment_above_the_admins_age_limit_while_the_webui_viewer_plays(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        // The owner always sees a channel, so the age rule applies only to a channel of another user.
        await rig.EditChannelAsync(c => c.OwnerUserId = rig.Play.Second.UserId);
        var webDevice =await PlaybackHarness.NewDeviceAsync(rig.Host, PlaybackHarness.AdminName, Ct);
        var iptv = await rig.TuneIptvOkAsync(rig.Play.Admin);
        var web = await rig.PlayLiveAsync(webDevice);
        using (var before = await rig.GetAsync(LiveViewerRig.Segment(iptv, 0)))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        await rig.EditChannelAsync(c => (c.AgeRating, c.HasUnrated, c.RatingStale) = (16, false, false));
        await rig.PatchUserAsync(rig.Play.Admin.UserId, new { maxAge = 12 });
        await rig.Play.AdvanceClockToAsync(rig.At(6));
        using var iptvSegment = await rig.GetAsync(LiveViewerRig.Segment(iptv, 1));
        using var iptvPlaylist = await rig.GetAsync(iptv.Url);
        using var webSegment = await rig.GetAsync(LiveViewerRig.Segment(web, 1));

        foreach (var response in new[] { iptvSegment, iptvPlaylist })
            Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Equal(HttpStatusCode.OK, webSegment.StatusCode);
    }
}
