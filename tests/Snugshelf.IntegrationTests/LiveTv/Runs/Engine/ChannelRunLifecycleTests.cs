using System.Net;
using System.Net.Http.Json;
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
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// Channel changes during a run (plan D-14): a deleted channel stops its run at once and its viewers end <c>Revoked</c>
/// (next playlist 401 <c>playback.session_ended</c>, channel 404); a narrowed audience ends only the viewer who lost the
/// channel; a rebuild keeps the running program and the next program follows the new rows. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class ChannelRunLifecycleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_the_channel_stops_the_run_at_once_and_revokes_its_viewer(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistAsync(live.Url);
        var pids = rig.Inspect().StartedProcessIds;

        using (var deleted = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/v1/channels/{rig.ChannelId}", rig.Play.Admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        await LiveRunRig.WaitForAsync(() => Task.FromResult(rig.Inspect().Runs.Count == 0), "the run to stop", 10);
        await LiveRunRig.AssertExitedAsync(pids);
        Assert.Equal(SessionEndReason.Revoked, (await SessionAsync(rig, live.ViewerId)).EndReason);
        await AssertEndedAsync(rig, live, rig.Play.Admin);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_narrowed_audience_ends_only_the_viewer_who_lost_the_channel(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var admin = await rig.PlayLiveAsync();
        var second = await rig.PlayLiveAsync(rig.Play.Second);
        await rig.PlaylistAsync(second.Url);

        var version = await ChannelVersionAsync(rig);
        using (var patched = await rig.Host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/channels/{rig.ChannelId}", rig.Play.Admin.AccessToken,
                   new { version, visibility = "selected", memberIds = new[] { rig.Play.Admin.UserId } }, Ct))
            Assert.True(patched.IsSuccessStatusCode, await patched.Content.ReadAsStringAsync(Ct));

        await LiveRunRig.WaitForAsync(async () => (await SessionAsync(rig, second.ViewerId)).EndedAt is not null, "the second viewer to end", 10);
        Assert.Equal(SessionEndReason.Revoked, (await SessionAsync(rig, second.ViewerId)).EndReason);
        Assert.Null((await SessionAsync(rig, admin.ViewerId)).EndedAt);
        await AssertEndedAsync(rig, second, rig.Play.Second);
        using var adminPlaylist = await rig.GetAsync(admin.Url);
        Assert.Equal(HttpStatusCode.OK, adminPlaylist.StatusCode);
        Assert.Equal([admin.ViewerId], rig.Run().CountingViewers);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rebuild_keeps_the_running_program_and_the_next_program_follows_the_new_rows(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(62));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistAsync(live.Url);
        var running = (await rig.Play.ProgramAtAsync(rig.At(62)))!;
        var oldNext = (await rig.Play.ProgramAtAsync(running.EndsAt))!;
        Assert.Equal([running.Id], rig.Run().ProgramsStarted);

        await using (var db = await rig.Host.DbAsync(Ct))
            await db.ChannelFillers.Where(f => f.ChannelId == rig.ChannelId).ExecuteDeleteAsync(Ct);
        await rig.Host.Service<IChannelSchedule>().RebuildFromAsync(rig.ChannelId, rig.At(62), Ct);
        await rig.MoveToAsync(rig.At(76));
        await rig.PlaylistAsync(live.Url);

        var next = (await rig.Play.ProgramAtAsync(running.EndsAt))!;
        Assert.Equal(running.Id, (await rig.Play.ProgramAtAsync(rig.At(62)))!.Id);
        Assert.NotEqual(oldNext.Id, next.Id);
        Assert.Equal(ProgramRole.Content, next.Role);
        Assert.Equal([running.Id, next.Id], rig.Run().ProgramsStarted);
    }

    private static async Task AssertEndedAsync(LiveRunRig rig, LivePlay live, AuthTokens tokens)
    {
        using var playlist = await rig.GetAsync(live.Url);
        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), (playlist.StatusCode, await LiveViewerRig.CodeAsync(playlist)));
        using var channel = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/channels/{rig.ChannelId}", tokens.AccessToken, Ct);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (channel.StatusCode, await LiveViewerRig.CodeAsync(channel)));
    }

    private static async Task<PlaybackSession> SessionAsync(LiveRunRig rig, Guid viewerId)
    {
        await using var db = await rig.Host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.ViewerId == viewerId).OrderByDescending(s => s.StartedAt).FirstAsync(Ct);
    }

    private static async Task<long> ChannelVersionAsync(LiveRunRig rig)
    {
        using var response = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/channels/{rig.ChannelId}", rig.Play.Admin.AccessToken, Ct);
        return (await response.Content.ReadFromJsonAsync<ChannelView>(PlaybackHarness.Json, Ct))!.Version;
    }
}
