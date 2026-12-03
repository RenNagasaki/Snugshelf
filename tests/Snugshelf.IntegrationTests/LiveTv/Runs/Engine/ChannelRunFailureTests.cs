using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// FFmpeg crashes (plan D-14): the first unexpected exit restarts the program at its first incomplete cell (consecutive
/// numbers, gapless media), the second before a clean end fails the run: sessions stay open, every stream route answers
/// 503 <c>server.unavailable</c>, requests start nothing, and a new play starts a fresh run. FFmpeg paced at real time
/// here (2 s cells, 6 s ahead), so a process is still running when the test kills it. Both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class ChannelRunFailureTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_crash_restarts_at_the_first_incomplete_cell_and_a_second_crash_fails_the_run_until_a_new_play(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options => options.ReadRate = 1, null,
            ("LiveTv:SegmentSeconds", "2"), ("LiveTv:AheadSeconds", "6"));
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        await WaitReadyAsync(rig, 1);
        var first = Assert.Single(rig.Run().LiveProcessIds);
        Kill(first);
        var restartCell = rig.Run().ReadyCells.Max() + 1;

        await LiveRunRig.WaitForAsync(async () =>
        {
            await rig.SweepAsync();
            return rig.Run().LiveProcessIds is [var pid] && pid != first;
        }, "the restarted process");
        Assert.Equal(LiveRunState.Running, rig.Run().State);
        await WaitReadyAsync(rig, restartCell + 2);
        await rig.MoveToAsync(rig.At(10));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence >= restartCell + 2);
        Assert.True(playlist.MediaSequence <= restartCell - 1, $"the window holds the cells before the restart cell {restartCell}: {playlist.Text}");
        Assert.Single(playlist.Segments.Select(s => s.Init).Distinct());
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 2 * playlist.Segments.Count);

        var second = Assert.Single(rig.Run().LiveProcessIds);
        Kill(second);
        await LiveRunRig.WaitForAsync(async () =>
        {
            await rig.SweepAsync();
            return rig.Run().State == LiveRunState.Failed;
        }, "the failed run");

        var started = rig.Inspect().StartedProcessIds;
        foreach (var url in new[] { live.Url, live.Url, LiveRunRig.Sibling(live.Url, playlist.Segments[0].Init), LiveRunRig.Sibling(live.Url, "seg/2.m4s") })
        {
            using var response = await rig.GetAsync(url);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveStreamCodes.Unavailable), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        }
        Assert.Equal(started, rig.Inspect().StartedProcessIds);
        Assert.Empty(rig.Run().LiveProcessIds);
        await using (var db = await rig.Host.DbAsync(Ct))
            Assert.Null((await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.ViewerId == live.ViewerId, Ct)).EndedAt);

        var again = await rig.PlayLiveAsync();
        Assert.Equal(LiveRunState.Running, rig.Run().State);
        Assert.NotEmpty((await rig.PlaylistUntilAsync(again.Url, p => p.Segments.Count > 0)).Segments);
        Assert.True(rig.Inspect().StartedProcessIds.Count > started.Count);
    }

    private static Task WaitReadyAsync(LiveRunRig rig, long cell) =>
        LiveRunRig.WaitForAsync(async () =>
        {
            await rig.SweepAsync();
            return rig.Run().ReadyCells.Contains(cell);
        }, $"cell {cell} to be ready");

    private static void Kill(int pid)
    {
        using var process = Process.GetProcessById(pid);
        process.Kill();
    }
}
