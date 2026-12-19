using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// <c>POST /live/{channelId}/viewers/{viewerId}/progress</c> (work package Scope 5, plan D-6): a report at the current
/// content program writes the item's state at <c>InPoint + (at - StartsAt)</c>, a late report at the last content program
/// still writes it after the session moved on over a clip, a report at a filler writes nothing, a tune-in past the
/// threshold never writes a <c>PlayEvent</c>, a watched item stays untouched and a started one only moves forward (D155 (l)),
/// an ended viewer answers its end and another user's viewer is 404. Segments
/// of 2 s, so the post-roll clip [20 s, 23 s) gets its own segment. Both providers, runtime faked.
/// </summary>
public sealed class LiveProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LiveViewerRig> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        LiveViewerRig.StartAsync(kind, postgres, ("LiveTv:SegmentSeconds", "2"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_report_at_the_current_content_program_writes_the_item_position_and_counts_as_activity(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(12));

        var view = await rig.ProgressOkAsync(live, rig.At(10.5));

        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        Assert.Equal((session.Id, rig.Play.Movies[0].ItemId, SessionState.Active, PlaybackMode.Live), (view.Id, view.ItemId, view.State, view.Mode));
        Assert.Equal(TimeSpan.FromSeconds(10.5).Ticks, (await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[0].ItemId))!.PositionTicks);
        Assert.Equal(TimeSpan.FromSeconds(10.5).Ticks, session.PositionTicks);
        Assert.Equal([live.ViewerId], rig.Streams.Touched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_movie_clip_movie_a_late_report_writes_the_movie_and_a_report_at_the_clip_writes_nothing(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        using (var clip = await rig.GetAsync(LiveViewerRig.Segment(live, 10)))
            Assert.Equal(HttpStatusCode.OK, clip.StatusCode);
        using (var movie = await rig.GetAsync(LiveViewerRig.Segment(live, 12)))
            Assert.Equal(HttpStatusCode.OK, movie.StatusCode);
        await rig.Play.AdvanceClockToAsync(rig.At(26));
        var admin = rig.Play.Admin.UserId;

        var late = await rig.ProgressOkAsync(live, rig.At(15));
        var atClip = await rig.ProgressOkAsync(live, rig.At(21));
        var current = await rig.ProgressOkAsync(live, rig.At(25));

        var rows = await rig.SessionsOfAsync(live.ViewerId);
        Assert.Equal([rig.Play.Movies[0].ItemId, rig.Play.Clip.ItemId, rig.Play.Movies[1].ItemId], rows.Select(r => r.ItemId));
        Assert.Equal([SessionEndReason.Advanced, SessionEndReason.Advanced, null], rows.Select(r => r.EndReason));
        Assert.Equal(TimeSpan.FromSeconds(15).Ticks, (await rig.StateOfAsync(admin, rig.Play.Movies[0].ItemId))!.PositionTicks);
        Assert.Null(await rig.StateOfAsync(admin, rig.Play.Clip.ItemId));
        Assert.Equal(TimeSpan.FromSeconds(2).Ticks, (await rig.StateOfAsync(admin, rig.Play.Movies[1].ItemId))!.PositionTicks);
        Assert.All([late, atClip, current], v => Assert.Equal((rows[2].Id, SessionState.Active), (v.Id, v.State)));
        Assert.Equal(TimeSpan.FromSeconds(2).Ticks, rows[2].PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_report_at_the_end_of_the_last_content_program_marks_the_movie_watched(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        using (var clip = await rig.GetAsync(LiveViewerRig.Segment(live, 10)))
            Assert.Equal(HttpStatusCode.OK, clip.StatusCode);
        await rig.Play.AdvanceClockToAsync(rig.At(21));

        await rig.ProgressOkAsync(live, rig.At(19.5));

        var state = (await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[0].ItemId))!;
        Assert.True(state.Watched);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(1, await db.PlayEvents.CountAsync(e => e.ItemId == rig.Play.Movies[0].ItemId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tune_in_past_the_threshold_into_a_program_with_an_in_point_writes_no_play_event(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        await rig.EditProgramAsync(rig.At(23), p => p.InPointTicks = TimeSpan.FromSeconds(4).Ticks);
        await rig.Play.AdvanceClockToAsync(rig.At(47));

        var live = await rig.PlayLiveAsync();
        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));
        await rig.Play.AdvanceClockToAsync(rig.At(49));
        await rig.ProgressOkAsync(live, rig.At(48.5));

        Assert.Equal(rig.Play.Movies[1].ItemId, session.ItemId);
        Assert.Equal(TimeSpan.FromSeconds(28).Ticks, session.PositionTicks);
        Assert.Equal(TimeSpan.FromSeconds(29.5).Ticks, Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).PositionTicks);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(0, await db.PlayEvents.CountAsync(e => e.ItemId == rig.Play.Movies[1].ItemId, Ct));
        Assert.False((await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[1].ItemId))?.Watched ?? false);
    }

    private static async Task SeedStateAsync(LiveViewerRig rig, Guid itemId, bool watched, double positionSeconds)
    {
        await using var db = await rig.Host.DbAsync(Ct);
        db.UserItemStates.Add(new UserItemState
        {
            UserId = rig.Play.Admin.UserId, ItemId = itemId, Watched = watched, PositionTicks = TimeSpan.FromSeconds(positionSeconds).Ticks,
            WatchedChangedAt = watched ? rig.Epoch.AddDays(-1) : null,
        });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_live_viewer_leaves_a_watched_item_untouched(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var movie = rig.Play.Movies[0].ItemId;
        await SeedStateAsync(rig, movie, watched: true, positionSeconds: 0);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(12));

        await rig.ProgressOkAsync(live, rig.At(10.5));

        var state = (await rig.StateOfAsync(rig.Play.Admin.UserId, movie))!;
        Assert.Equal((true, 0L, (DateTimeOffset?)rig.Epoch.AddDays(-1), (DateTimeOffset?)null), (state.Watched, state.PositionTicks, state.WatchedChangedAt, state.LastResumedAt));
        Assert.Equal(TimeSpan.FromSeconds(10.5).Ticks, Assert.Single(await rig.SessionsOfAsync(live.ViewerId)).PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_live_viewer_moves_a_started_item_only_forward(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var movie = rig.Play.Movies[0].ItemId;
        await SeedStateAsync(rig, movie, watched: false, positionSeconds: 10);
        await rig.Play.AdvanceClockToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.Play.AdvanceClockToAsync(rig.At(9));

        await rig.ProgressOkAsync(live, rig.At(8));
        var at8 = (await rig.StateOfAsync(rig.Play.Admin.UserId, movie))!.PositionTicks;
        await rig.Play.AdvanceClockToAsync(rig.At(16));
        await rig.ProgressOkAsync(live, rig.At(15));

        var state = (await rig.StateOfAsync(rig.Play.Admin.UserId, movie))!;
        Assert.Equal((TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(15).Ticks, false), (at8, state.PositionTicks, state.Watched));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_ended_viewer_answers_ended_with_its_reason_and_another_users_viewer_is_404(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var session = Assert.Single(await rig.SessionsOfAsync(live.ViewerId));

        using var foreign = await rig.ProgressAsync(live, rig.At(1), tokens: rig.Play.Second);
        using var otherChannel = await rig.ProgressAsync(live, rig.At(1), channelId: Guid.CreateVersion7());
        using (var left = await rig.LeaveAsync(live))
            Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        var ended = await rig.ProgressOkAsync(live, rig.At(1));

        Assert.Equal((HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound), (foreign.StatusCode, await LiveViewerRig.CodeAsync(foreign)));
        Assert.Equal((HttpStatusCode.NotFound, PlaybackErrors.SessionNotFound), (otherChannel.StatusCode, await LiveViewerRig.CodeAsync(otherChannel)));
        Assert.Equal((session.Id, SessionState.Ended, (SessionEndReason?)SessionEndReason.Stopped), (ended.Id, ended.State, ended.EndReason));
        Assert.Null(await rig.StateOfAsync(rig.Play.Admin.UserId, rig.Play.Movies[0].ItemId));
    }
}
