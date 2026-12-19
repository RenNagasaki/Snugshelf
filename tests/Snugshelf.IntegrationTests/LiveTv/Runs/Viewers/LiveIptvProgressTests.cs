using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// Server-derived progress of IPTV viewers (plan <c>m6-iptv</c> T1, work package decision 2): a segment answered 200 writes
/// a progress at <c>min(first fragment, now)</c> at most once per 10 s, an advance hands the left content program's
/// position to the sinks, fillers write nothing, WebUI viewers are unchanged. Segments of 2 s (rig programs: movie A
/// [0 s, 20 s), clip [20 s, 23 s), movie B [23 s, 53 s), clip [53 s, 56 s)). Both providers, runtime faked.
/// </summary>
public sealed class LiveIptvProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(LiveViewerRig Rig, RecordingProgressSink Sink)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var sink = new RecordingProgressSink();
        var rig = await LiveViewerRig.StartAsync(kind, postgres, s => s.AddSingleton<IPlaybackProgressSink>(sink), ("LiveTv:SegmentSeconds", "2"));
        return (rig, sink);
    }

    private static async Task SegmentAsync(LiveViewerRig rig, LivePlay live, long sequence)
    {
        using var response = await rig.GetAsync(LiveViewerRig.Segment(live, sequence));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static long Ticks(double seconds) => TimeSpan.FromSeconds(seconds).Ticks;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Segments_move_the_position_to_the_earlier_of_fragment_and_now_at_most_once_per_ten_seconds(DatabaseKind kind)
    {
        var (rig, sink) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var admin = rig.Play.Admin.UserId;
        var movie = rig.Play.Movies[0];
        await rig.Play.AdvanceClockToAsync(rig.At(1));
        var live = await rig.TuneIptvOkAsync(rig.Play.Admin);

        await rig.Play.AdvanceClockToAsync(rig.At(9.5));
        await SegmentAsync(rig, live, 6);
        var afterFirst = Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).PositionTicks;
        await rig.Play.AdvanceClockToAsync(rig.At(15.5));
        await SegmentAsync(rig, live, 7);
        var afterSecond = Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).PositionTicks;
        await rig.Play.AdvanceClockToAsync(rig.At(19.5));
        await SegmentAsync(rig, live, 8);

        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal((Ticks(9.5), Ticks(9.5), Ticks(16)), (afterFirst, afterSecond, session.PositionTicks));
        Assert.Equal(
            [new PlaybackProgress(session.Id, admin, movie.ItemId, movie.VersionId, Ticks(9.5), false, false),
                new PlaybackProgress(session.Id, admin, movie.ItemId, movie.VersionId, Ticks(16), false, false)],
            sink.Received);
        Assert.Equal(Ticks(16), (await rig.StateOfAsync(admin, movie.ItemId))!.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Crossing_the_watched_threshold_writes_exactly_one_play_event(DatabaseKind kind)
    {
        var (rig, _) = await StartAsync(kind, postgres);
        await using var __ = rig;
        await rig.Play.AdvanceClockToAsync(rig.At(1));
        var live = await rig.TuneIptvOkAsync(rig.Play.Admin);

        await rig.Play.AdvanceClockToAsync(rig.At(18.5));
        await SegmentAsync(rig, live, 9);
        await rig.Play.AdvanceClockToAsync(rig.At(21));
        await SegmentAsync(rig, live, 10);
        await rig.Play.AdvanceClockToAsync(rig.At(31));
        await SegmentAsync(rig, live, 12);

        var movie = rig.Play.Movies[0].ItemId;
        Assert.True((await rig.StateOfAsync(rig.Play.Admin.UserId, movie))!.Watched);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(1, await db.PlayEvents.CountAsync(e => e.ItemId == movie, Ct));
        Assert.Equal(Ticks(1), (await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[1].ItemId))!.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Filler_segments_write_nothing(DatabaseKind kind)
    {
        var (rig, sink) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.Play.AdvanceClockToAsync(rig.At(20.5));
        var live = await rig.TuneIptvOkAsync(rig.Play.Admin);

        await rig.Play.AdvanceClockToAsync(rig.At(21));
        await SegmentAsync(rig, live, 10);

        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal((rig.Play.Clip.ItemId, Ticks(0.5)), (session.ItemId, session.PositionTicks));
        Assert.Empty(sink.Received);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.False(await db.UserItemStates.AnyAsync(s => s.UserId == rig.Play.Admin.UserId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task At_an_advance_the_left_content_program_gets_its_position_at_now_or_its_out_point(DatabaseKind kind)
    {
        var (rig, sink) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.EditProgramAsync(rig.At(0), p => p.InPointTicks = Ticks(1));
        var outPointB = (await rig.Play.ProgramAtAsync(rig.At(23)))!.OutPointTicks;
        await rig.Play.AdvanceClockToAsync(rig.At(1));
        var live = await rig.TuneIptvOkAsync(rig.Play.Admin);

        await rig.Play.AdvanceClockToAsync(rig.At(18));
        await SegmentAsync(rig, live, 10);
        await rig.Play.AdvanceClockToAsync(rig.At(24));
        await SegmentAsync(rig, live, 12);
        await rig.Play.AdvanceClockToAsync(rig.At(55));
        await SegmentAsync(rig, live, 27);

        var rows = await rig.SessionsOfAsync(live.ViewerId);
        var admin = rig.Play.Admin.UserId;
        var (a, b) = (rig.Play.Movies[0], rig.Play.Movies[1]);
        Assert.Equal([a.ItemId, rig.Play.Clip.ItemId, b.ItemId, rig.Play.Clip.ItemId], rows.Select(r => r.ItemId));
        Assert.Equal(
            [new PlaybackProgress(rows[0].Id, admin, a.ItemId, a.VersionId, Ticks(1 + 18), false, false),
                new PlaybackProgress(rows[2].Id, admin, b.ItemId, b.VersionId, outPointB, false, false)],
            sink.Received);
        Assert.Equal(Ticks(30), outPointB);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_webui_viewers_position_does_not_move_on_segments(DatabaseKind kind)
    {
        var (rig, sink) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.Play.AdvanceClockToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();

        await rig.Play.AdvanceClockToAsync(rig.At(9.5));
        await SegmentAsync(rig, live, 6);

        Assert.Equal(Ticks(1), Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).PositionTicks);
        Assert.Empty(sink.Received);
        Assert.Null(await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[0].ItemId));
    }
}
