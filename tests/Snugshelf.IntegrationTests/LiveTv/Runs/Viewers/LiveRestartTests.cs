using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// Server restart (plan D-14): the startup step <c>live-sessions</c> runs before <c>sessions</c> and ends every open live
/// session <c>Timeout</c> at the restart time; a normal session of another device stays open, the old viewer's progress
/// answers ended with reason timeout (database lookup), its stream URL 401, and a new play works. Both providers.
/// </summary>
public sealed class LiveRestartTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restart_ends_open_live_sessions_timeout_keeps_normal_ones_and_a_new_play_works(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, PlaybackHarness.AdminName, Ct);
        var normal = await PlaybackHarness.DecideAsync(rig.Host, otherDevice, rig.Play.Movies[1].ItemId, Ct);
        await rig.Play.AdvanceClockToAsync(rig.At(3));

        await rig.Host.RestartAsync(Ct);
        var restartedAt = rig.Play.Clock.GetUtcNow();
        var ended = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        var progress = await rig.ProgressOkAsync(live, rig.At(2));
        using var oldPlaylist = await rig.GetAsync(live.Url);
        var again = await rig.PlayLiveAsync();
        using var newPlaylist = await rig.GetAsync(again.Url);

        Assert.Equal((SessionEndReason.Timeout, restartedAt), (ended.EndReason, ended.EndedAt));
        Assert.Equal((ended.Id, SessionState.Ended, (SessionEndReason?)SessionEndReason.Timeout), (progress.Id, progress.State, progress.EndReason));
        await using (var db = await rig.Host.DbAsync(Ct))
            Assert.Null((await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == normal.SessionId, Ct)).EndedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPlaylist.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newPlaylist.StatusCode);
        Assert.Null(Assert.Single(await rig.SessionsOfAsync(again.ViewerId)).EndedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_hosts_slot_11_steps_run_live_sessions_before_sessions(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);

        var slot = rig.Host.Host.Services.GetServices<IStartupStep>().Where(s => s.Slot == StartupSlots.Sessions)
            .OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Name);
        var logs = rig.Host.Host.Messages;
        var live = logs.IndexOf("Startup step 11: \"live-sessions\"", StringComparison.Ordinal);
        var sessions = logs.IndexOf("Startup step 11: \"sessions\"", StringComparison.Ordinal);

        Assert.Equal(["live-sessions", "sessions"], slot);
        Assert.True(live >= 0 && sessions > live, $"live-sessions at {live}, sessions at {sessions}");
    }
}
