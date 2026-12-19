using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// The live HLS play handler (work package Scope 9): profile choice, 503 without a program, an item-less current program
/// plays the next program with an item, the stream limit, a refused run leaves no open session, the remote bitrate rule
/// and the 404 of a channel above the viewer's rating. Both providers, runtime faked.
/// </summary>
public sealed class LivePlayHandlerTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string RemoteIp = "203.0.113.7";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_profile_is_the_requested_one_then_the_channels_then_the_first_configured(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);

        var requested = await rig.PlayLiveAsync(profile: "720p");
        var unknownRequested = await rig.PlayLiveAsync(profile: "4k");
        await rig.EditChannelAsync(c => c.ProfileKey = "720p");
        var channel = await rig.PlayLiveAsync();
        await rig.EditChannelAsync(c => c.ProfileKey = "gone");
        var first = await rig.PlayLiveAsync();

        Assert.Equal(["720p", "1080p", "720p", "1080p"], [requested.Profile, unknownRequested.Profile, channel.Profile, first.Profile]);
        Assert.EndsWith("/720p/live.m3u8", requested.Url, StringComparison.Ordinal);
        Assert.Equal(["720p", "1080p", "720p", "1080p"], rig.Runs.Of("join").Select(c => c.Profile));
        using var own = await rig.GetAsync(first.Url);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_program_play_answers_503_schedule_pending_and_opens_no_session(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await using (var db = await rig.Host.DbAsync(Ct))
            await db.ChannelPrograms.Where(p => p.ChannelId == rig.ChannelId).ExecuteDeleteAsync(Ct);

        using var response = await rig.PlayResponseAsync();

        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        Assert.Empty(rig.Runs.Calls);
        await using var check = await rig.Host.DbAsync(Ct);
        Assert.False(await check.PlaybackSessions.AnyAsync(s => s.ChannelId == rig.ChannelId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_item_less_current_program_opens_the_session_of_the_next_program_with_an_item_and_the_url_plays(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditProgramAsync(rig.At(0), p => (p.ItemId, p.MediaVersionId) = (null, null));
        await rig.EditProgramAsync(rig.At(20), p => (p.ItemId, p.MediaVersionId) = (null, null));
        await rig.Play.AdvanceClockToAsync(rig.At(7));

        var live = await rig.PlayLiveAsync();
        using var playlist = await rig.GetAsync(live.Url);

        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal((rig.Play.Movies[1].ItemId, rig.Play.Movies[1].VersionId, 0L), (session.ItemId, session.MediaVersionId, session.PositionTicks));
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Over_max_streams_play_is_429_and_a_refused_run_leaves_no_open_session(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxStreams = 1 });
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, "second", Ct);
        var other = await PlaybackHarness.DecideAsync(rig.Host, otherDevice, rig.Play.Movies[0].ItemId, Ct);

        using var limited = await rig.PlayResponseAsync(rig.Play.Second);
        await PlaybackHarness.StopAsync(rig.Host, otherDevice, other.SessionId, Ct);
        rig.Runs.JoinAnswer = LiveTvResult<ChannelRunInfo>.Fail(429, LiveTvErrors.Capacity, "No run can start.");
        using var capacity = await rig.PlayResponseAsync(rig.Play.Second);

        Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), (limited.StatusCode, await LiveViewerRig.CodeAsync(limited)));
        Assert.Equal((HttpStatusCode.TooManyRequests, LiveTvErrors.Capacity), (capacity.StatusCode, await LiveViewerRig.CodeAsync(capacity)));
        var join = Assert.Single(rig.Runs.Of("join"));
        var rows = await rig.SessionsOfAsync(join.ViewerId!.Value);
        Assert.Equal(SessionEndReason.Stopped, Assert.Single(rows).EndReason);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.False(await db.PlaybackSessions.AnyAsync(s => s.UserId == rig.Play.Second.UserId && s.EndedAt == null, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_remote_viewer_below_the_primary_profile_gets_the_low_profile_and_below_both_409(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => c.LowProfileKey = "720p");
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxRemoteBitrate = 5_000_000 });

        var local = await rig.PlayLiveAsync(rig.Play.Second);
        var remote = await rig.PlayLiveAsync(rig.Play.Second, clientIp: RemoteIp);
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxRemoteBitrate = 3_000_000 });
        using var below = await rig.PlayResponseAsync(rig.Play.Second, clientIp: RemoteIp);

        Assert.Equal(("1080p", "720p"), (local.Profile, remote.Profile));
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.BitrateLimit), (below.StatusCode, await LiveViewerRig.CodeAsync(below)));
        Assert.Equal(2, rig.Runs.Of("join").Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_viewer_below_the_channel_rating_gets_the_404_of_an_unknown_channel(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => (c.AgeRating, c.HasUnrated, c.RatingStale) = (16, false, false));
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxAge = 12 });

        using var hidden = await rig.PlayResponseAsync(rig.Play.Second);
        using var unknown = await rig.Host.SendJsonAsync(HttpMethod.Post, $"/api/v1/channels/{Guid.CreateVersion7()}/play",
            rig.Play.Second.AccessToken, new { mode = "liveHls" }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(await BodyAsync(unknown), await BodyAsync(hidden));
        Assert.Empty(rig.Runs.Calls);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal(LiveTvErrors.ChannelNotFound, node[ProblemCodes.Extension]!.GetValue<string>());
        node.Remove("traceId");
        return node.ToJsonString();
    }
}
