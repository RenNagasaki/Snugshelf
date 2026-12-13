using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Decision;

namespace Snugshelf.Streaming.Tests.Decision;

public sealed class ForcedTranscodeTests
{
    private static readonly DeviceProfile Browser = new(
        ["mp4", MediaContainers.HlsFmp4], [new VideoCodecProfile(VideoCodecs.H264)], [new AudioCodecProfile(AudioCodecs.Aac, 2)]);

    [Fact]
    public void A_direct_play_input_with_the_decode_error_fallback_transcodes_the_video_and_keeps_the_tracks()
    {
        var (version, english, japanese) = Movie();
        var decider = new PlaybackDecider();
        var input = new PlaybackDecisionInput(Context(null), version, Browser, null, null);

        var unforced = decider.Decide(input);
        var forced = decider.Decide(input with { Fallback = PlaybackFallback.DecodeError });

        Assert.Equal((PlaybackMode.DirectPlay, (PlaybackFallback?)null), (unforced.Mode, unforced.Fallback));
        Assert.DoesNotContain("fallback", PlaybackJson.Serialize(unforced), StringComparison.Ordinal);
        Assert.Equal(PlaybackMode.Transcode, forced.Mode);
        Assert.Equal([PlaybackReasons.ClientDecodeError], forced.Reasons);
        Assert.Equal(PlaybackFallback.DecodeError, forced.Fallback);
        Assert.Equal((false, VideoCodecs.H264, MediaContainers.HlsFmp4), (forced.VideoCopy, forced.VideoCodec, forced.Container));
        Assert.Equal((english.Id, true, AudioCodecs.Aac), (forced.AudioStreamId, forced.AudioCopy, forced.AudioCodec));

        var withJapanese = decider.Decide(input with { AudioStreamId = japanese.Id, Fallback = PlaybackFallback.DecodeError });
        Assert.Equal(japanese.Id, withJapanese.AudioStreamId);
        Assert.Equal([PlaybackReasons.AudioTrackNotDefault, PlaybackReasons.ClientDecodeError], withJapanese.Reasons);
    }

    [Fact]
    public void A_forced_transcode_still_applies_the_bitrate_and_resolution_caps()
    {
        var (version, _, _) = Movie();
        var capped = Browser with { MaxResolution = MaxQualities.P720 };
        var input = new PlaybackDecisionInput(Context(4_000_000), version, capped, null, null, Fallback: PlaybackFallback.DecodeError);

        var decision = new PlaybackDecider().Decide(input);

        Assert.Equal((PlaybackMode.Transcode, 4_000_000L, "720p"), (decision.Mode, decision.MaxBitrate, decision.Resolution));
        Assert.Equal([PlaybackReasons.BitrateExceeded, PlaybackReasons.ResolutionExceeded, PlaybackReasons.ClientDecodeError], decision.Reasons);
    }

    private static PlaybackContext Context(long? maxBitrate) => new(
        new User { Name = "viewer", NameKey = "viewer" }, new Device { Name = "test", Platform = "web" }, false, maxBitrate, PlaybackPrefs.Empty, null,
        TranscodeCapabilities.Software);

    private static (MediaVersion Version, MediaStream English, MediaStream Japanese) Movie()
    {
        var version = new MediaVersion { Container = "mp4", Height = 1080, Bitrate = 8_000_000 };
        var file = new MediaFile { MediaVersionId = version.Id, Path = "/media/movie.mp4", MTime = DateTimeOffset.UnixEpoch };
        version.Files.Add(file);
        var english = new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng", IsDefault = true };
        var japanese = new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "jpn" };
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
        file.Streams.Add(english);
        file.Streams.Add(japanese);
        return (version, english, japanese);
    }
}
