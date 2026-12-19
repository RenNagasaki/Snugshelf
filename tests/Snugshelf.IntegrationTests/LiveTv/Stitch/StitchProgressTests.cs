using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;
using static Snugshelf.IntegrationTests.Playback.Progress.ProgressKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// Progress and watched state of channel sessions (plan <c>m6-stitch</c>, work package Scope 4): exactly like normal
/// playback per item, through the unchanged progress route and the start rule of wave 0e; clips never write history.
/// Since D155 (l) a channel session leaves a watched item untouched and moves a started item's resume point only forward.
/// Movie A runs 20 s, so the watched threshold (90 %) is 18 s; <c>Playback:ResumeMinSeconds</c> = 5. Both providers;
/// skipped without ffmpeg (<see cref="LivePlayRig"/>).
/// </summary>
public sealed class StitchProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long Seconds(double seconds) => TimeSpan.FromSeconds(seconds).Ticks;

    private Task<LivePlayRig> StartAsync(DatabaseKind kind) => LivePlayRig.StartAsync(kind, postgres, null, ("Playback:ResumeMinSeconds", "5"));

    private static async Task ReportAsync(LivePlayRig rig, AuthTokens tokens, Guid sessionId, double seconds)
    {
        await rig.AdvanceClockToAsync(rig.Clock.GetUtcNow().AddSeconds(1));
        await PlaybackHarness.ProgressOkAsync(rig.Host, tokens, sessionId, Seconds(seconds), paused: false, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tune_in_at_offset_0_writes_position_and_exactly_one_event_like_a_normal_session(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var movie = rig.Movies[0].ItemId;
        var channel = await DecideOkAsync(rig.Host, rig.Admin, movie, rig.ChannelId, positionTicks: 0);
        var normal = await DecideOkAsync(rig.Host, rig.Second, movie, channelId: null, positionTicks: 0);

        await ReportAsync(rig, rig.Admin, channel.SessionId, 3);
        var at3 = await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct);
        await ReportAsync(rig, rig.Admin, channel.SessionId, 12);
        var at12 = await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct);
        var eventsAt12 = await EventsAsync(rig.Host, rig.Admin.UserId, movie, Ct);
        await ReportAsync(rig, rig.Admin, channel.SessionId, 19);
        await ReportAsync(rig, rig.Admin, channel.SessionId, 19.5);
        foreach (var seconds in new[] { 3, 12, 19, 19.5 })
            await ReportAsync(rig, rig.Second, normal.SessionId, seconds);

        Assert.Null(at3);
        Assert.Equal(Seconds(12), at12!.PositionTicks);
        Assert.Empty(eventsAt12);
        var played = Assert.Single(await EventsAsync(rig.Host, rig.Admin.UserId, movie, Ct));
        Assert.Equal((PlayOrigin.Session, (Guid?)channel.SessionId), (played.Origin, played.PlaybackSessionId));
        var byChannel = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!;
        var byNormal = (await StateAsync(rig.Host, rig.Second.UserId, movie, Ct))!;
        Assert.Equal((true, 1, 0L), (byChannel.Watched, byChannel.PlayCount, byChannel.PositionTicks));
        Assert.Equal((byNormal.Watched, byNormal.PlayCount, byNormal.PositionTicks), (byChannel.Watched, byChannel.PlayCount, byChannel.PositionTicks));
        Assert.Single(await EventsAsync(rig.Host, rig.Second.UserId, movie, Ct));
    }

    private static readonly DateTimeOffset WatchedOn = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static async Task SeedStateAsync(LivePlayRig rig, Guid userId, Guid itemId, bool watched, double positionSeconds)
    {
        await using var db = await rig.Host.DbAsync(Ct);
        db.UserItemStates.Add(new UserItemState
        {
            UserId = userId, ItemId = itemId, Watched = watched, WatchedChangedAt = watched ? WatchedOn : null, PositionTicks = Seconds(positionSeconds),
        });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_session_leaves_a_watched_item_untouched_and_its_event_only_raises_the_play_count(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var movie = rig.Movies[0].ItemId;
        await SeedStateAsync(rig, rig.Admin.UserId, movie, watched: true, positionSeconds: 0);
        var channel = await DecideOkAsync(rig.Host, rig.Admin, movie, rig.ChannelId, positionTicks: 0);

        await ReportAsync(rig, rig.Admin, channel.SessionId, 12);
        var at12 = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!;
        await ReportAsync(rig, rig.Admin, channel.SessionId, 19);
        var at19 = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!;

        Assert.Equal((true, 0L, (DateTimeOffset?)WatchedOn, (DateTimeOffset?)null, 0), (at12.Watched, at12.PositionTicks, at12.WatchedChangedAt, at12.LastResumedAt, at12.PlayCount));
        Assert.Equal((true, 0L, (DateTimeOffset?)WatchedOn, (DateTimeOffset?)null, 1), (at19.Watched, at19.PositionTicks, at19.WatchedChangedAt, at19.LastResumedAt, at19.PlayCount));
        var played = Assert.Single(await EventsAsync(rig.Host, rig.Admin.UserId, movie, Ct));
        Assert.Equal((PlayOrigin.Session, (Guid?)channel.SessionId), (played.Origin, played.PlaybackSessionId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_session_moves_a_started_item_only_forward_while_a_normal_session_moves_it_back(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var movie = rig.Movies[0].ItemId;
        await SeedStateAsync(rig, rig.Admin.UserId, movie, watched: false, positionSeconds: 10);
        await SeedStateAsync(rig, rig.Second.UserId, movie, watched: false, positionSeconds: 10);
        var channel = await DecideOkAsync(rig.Host, rig.Admin, movie, rig.ChannelId, positionTicks: 0);
        var normal = await DecideOkAsync(rig.Host, rig.Second, movie, channelId: null, positionTicks: 0);

        await ReportAsync(rig, rig.Admin, channel.SessionId, 6);
        var at6 = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!.PositionTicks;
        await ReportAsync(rig, rig.Admin, channel.SessionId, 15);
        var at15 = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!.PositionTicks;
        await ReportAsync(rig, rig.Admin, channel.SessionId, 12);
        var back = (await StateAsync(rig.Host, rig.Admin.UserId, movie, Ct))!;
        await ReportAsync(rig, rig.Second, normal.SessionId, 6);

        Assert.Equal((Seconds(10), Seconds(15), Seconds(15)), (at6, at15, back.PositionTicks));
        Assert.False(back.Watched);
        Assert.Equal(Seconds(6), (await StateAsync(rig.Host, rig.Second.UserId, movie, Ct))!.PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tune_in_past_the_threshold_writes_no_event(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var movie = rig.Movies[0].ItemId;
        var channel = await DecideOkAsync(rig.Host, rig.Admin, movie, rig.ChannelId, positionTicks: Seconds(19));

        await ReportAsync(rig, rig.Admin, channel.SessionId, 19.5);

        Assert.Equal(Seconds(19), channel.StartPositionTicks);
        Assert.Empty(await EventsAsync(rig.Host, rig.Admin.UserId, movie, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Progress_of_a_clip_session_writes_no_state_and_no_event(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var clip = await DecideOkAsync(rig.Host, rig.Admin, rig.Clip.ItemId, rig.ChannelId, positionTicks: 0);

        await ReportAsync(rig, rig.Admin, clip.SessionId, 1);
        await ReportAsync(rig, rig.Admin, clip.SessionId, 2.9);

        Assert.Null(await StateAsync(rig.Host, rig.Admin.UserId, rig.Clip.ItemId, Ct));
        Assert.Empty(await EventsAsync(rig.Host, rig.Admin.UserId, rig.Clip.ItemId, Ct));
    }
}
