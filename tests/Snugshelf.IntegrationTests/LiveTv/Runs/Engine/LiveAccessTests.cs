using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// Rating and token checks on a real run (work package Scope 6 and 7): a viewer below the channel rating gets 404 from
/// play and, after losing access, from playlist, init and segment within one segment; an admin keeps access; a token whose
/// MAC names another user and a token on another channel's route give 401. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class LiveAccessTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_viewer_below_the_rating_gets_404_from_play_and_from_every_stream_route_within_one_segment(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.EditChannelAsync(c => (c.AgeRating, c.HasUnrated, c.RatingStale) = (16, false, false));
        await rig.MoveToAsync(rig.At(5));
        var viewer = await rig.PlayLiveAsync(rig.Play.Second);
        var admin = await rig.PlayLiveAsync();
        var playlist = await rig.PlaylistUntilAsync(viewer.Url, p => p.Segments[^1].Sequence == 3);
        var segment = playlist.Segments[0];

        await PatchMaxAgeAsync(rig, rig.Play.Second.UserId);
        await PatchMaxAgeAsync(rig, rig.Play.Admin.UserId);
        using (var play = await rig.PlayResponseAsync(rig.Play.Second))
            Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (play.StatusCode, await LiveViewerRig.CodeAsync(play)));
        await rig.MoveToAsync(rig.At(11));
        foreach (var url in new[] { viewer.Url, LiveRunRig.Sibling(viewer.Url, segment.Init), LiveRunRig.Sibling(viewer.Url, $"seg/{segment.Sequence}.m4s") })
        {
            using var response = await rig.GetAsync(url);
            Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        }
        Assert.NotEmpty((await rig.PlaylistAsync(admin.Url)).Segments);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_token_signed_for_another_user_or_used_on_another_channel_gives_401(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var admin = await rig.PlayLiveAsync();
        await rig.PlaylistAsync(admin.Url);
        var signer = rig.Host.Service<IMediaUrlSigner>();
        var foreign = admin.Url.Replace(LiveViewerRig.TokenOf(admin.Url), signer.SignViewer(admin.ViewerId, rig.Play.Second.UserId), StringComparison.Ordinal);
        var otherChannel = admin.Url.Replace(rig.ChannelId.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal);

        foreach (var url in new[] { foreign, otherChannel })
        {
            using var response = await rig.GetAsync(url);
            Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (response.StatusCode, await LiveViewerRig.CodeAsync(response)));
        }
    }

    private static async Task PatchMaxAgeAsync(LiveRunRig rig, Guid userId)
    {
        using var response = await rig.Host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{userId}", rig.Play.Admin.AccessToken, new { maxAge = 12 }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }
}
