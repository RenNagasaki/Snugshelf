using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// Timeshift streams on a real run (work package Scope 8, plan D-7): the stream starts at <c>at</c> (first program
/// date-time), the session goes to <c>Transcode</c> and the run loses the viewer; its segments advance the session over a
/// boundary; back to live ends the timeshift FFmpeg, rejoins and keeps the viewer counted even when a sweep runs between
/// the join and the mode change. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class LiveTimeshiftTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timeshift_starts_at_its_time_leaves_the_run_and_advances_the_session_over_a_boundary(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var live = await TuneInAsync(rig);

        var shift = await StartAsync(rig, live, rig.At(5));
        Assert.Equal(rig.At(5), shift.StartsAt);
        var playlist = await rig.PlaylistUntilAsync(shift.Url, p => p.Segments.Count > 0);
        Assert.Equal(0, playlist.MediaSequence);
        Assert.Equal(rig.At(5), playlist.Segments[0].ProgramDateTime);
        Assert.Equal(PlaybackMode.Transcode, (await SessionsAsync(rig, live.ViewerId))[^1].Mode);
        Assert.Empty(rig.Run().CountingViewers);

        // Shift cell 6 starts at channel time 41 s, inside the clip [40 s, 43 s) after the movie.
        await rig.MoveToAsync(rig.At(53));
        var later = await rig.PlaylistUntilAsync(shift.Url, p => p.Segments[^1].Sequence == 6);
        Assert.Equal(rig.At(41), later.Segments[^1].ProgramDateTime);
        await rig.BytesAsync(LiveRunRig.Sibling(shift.Url, "seg/6.m4s"));
        var rows = await SessionsAsync(rig, live.ViewerId);
        Assert.Equal(rig.Play.Clip.ItemId, rows[^1].ItemId);
        Assert.Equal(PlaybackMode.Transcode, rows[^1].Mode);
        Assert.Equal(SessionEndReason.Advanced, rows[^2].EndReason);

        await rig.MoveToAsync(rig.At(96));
        Assert.DoesNotContain(rig.Inspect().Runs, r => r.ShiftViewerId is null);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Back_to_live_ends_the_timeshift_ffmpeg_rejoins_and_a_sweep_in_between_keeps_the_viewer(DatabaseKind kind)
    {
        IReadOnlyList<Guid>? countedDuringSweep = null;
        LiveRunRig? current = null;
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options => options.AfterShiftStop = async () =>
        {
            await current!.SweepAsync();
            countedDuringSweep = current.Run().CountingViewers;
        });
        current = rig;
        var live = await TuneInAsync(rig);
        var shift = await StartAsync(rig, live, rig.At(5));
        await rig.PlaylistUntilAsync(shift.Url, p => p.Segments.Count > 0);
        var shiftPids = Assert.Single(rig.Inspect().Runs, r => r.ShiftViewerId == live.ViewerId).LiveProcessIds;

        using (var back = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/v1/live/{rig.ChannelId}/viewers/{live.ViewerId}/timeshift",
                   rig.Play.Admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);

        Assert.Equal([live.ViewerId], countedDuringSweep);
        Assert.DoesNotContain(rig.Inspect().Runs, r => r.ShiftViewerId is not null);
        await LiveRunRig.AssertExitedAsync(shiftPids);
        Assert.Equal(PlaybackMode.Live, (await SessionsAsync(rig, live.ViewerId))[^1].Mode);
        Assert.Equal([live.ViewerId], rig.Run().CountingViewers);
        using var old = await rig.GetAsync(shift.Url);
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
    }

    /// <summary>
    /// Programs: the 40 s movie [0 s, 40 s), the clip [40 s, 43 s), the 20 s movie [43 s, 63 s) and nothing after, so the
    /// shared run has no program left to start once its processes ended; tunes in at 35 s and waits for them (at most two
    /// FFmpeg at once in the test).
    /// </summary>
    private static async Task<LivePlay> TuneInAsync(LiveRunRig rig)
    {
        await rig.ReplaceProgramsAsync([(rig.Play.Movies[2], 40, 0, ProgramRole.Content), (rig.Play.Clip, 3, 0, ProgramRole.PostRoll),
            (rig.Play.Movies[0], 20, 0, ProgramRole.Content)]);
        await rig.MoveToAsync(rig.At(35));
        var live = await rig.PlayLiveAsync();
        // The first playlist may already reach cell 8: a run's first window waits for its programs up to now + AheadSeconds.
        await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence >= 6);
        await LiveRunRig.WaitForAsync(async () =>
        {
            await rig.SweepAsync();
            return rig.Run().LiveProcessIds.Count == 0;
        }, "the run's processes to end");
        return live;
    }

    private static async Task<LiveTimeshiftView> StartAsync(LiveRunRig rig, LivePlay live, DateTimeOffset at)
    {
        using var response = await rig.Host.SendJsonAsync(HttpMethod.Post, $"/api/v1/live/{rig.ChannelId}/viewers/{live.ViewerId}/timeshift",
            rig.Play.Admin.AccessToken, new { at }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<LiveTimeshiftView>(PlaybackHarness.Json, Ct))!;
    }

    private static async Task<List<PlaybackSession>> SessionsAsync(LiveRunRig rig, Guid viewerId)
    {
        await rig.Host.Service<IPlaybackWriteBuffer>().FlushAsync(Ct);
        await using var db = await rig.Host.DbAsync(Ct);
        var rows = await db.PlaybackSessions.AsNoTracking().Where(s => s.ViewerId == viewerId).ToListAsync(Ct);
        return [.. rows.OrderBy(s => s.StartedAt).ThenBy(s => s.Id)];
    }
}
