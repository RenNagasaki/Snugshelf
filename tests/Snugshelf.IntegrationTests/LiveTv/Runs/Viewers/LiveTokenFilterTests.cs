using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>
/// The <c>l1</c> branch of <c>MediaSessionFilter</c> on the live stream routes (work package Scope 6): a valid token passes
/// and touches session and runtime, a foreign channel or a MAC for another user is 401 <c>media.token_invalid</c>, an
/// unknown or ended viewer 401 <c>playback.session_ended</c>, a blocked session 429, another profile 404; the request log
/// never holds the token. Both providers, runtime faked.
/// </summary>
public sealed class LiveTokenFilterTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_valid_token_passes_touches_the_session_and_the_runtime_and_never_reaches_the_log(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var session = (await rig.SessionsOfAsync(live.ViewerId)).Single();
        rig.Play.Clock.Advance(TimeSpan.FromSeconds(5));

        using var playlist = await rig.GetAsync(live.Url);

        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        Assert.Equal(FakeLiveStreams.PlaylistText, await playlist.Content.ReadAsStringAsync(Ct));
        Assert.True(playlist.Headers.CacheControl!.NoStore);
        Assert.Equal(rig.At(5), rig.Host.Service<IActiveSessions>().Find(session.Id)!.LastStreamedAt);
        Assert.Equal([live.ViewerId], rig.Streams.Touched);
        Assert.StartsWith("l1.", LiveViewerRig.TokenOf(live.Url), StringComparison.Ordinal);
        var logs = rig.Host.Host.Messages;
        Assert.Contains($"/api/v1/live/{rig.ChannelId}/***/1080p/live.m3u8", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("l1.", logs, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_token_on_another_channel_route_or_with_a_mac_for_another_user_is_401_token_invalid(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var token = LiveViewerRig.TokenOf(live.Url);
        var foreignMac = rig.Host.Service<IMediaUrlSigner>().SignViewer(live.ViewerId, rig.Play.Second.UserId);

        using var otherChannel = await rig.GetAsync($"api/v1/live/{Guid.CreateVersion7()}/{token}/1080p/live.m3u8");
        using var otherUser = await rig.GetAsync(live.Url.Replace(token, foreignMac, StringComparison.Ordinal));

        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (otherChannel.StatusCode, await LiveViewerRig.CodeAsync(otherChannel)));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (otherUser.StatusCode, await LiveViewerRig.CodeAsync(otherUser)));
        Assert.Empty(rig.Streams.Playlists);
        Assert.Empty(rig.Streams.Touched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_or_ended_viewer_is_401_session_ended(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var unknown = rig.Host.Service<IMediaUrlSigner>().SignViewer(Guid.CreateVersion7(), rig.Play.Admin.UserId);
        using (var left = await rig.LeaveAsync(live))
            Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);

        using var unknownViewer = await rig.GetAsync($"api/v1/live/{rig.ChannelId}/{unknown}/1080p/live.m3u8");
        using var endedViewer = await rig.GetAsync(LiveViewerRig.Segment(live, 1));

        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), (unknownViewer.StatusCode, await LiveViewerRig.CodeAsync(unknownViewer)));
        Assert.Equal((HttpStatusCode.Unauthorized, PlaybackErrors.SessionEnded), (endedViewer.StatusCode, await LiveViewerRig.CodeAsync(endedViewer)));
        Assert.Empty(rig.Streams.Touched);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_dormant_session_over_the_stream_limit_is_429_and_a_malformed_token_401(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        await rig.PatchUserAsync(rig.Play.Second.UserId, new { maxStreams = 1 });
        var live = await rig.PlayLiveAsync(rig.Play.Second);
        rig.Play.Clock.Advance(TimeSpan.FromMinutes(3));
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, "second", Ct);
        await PlaybackHarness.DecideAsync(rig.Host, otherDevice, rig.Play.Movies[0].ItemId, Ct);

        using var blocked = await rig.GetAsync(live.Url);
        using var malformed = await rig.GetAsync($"api/v1/live/{rig.ChannelId}/l1.broken/1080p/live.m3u8");

        Assert.Equal((HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached), (blocked.StatusCode, await LiveViewerRig.CodeAsync(blocked)));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (malformed.StatusCode, await LiveViewerRig.CodeAsync(malformed)));
        Assert.Empty(rig.Streams.Playlists);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_profile_than_the_viewers_run_is_404_on_playlist_init_and_segment(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var live = await rig.PlayLiveAsync();
        var token = LiveViewerRig.TokenOf(live.Url);
        var other = $"api/v1/live/{rig.ChannelId}/{token}/720p";

        using var playlist = await rig.GetAsync($"{other}/live.m3u8");
        using var init = await rig.GetAsync($"{other}/{FakeLiveStreams.GoodInitHash}/init.mp4");
        using var segment = await rig.GetAsync($"{other}/seg/1.m4s");
        using var own = await rig.GetAsync(LiveViewerRig.Init(live));

        Assert.Equal("1080p", live.Profile);
        Assert.All([playlist, init, segment], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal(ProblemCodes.NotFound, await LiveViewerRig.CodeAsync(playlist));
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(FakeLiveStreams.FragmentBytes, await own.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((true, TimeSpan.FromSeconds(31_536_000), "immutable"),
            (own.Headers.CacheControl!.Private, own.Headers.CacheControl.MaxAge, Assert.Single(own.Headers.CacheControl.Extensions).Name));
        Assert.Empty(rig.Streams.Playlists);
    }
}
