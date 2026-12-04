using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// <c>GET /iptv/channels/{id}/stream.m3u8</c> (work package m6-iptv, decisions 1, 6 and 8): the tune-in through the route
/// with a query key, 302 to the absolute live playlist URL, viewer reuse and zapping per key device, the live HLS error
/// codes, HEAD refused, and the IPTV viewer lifecycle (key deleted, user disabled, access lost, restart, stream limit).
/// Both providers, live runtime faked (<see cref="LiveViewerRig"/>).
/// </summary>
public sealed class IptvStreamTests(PostgresFixture postgres)
{
    private const string Profile = "1080p";
    private const string RemoteIp = "203.0.113.7";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_client_stitching_channel_answers_302_to_its_live_playlist_and_the_same_key_reuses_the_viewer(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => c.Playback = ChannelPlayback.ClientStitching);
        var key = await rig.KeyAsync(rig.Play.Second);
        await rig.Play.AdvanceClockToAsync(rig.At(5));

        var first = await rig.TuneOkAsync(key.Key);
        await rig.Play.AdvanceClockToAsync(rig.At(7));
        var second = await rig.TuneOkAsync(key.Key);
        using var playlist = await rig.GetAsync(second.Relative);

        Assert.Equal("http", first.Location.Scheme);
        Assert.Equal("localhost", first.Location.Authority);
        Assert.Matches($"^api/v1/live/{rig.ChannelId}/[^/]+/{Profile}/live\\.m3u8$", first.Relative);
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
        Assert.Equal((PlaybackMode.Live, PlaybackSessionRole.Live, (Guid?)rig.ChannelId), (open.Mode, open.Role, open.ChannelId));
        Assert.Single(await rig.SessionsOfAsync(open.ViewerId!.Value));
        Assert.Equal([open.ViewerId.Value, open.ViewerId.Value], rig.Runs.Of("join").Select(c => c.ViewerId!.Value));
        Assert.True(rig.Host.Service<LiveSessions>().IsIptv(open.ViewerId.Value));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_requests_of_one_key_for_one_channel_give_the_same_viewer(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);

        var tunes = await Task.WhenAll(rig.TuneOkAsync(key.Key), rig.TuneOkAsync(key.Key));

        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
        Assert.Single(await rig.SessionsOfAsync(open.ViewerId!.Value));
        Assert.Equal(LiveViewerRig.TokenOf(tunes[0].Relative), LiveViewerRig.TokenOf(tunes[1].Relative));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Zapping_replaces_the_session_stops_the_abandoned_run_and_succeeds_over_three_channels_with_two_active(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("LiveTv:MaxActiveChannels", "2"));
        rig.Runs.MaxActive = 2;
        var b = await rig.AddChannelCopyAsync(902);
        var c = await rig.AddChannelCopyAsync(903);
        var key = await rig.KeyAsync(rig.Play.Second);

        await rig.TuneOkAsync(key.Key);
        var firstSession = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
        await rig.TuneOkAsync(key.Key, b);
        var last = await rig.TuneOkAsync(key.Key, c);

        Assert.Equal(SessionEndReason.Replaced, Assert.Single(await rig.SessionsOfAsync(firstSession.ViewerId!.Value)).EndReason);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
        Assert.Equal((Guid?)c, open.ChannelId);
        Assert.NotEqual(firstSession.ViewerId, open.ViewerId);
        Assert.StartsWith($"api/v1/live/{c}/", last.Relative, StringComparison.Ordinal);
        Assert.Equal([rig.ChannelId, b], rig.Runs.Of("stop").Select(s => s.ChannelId));
        Assert.Equal([(c, Profile)], rig.Runs.Active);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_key_of_the_same_user_gets_its_own_session(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var living = await rig.KeyAsync(rig.Play.Second, "Living room");
        var bedroom = await rig.KeyAsync(rig.Play.Second, "Bedroom");

        await rig.TuneOkAsync(living.Key);
        await rig.TuneOkAsync(bedroom.Key);

        var first = Assert.Single(await rig.OpenSessionsOfDeviceAsync(living.DeviceId));
        var second = Assert.Single(await rig.OpenSessionsOfDeviceAsync(bedroom.DeviceId));
        Assert.NotEqual(first.ViewerId, second.ViewerId);
        Assert.Empty(rig.Runs.Of("stop"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failures_answer_the_live_hls_codes_and_head_is_not_allowed(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);
        var hidden = await rig.AddChannelCopyAsync(902);
        await using (var db = await rig.Host.DbAsync(Ct))
            await db.Channels.Where(ch => ch.Id == hidden).ExecuteUpdateAsync(ch => ch.SetProperty(x => x.Visibility, ChannelVisibility.Private), Ct);
        var empty = await rig.AddChannelCopyAsync(903);
        await using (var db = await rig.Host.DbAsync(Ct))
            await db.ChannelPrograms.Where(p => p.ChannelId == empty).ExecuteDeleteAsync(Ct);

        using var head = await rig.TuneResponseAsync(key.Key, method: HttpMethod.Head);
        var callsAfterHead = rig.Runs.Calls.Count;
        var unknown = await rig.TuneProblemAsync(key.Key, Guid.CreateVersion7());
        var notVisible = await rig.TuneProblemAsync(key.Key, hidden);
        var pending = await rig.TuneProblemAsync(key.Key, empty);
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxRemoteBitrate = 3_000_000 });
        var bitrate = await rig.TuneProblemAsync(key.Key, clientIp: RemoteIp);
        rig.Runs.JoinAnswer = LiveTvResult<ChannelRunInfo>.Fail(429, LiveTvErrors.Capacity, "No channel run can start.");
        var capacity = await rig.TuneProblemAsync(key.Key);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, head.StatusCode);
        Assert.Equal(["GET"], head.Content.Headers.Allow);
        Assert.Equal(0, callsAfterHead);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), unknown);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), notVisible);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending), pending);
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.BitrateLimit), bitrate);
        Assert.Equal((HttpStatusCode.TooManyRequests, LiveTvErrors.Capacity), capacity);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Max_streams_one_with_a_webui_session_on_another_device_is_429(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxStreams = 1 });
        await rig.PlayLiveAsync(rig.Play.Second);

        Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), await rig.TuneProblemAsync(key.Key));
        Assert.Empty(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_key_ends_the_stream_and_refuses_the_next_tune_in(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);
        var tune = await rig.TuneOkAsync(key.Key);
        Assert.Equal((HttpStatusCode.OK, (string?)null), await rig.ProblemAsync(tune.Segment(0)));

        using (var deleted = await rig.Host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", rig.Play.Second.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), await rig.ProblemAsync(tune.Segment(1)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), await rig.TuneProblemAsync(key.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_user_ends_the_stream_and_refuses_the_next_tune_in(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);
        var tune = await rig.TuneOkAsync(key.Key);
        Assert.Equal((HttpStatusCode.OK, (string?)null), await rig.ProblemAsync(tune.Segment(0)));

        using (var disabled = await rig.Host.SendAsync(HttpMethod.Post, $"/api/v1/users/{rig.Play.Second.UserId}/disable", rig.Play.Admin.AccessToken, Ct))
            Assert.True(disabled.IsSuccessStatusCode, await disabled.Content.ReadAsStringAsync(Ct));

        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), await rig.ProblemAsync(tune.Segment(1)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), await rig.TuneProblemAsync(key.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Lost_channel_access_answers_404_within_one_segment_also_for_an_admins_key_above_its_age_limit(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var other = await rig.AddChannelCopyAsync(902);
        // The owner always sees a channel, so the age rule applies only to a channel of another user.
        await rig.EditChannelAsync(c => c.OwnerUserId = rig.Play.Second.UserId);
        var userKey = await rig.KeyAsync(rig.Play.Second);
        var adminKey = await rig.KeyAsync(rig.Play.Admin);
        var adminTune = await rig.TuneOkAsync(adminKey.Key);
        var userTune = await rig.TuneOkAsync(userKey.Key, other);
        Assert.Equal((HttpStatusCode.OK, (string?)null), await rig.ProblemAsync(adminTune.Segment(0)));
        Assert.Equal((HttpStatusCode.OK, (string?)null), await rig.ProblemAsync(userTune.Segment(0)));

        await rig.EditChannelAsync(c => (c.AgeRating, c.HasUnrated, c.RatingStale) = (16, false, false));
        await rig.PatchUserAsync(rig.Play.Admin.UserId, new { maxAge = 12 });
        await using (var db = await rig.Host.DbAsync(Ct))
            await db.Channels.Where(ch => ch.Id == other).ExecuteUpdateAsync(ch => ch.SetProperty(x => x.Visibility, ChannelVisibility.Private), Ct);
        await rig.Play.AdvanceClockToAsync(rig.At(6));

        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), await rig.ProblemAsync(adminTune.Segment(1)));
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), await rig.ProblemAsync(userTune.Segment(1)));
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), await rig.TuneProblemAsync(adminKey.Key));
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), await rig.TuneProblemAsync(userKey.Key, other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_a_restart_the_old_viewer_is_gone_and_a_new_tune_in_works(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var key = await rig.KeyAsync(rig.Play.Second);
        var before = await rig.TuneOkAsync(key.Key);
        var oldSession = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));

        await rig.Host.RestartAsync(Ct);
        var old = await rig.ProblemAsync(before.Segment(0));
        var after = await rig.TuneOkAsync(key.Key);
        using var playlist = await rig.GetAsync(after.Relative);

        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), old);
        Assert.Equal(SessionEndReason.Timeout, Assert.Single(await rig.SessionsOfAsync(oldSession.ViewerId!.Value)).EndReason);
        var open = Assert.Single(await rig.OpenSessionsOfDeviceAsync(key.DeviceId));
        Assert.NotEqual(oldSession.ViewerId, open.ViewerId);
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
    }
}
