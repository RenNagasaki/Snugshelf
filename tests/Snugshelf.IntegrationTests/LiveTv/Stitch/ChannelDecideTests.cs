using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// <c>decide</c> with <c>channelId</c> (plan <c>m6-stitch</c>, D-2, D-3): the session row of a channel tune-in, the program's
/// version, filler clips without library access, the channel and window errors and a re-decide. Both providers; skipped
/// without ffmpeg (<see cref="LivePlayRig"/>).
/// </summary>
public sealed class ChannelDecideTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tune_in_opens_a_normal_session_with_the_channel_at_the_sent_position_and_replaces_the_earlier_one(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var earlier = await PlaybackHarness.DecideAsync(rig.Host, rig.Admin, rig.Movies[1].ItemId, TestContext.Current.CancellationToken);

        var decided = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId, positionTicks: 30_000_000);

        var row = await SessionAsync(rig.Host, decided.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (Guid?)rig.ChannelId, 30_000_000L, (DateTimeOffset?)null),
            (row.Role, row.ChannelId, row.PositionTicks, row.EndedAt));
        Assert.Equal((rig.Movies[0].ItemId, rig.Movies[0].VersionId), (row.ItemId, row.MediaVersionId));
        Assert.Equal(30_000_000L, decided.StartPositionTicks);
        var replaced = await SessionAsync(rig.Host, earlier.SessionId);
        Assert.Equal((SessionEndReason?)SessionEndReason.Replaced, replaced.EndReason);
        Assert.Null(replaced.ChannelId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_program_version_wins_over_a_higher_ranked_one_and_a_removed_program_version_falls_back_to_the_default(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var movie = rig.Movies[0];
        var clone = await AddHigherVersionAsync(rig.Host, movie);
        var program = (await rig.ProgramAtAsync(rig.Epoch))!;
        await SetProgramVersionAsync(rig.Host, program.Id, movie.VersionId);

        var withoutChannel = await DecideOkAsync(rig.Host, rig.Admin, movie.ItemId, channelId: null);
        var byProgram = await DecideOkAsync(rig.Host, rig.Admin, movie.ItemId, rig.ChannelId);
        await RemoveVersionAsync(rig.Host, movie.VersionId, rig.Clock.GetUtcNow());
        var fallback = await DecideOkAsync(rig.Host, rig.Admin, movie.ItemId, rig.ChannelId);

        Assert.Equal(clone, (await SessionAsync(rig.Host, withoutChannel.SessionId)).MediaVersionId);
        Assert.Equal(movie.VersionId, (await SessionAsync(rig.Host, byProgram.SessionId)).MediaVersionId);
        Assert.Equal(clone, (await SessionAsync(rig.Host, fallback.SessionId)).MediaVersionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_without_clip_library_access_decides_the_filler_clip_only_through_the_channel(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);

        var throughChannel = await DecideOkAsync(rig.Host, rig.Second, rig.Clip.ItemId, rig.ChannelId);
        using var direct = await DecideAsync(rig.Host, rig.Second, rig.Clip.ItemId, channelId: null);

        var row = await SessionAsync(rig.Host, throughChannel.SessionId);
        Assert.Equal((rig.Clip.ItemId, (Guid?)rig.ChannelId, rig.Second.UserId), (row.ItemId, row.ChannelId, row.UserId));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(direct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_and_hidden_channels_answer_404_channel_not_found_with_the_same_body(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var hidden = await CreateHiddenChannelAsync(rig.Host, rig.Admin);

        using var unknown = await DecideAsync(rig.Host, rig.Second, rig.Movies[0].ItemId, Guid.CreateVersion7());
        using var hiddenAnswer = await DecideAsync(rig.Host, rig.Second, rig.Movies[0].ItemId, hidden);

        Assert.Equal(await ChannelNotFoundBodyAsync(unknown), await ChannelNotFoundBodyAsync(hiddenAnswer));
        Assert.Equal(0, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Items_off_the_channel_and_programs_outside_the_decide_window_answer_404_item_not_found(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var now = rig.Clock.GetUtcNow();
        var idle = TimeSpan.FromHours(6);
        var latestStart = now + TimeSpan.FromSeconds(10 + 30);
        var channel = await CreateChannelAsync(rig.Host, rig.Admin);
        await AddProgramAsync(rig.Host, channel, rig.Movies[0].ItemId, rig.Movies[0].VersionId, now - idle - TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
        await AddProgramAsync(rig.Host, channel, rig.Movies[0].ItemId, rig.Movies[0].VersionId, latestStart + TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(20));
        await AddProgramAsync(rig.Host, channel, rig.Movies[1].ItemId, rig.Movies[1].VersionId, now - idle - TimeSpan.FromSeconds(19.5), TimeSpan.FromSeconds(20));
        await AddProgramAsync(rig.Host, channel, rig.Movies[2].ItemId, rig.Movies[2].VersionId, latestStart - TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(20));

        using var offChannel = await DecideAsync(rig.Host, rig.Admin, rig.Clip.ItemId, channel);
        using var outside = await DecideAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, channel);
        var endedJustInside = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[1].ItemId, channel);
        var startsJustInside = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[2].ItemId, channel);

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(offChannel));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(outside));
        Assert.Equal((Guid?)channel, (await SessionAsync(rig.Host, endedJustInside.SessionId)).ChannelId);
        Assert.Equal((Guid?)channel, (await SessionAsync(rig.Host, startsJustInside.SessionId)).ChannelId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_re_decide_with_channel_and_session_keeps_the_session_role_and_channel(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var current = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId);
        var preload = await DecideOkAsync(rig.Host, rig.Admin, rig.Clip.ItemId, rig.ChannelId, positionTicks: 0, preloadFor: current.SessionId);

        var currentAgain = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId, sessionId: current.SessionId,
            audioStreamId: rig.Movies[0].AudioId);
        var preloadAgain = await DecideOkAsync(rig.Host, rig.Admin, rig.Clip.ItemId, rig.ChannelId, sessionId: preload.SessionId);

        Assert.Equal((current.SessionId, preload.SessionId), (currentAgain.SessionId, preloadAgain.SessionId));
        var currentRow = await SessionAsync(rig.Host, current.SessionId);
        var preloadRow = await SessionAsync(rig.Host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (Guid?)rig.ChannelId, (DateTimeOffset?)null), (currentRow.Role, currentRow.ChannelId, currentRow.EndedAt));
        Assert.Equal((PlaybackSessionRole.Preloaded, (Guid?)rig.ChannelId, (DateTimeOffset?)null), (preloadRow.Role, preloadRow.ChannelId, preloadRow.EndedAt));
    }
}
