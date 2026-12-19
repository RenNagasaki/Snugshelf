using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// <c>decide</c> with <c>preloadFor</c> (plan <c>m6-stitch</c>, D-4): the preload row, replacement of an earlier preload,
/// no limit refuses it, promotion by its first progress, and every 409 <c>playback.preload_invalid</c>. Both providers;
/// skipped without ffmpeg (<see cref="LivePlayRig"/>).
/// </summary>
public sealed class PreloadDecideTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_preload_opens_preloaded_with_the_channel_and_a_second_one_replaces_it_while_the_current_stays_open(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var current = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId);

        var first = await DecideOkAsync(rig.Host, rig.Admin, rig.Clip.ItemId, rig.ChannelId, positionTicks: 0, preloadFor: current.SessionId);
        var firstRow = await SessionAsync(rig.Host, first.SessionId);
        var second = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[1].ItemId, rig.ChannelId, positionTicks: 0, preloadFor: current.SessionId);

        Assert.Equal((PlaybackSessionRole.Preloaded, (Guid?)rig.ChannelId, rig.Clip.ItemId, rig.Admin.DeviceId, (DateTimeOffset?)null),
            (firstRow.Role, firstRow.ChannelId, firstRow.ItemId, firstRow.DeviceId, firstRow.EndedAt));
        Assert.Equal((SessionEndReason?)SessionEndReason.Replaced, (await SessionAsync(rig.Host, first.SessionId)).EndReason);
        var secondRow = await SessionAsync(rig.Host, second.SessionId);
        Assert.Equal((PlaybackSessionRole.Preloaded, (Guid?)rig.ChannelId, (DateTimeOffset?)null), (secondRow.Role, secondRow.ChannelId, secondRow.EndedAt));
        var currentRow = await SessionAsync(rig.Host, current.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (DateTimeOffset?)null), (currentRow.Role, currentRow.EndedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_preload_is_granted_after_max_streams_was_lowered_below_the_open_sessions(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var current = await DecideOkAsync(rig.Host, rig.Second, rig.Movies[0].ItemId, rig.ChannelId);
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, "second", Ct);
        var other = await DecideOkAsync(rig.Host, otherDevice, rig.Movies[1].ItemId, channelId: null);
        await SetMaxStreamsAsync(rig.Host, rig.Admin, rig.Second.UserId, 1);

        var preload = await DecideOkAsync(rig.Host, rig.Second, rig.Clip.ItemId, rig.ChannelId, positionTicks: 0, preloadFor: current.SessionId);

        Assert.Equal(PlaybackSessionRole.Preloaded, (await SessionAsync(rig.Host, preload.SessionId)).Role);
        Assert.Null((await SessionAsync(rig.Host, current.SessionId)).EndedAt);
        Assert.Null((await SessionAsync(rig.Host, other.SessionId)).EndedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_progress_of_the_preload_promotes_it_and_ends_the_current_session_advanced(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var current = await DecideOkAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId);
        var preload = await DecideOkAsync(rig.Host, rig.Admin, rig.Clip.ItemId, rig.ChannelId, positionTicks: 0, preloadFor: current.SessionId);

        await PlaybackHarness.ProgressOkAsync(rig.Host, rig.Admin, preload.SessionId, 0, paused: false, Ct);

        var promoted = await SessionAsync(rig.Host, preload.SessionId);
        Assert.Equal((PlaybackSessionRole.Normal, (Guid?)rig.ChannelId, (DateTimeOffset?)null), (promoted.Role, promoted.ChannelId, promoted.EndedAt));
        Assert.Equal((SessionEndReason?)SessionEndReason.Advanced, (await SessionAsync(rig.Host, current.SessionId)).EndReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_invalid_anchor_or_request_answers_409_preload_invalid(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var channel = rig.ChannelId;
        var answers = new List<(string Case, HttpStatusCode Status, string? Code)>();
        async Task ExpectAsync(string name, Guid anchor, Guid? sessionId = null)
        {
            using var response = await DecideAsync(host, rig.Admin, rig.Clip.ItemId, channel, positionTicks: 0, preloadFor: anchor, sessionId: sessionId);
            var (status, code) = await ProblemAsync(response);
            answers.Add((name, status, code));
        }

        var ended = await DecideOkAsync(host, rig.Admin, rig.Movies[0].ItemId, channel);
        await PlaybackHarness.StopAsync(host, rig.Admin, ended.SessionId, Ct);
        var otherDevice = await PlaybackHarness.NewDeviceAsync(host, PlaybackHarness.AdminName, Ct);
        var otherDevicesSession = await DecideOkAsync(host, otherDevice, rig.Movies[0].ItemId, channel);
        var otherUsersSession = await DecideOkAsync(host, rig.Second, rig.Movies[0].ItemId, channel);
        var otherChannel = await CreateChannelAsync(host, rig.Admin);
        await AddProgramAsync(host, otherChannel, rig.Movies[2].ItemId, rig.Movies[2].VersionId, rig.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5),
            TimeSpan.FromMinutes(1));
        var otherChannelsSession = await DecideOkAsync(host, rig.Admin, rig.Movies[2].ItemId, otherChannel);
        await ExpectAsync("other channel", otherChannelsSession.SessionId);
        var current = await DecideOkAsync(host, rig.Admin, rig.Movies[0].ItemId, channel);
        var preloaded = await DecideOkAsync(host, rig.Admin, rig.Movies[1].ItemId, channel, positionTicks: 0, preloadFor: current.SessionId);

        await ExpectAsync("unknown", Guid.CreateVersion7());
        await ExpectAsync("ended", ended.SessionId);
        await ExpectAsync("other device", otherDevicesSession.SessionId);
        await ExpectAsync("other user", otherUsersSession.SessionId);
        await ExpectAsync("preloaded", preloaded.SessionId);
        await ExpectAsync("with session", current.SessionId, sessionId: current.SessionId);
        using (var withoutChannel = await PlaybackHarness.SendDecideAsync(host, rig.Admin,
            new { itemId = rig.Clip.ItemId, preloadFor = current.SessionId, positionTicks = 0, deviceProfile = Profile }, Ct))
        {
            var (status, code) = await ProblemAsync(withoutChannel);
            answers.Add(("without channel", status, code));
        }

        Assert.All(answers, a => Assert.True(a is (_, HttpStatusCode.Conflict, PlaybackErrors.PreloadInvalid), $"{a.Case}: {a.Status} {a.Code}"));
        Assert.Equal(8, answers.Count);
        Assert.Null((await SessionAsync(host, otherDevicesSession.SessionId)).EndedAt);
        Assert.Null((await SessionAsync(host, otherUsersSession.SessionId)).EndedAt);
        Assert.Null((await SessionAsync(host, current.SessionId)).EndedAt);
        Assert.Null((await SessionAsync(host, preloaded.SessionId)).EndedAt);
    }
}
