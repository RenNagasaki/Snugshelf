using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Decode-error fallback (D157 (10), PLAYBACK "Decode error after a seek"): <c>decide</c> with <c>sessionId</c> and
/// <c>fallback: decodeError</c> continues the session as a forced transcode of its version; the marker in the stored decision
/// keeps later decides and a restart (D32) on transcode without changing unforced decisions.
/// </summary>
public sealed class DecodeFallbackTests(PostgresFixture postgres)
{
    private const string DecodeError = "decodeError";

    private static readonly object HevcOnly = new
    {
        containers = new[] { "mp4", "hls-fmp4" },
        video = new[] { new { codec = "hevc" } },
        audio = new[] { new { codec = "aac" } },
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_remux_session_continues_as_transcode_and_stays_there_after_a_quality_change_and_a_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var remux = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Browser });
        Assert.Equal(PlaybackMode.Remux, remux.Mode);

        var forced = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = remux.SessionId, positionTicks = 600_000_000L, fallback = DecodeError, deviceProfile = Profiles.Browser,
        });

        Assert.Equal((remux.SessionId, PlaybackMode.Transcode, 600_000_000L), (forced.SessionId, forced.Mode, forced.StartPositionTicks));
        Assert.Equal([PlaybackReasons.ContainerUnsupported, PlaybackReasons.ClientDecodeError], forced.Reasons);
        Assert.Equal(media.AudioId, forced.AudioStreamId);
        Assert.NotEqual(RevisionOf(remux.StreamUrl), RevisionOf(forced.StreamUrl));
        var stored = await StoredAsync(host, remux.SessionId);
        Assert.Equal((media.VersionId, PlaybackMode.Transcode), (stored.MediaVersionId, stored.Mode));
        Assert.EndsWith(",\"fallback\":\"decodeError\"}", stored.Decision, StringComparison.Ordinal);

        var quality = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = remux.SessionId, maxBitrate = 2_000_000L, deviceProfile = Profiles.Browser,
        });
        Assert.Equal((PlaybackMode.Transcode, 2_000_000L), (quality.Mode, PlaybackJson.ReadDecision((await StoredAsync(host, remux.SessionId)).Decision)!.MaxBitrate));
        Assert.Contains(PlaybackReasons.ClientDecodeError, quality.Reasons);

        await host.RestartAsync(Ct);
        admin = await FreshAsync(host, admin);
        var restarted = await DecideOkAsync(host, admin, new { itemId = media.ItemId, sessionId = remux.SessionId, deviceProfile = Profiles.Browser });
        Assert.Equal((remux.SessionId, PlaybackMode.Transcode), (restarted.SessionId, restarted.Mode));
        Assert.Equal([PlaybackReasons.ContainerUnsupported, PlaybackReasons.ClientDecodeError], restarted.Reasons);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_direct_play_session_continues_as_transcode_and_a_new_session_decides_normally(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var direct = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv });
        Assert.Equal(PlaybackMode.DirectPlay, direct.Mode);

        var forced = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = direct.SessionId, positionTicks = 123_000_000L, fallback = DecodeError, deviceProfile = Profiles.Mkv,
        });

        Assert.Equal((direct.SessionId, PlaybackMode.Transcode, 123_000_000L), (forced.SessionId, forced.Mode, forced.StartPositionTicks));
        Assert.Equal([PlaybackReasons.ClientDecodeError], forced.Reasons);
        Assert.StartsWith($"api/v1/stream/{direct.SessionId}/", forced.StreamUrl, StringComparison.Ordinal);

        var fresh = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv });
        Assert.NotEqual(direct.SessionId, fresh.SessionId);
        Assert.Equal(PlaybackMode.DirectPlay, fresh.Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_non_default_version_keeps_version_and_tracks_and_a_switch_to_another_version_decides_normally(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var (otherVersion, german) = await AddTracksToOtherVersionAsync(host, media);
        var remux = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, mediaVersionId = otherVersion, audioStreamId = german, deviceProfile = Profiles.Browser,
        });
        Assert.Equal((PlaybackMode.Remux, (Guid?)german), (remux.Mode, remux.AudioStreamId));

        var forced = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = remux.SessionId, positionTicks = 50_000_000L, fallback = DecodeError, deviceProfile = Profiles.Browser,
        });

        Assert.Equal((PlaybackMode.Transcode, (Guid?)german), (forced.Mode, forced.AudioStreamId));
        Assert.Equal([PlaybackReasons.AudioTrackNotDefault, PlaybackReasons.ClientDecodeError], forced.Reasons);
        Assert.Equal(otherVersion, (await StoredAsync(host, remux.SessionId)).MediaVersionId);
        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = remux.SessionId, mediaVersionId = media.VersionId, fallback = DecodeError, deviceProfile = Profiles.Browser,
        }, Ct), HttpStatusCode.Conflict, PlaybackErrors.SessionNotReplaceable);

        var switched = await DecideOkAsync(host, admin, new
        {
            itemId = media.ItemId, sessionId = remux.SessionId, mediaVersionId = media.VersionId, deviceProfile = Profiles.Browser,
        });
        Assert.Equal((remux.SessionId, PlaybackMode.Remux), (switched.SessionId, switched.Mode));
        Assert.Equal([PlaybackReasons.ContainerUnsupported], switched.Reasons);
        var stored = await StoredAsync(host, remux.SessionId);
        Assert.Equal(media.VersionId, stored.MediaVersionId);
        Assert.Null(PlaybackJson.ReadDecision(stored.Decision)!.Fallback);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fallback_without_session_with_channel_or_preload_is_invalid_and_a_foreign_or_ended_session_conflicts(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var own = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Browser });

        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.BadRequest, PlaybackErrors.FallbackInvalid);
        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, sessionId = own.SessionId, channelId = Guid.CreateVersion7(), fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.BadRequest, PlaybackErrors.FallbackInvalid);
        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, sessionId = own.SessionId, preloadFor = own.SessionId, fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.BadRequest, PlaybackErrors.FallbackInvalid);

        var other = await AddAdminAsync(host, "second");
        var foreign = await DecideOkAsync(host, other, new { itemId = media.ItemId, deviceProfile = Profiles.Browser });
        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, sessionId = foreign.SessionId, fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.Conflict, PlaybackErrors.SessionNotReplaceable);

        await PlaybackHarness.StopAsync(host, admin, own.SessionId, Ct);
        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, sessionId = own.SessionId, fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.Conflict, PlaybackErrors.SessionNotReplaceable);
        Assert.Equal(PlaybackMode.Remux, (await GetAsync(host, other, foreign.SessionId)).Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_full_transcode_limit_answers_429_and_the_session_keeps_remuxing(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: null, maxTranscodes: 1);
        var tv = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var transcoding = await DecideOkAsync(host, tv, new { itemId = media.ItemId, deviceProfile = HevcOnly });
        Assert.Equal(PlaybackMode.Transcode, transcoding.Mode);
        var remux = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Browser });

        await AssertCodeAsync(await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, sessionId = remux.SessionId, positionTicks = 10L, fallback = DecodeError, deviceProfile = Profiles.Browser }, Ct),
            HttpStatusCode.TooManyRequests, PlaybackErrors.LimitReached);

        Assert.Equal(PlaybackMode.Remux, (await GetAsync(host, admin, remux.SessionId)).Mode);
        var stored = await StoredAsync(host, remux.SessionId);
        Assert.Equal(PlaybackMode.Remux, stored.Mode);
        Assert.Null(PlaybackJson.ReadDecision(stored.Decision)!.Fallback);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unforced_decision_is_stored_in_the_old_form_and_keeps_its_revision_across_a_restart(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var video = await VideoStreamAsync(host, media.FileId, index: 0);

        var remux = await DecideOkAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Browser });

        var oldForm = "{\"mode\":\"remux\",\"reasons\":[\"container_unsupported\"],"
            + $"\"videoStreamId\":\"{video:D}\",\"audioStreamId\":\"{media.AudioId:D}\","
            + "\"burn\":false,\"container\":\"hls-fmp4\",\"videoCodec\":\"h264\",\"audioCodec\":\"aac\",\"resolution\":\"1080p\","
            + "\"videoCopy\":true,\"audioCopy\":true}";
        Assert.Equal(oldForm, (await StoredAsync(host, remux.SessionId)).Decision);
        var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(oldForm)))[..12];
        Assert.Equal(revision, RevisionOf(remux.StreamUrl));

        await host.RestartAsync(Ct);
        using var master = await PlaybackHarness.GetAnonymousAsync(host, remux.StreamUrl, Ct);
        Assert.True(master.StatusCode == HttpStatusCode.OK, await master.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<DecideResponse> DecideOkAsync(AuthHost host, AuthTokens tokens, object body)
    {
        using var response = await PlaybackHarness.SendDecideAsync(host, tokens, body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!;
    }

    /// <summary>The <c>{rev}</c> segment of <c>api/v1/stream/{sessionId}/{st}/{rev}/master.m3u8</c>.</summary>
    private static string RevisionOf(string streamUrl) => streamUrl.Split('/')[^2];

    private static async Task<PlaybackSession> StoredAsync(AuthHost host, Guid sessionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct);
    }

    private static async Task<Guid> VideoStreamAsync(AuthHost host, Guid fileId, int index)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.MediaStreams.AsNoTracking().Where(s => s.MediaFileId == fileId && s.Index == index).Select(s => s.Id).SingleAsync(Ct);
    }

    /// <summary>The second version of <see cref="PlaybackHarness.AddMovieAsync"/> gets video, a default English and a German audio track.</summary>
    private static async Task<(Guid VersionId, Guid German)> AddTracksToOtherVersionAsync(AuthHost host, PlaybackMedia media)
    {
        await using var db = await host.DbAsync(Ct);
        var file = await db.MediaFiles.AsNoTracking().SingleAsync(f => f.Id == media.OtherFileId, Ct);
        var german = new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Language = "ger" };
        db.AddRange(
            new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" },
            new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Language = "eng", IsDefault = true },
            german);
        await db.SaveChangesAsync(Ct);
        return (file.MediaVersionId, german.Id);
    }
}
