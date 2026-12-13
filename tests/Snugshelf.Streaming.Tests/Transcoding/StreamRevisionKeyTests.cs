using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

public sealed class StreamRevisionKeyTests
{
    private static readonly Guid Video = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Audio = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid OtherAudio = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Subtitle = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly Guid OtherSubtitle = Guid.Parse("00000000-0000-0000-0000-000000000005");

    private static readonly PlaybackDecision Remux = new(PlaybackMode.Remux, [PlaybackReasons.ContainerUnsupported], Video, Audio, null, Burn: false,
        Container: MediaContainers.HlsFmp4, VideoCodec: VideoCodecs.H264, AudioCodec: AudioCodecs.Aac, Resolution: "1080p");

    [Fact]
    public void A_subtitle_beside_the_stream_changes_neither_key_nor_revision()
    {
        var withSubtitle = Remux with { SubtitleStreamId = Subtitle };
        var withOther = Remux with { SubtitleStreamId = OtherSubtitle };

        Assert.Equal(StreamRevision.DecisionKey(Remux), StreamRevision.DecisionKey(withSubtitle));
        Assert.Equal(StreamRevision.DecisionKey(Remux), StreamRevision.DecisionKey(withOther));
        Assert.Equal(StreamRevision.Of(Remux), StreamRevision.Of(withOther));
    }

    public static TheoryData<string, PlaybackDecision> StreamChanges => new()
    {
        { "audio", Remux with { AudioStreamId = OtherAudio } },
        { "burned subtitle", Remux with { SubtitleStreamId = Subtitle, Burn = true, VideoCopy = false } },
        { "resolution", Remux with { Resolution = "720p" } },
        { "mode", Remux with { Mode = PlaybackMode.Transcode, VideoCopy = false, AudioCopy = false } },
    };

    [Theory]
    [MemberData(nameof(StreamChanges))]
    public void A_stream_change_changes_key_and_revision(string change, PlaybackDecision changed)
    {
        Assert.False(StreamRevision.DecisionKey(Remux) == StreamRevision.DecisionKey(changed), change);
        Assert.False(StreamRevision.Of(Remux) == StreamRevision.Of(changed), change);
    }

    [Fact]
    public void Switching_between_two_burned_subtitles_changes_the_revision()
    {
        var first = Remux with { SubtitleStreamId = Subtitle, Burn = true, VideoCopy = false };
        var second = first with { SubtitleStreamId = OtherSubtitle };

        Assert.NotEqual(StreamRevision.Of(first), StreamRevision.Of(second));
    }

    [Fact]
    public void Revision_is_twelve_lowercase_hex_characters_and_stable()
    {
        var revision = StreamRevision.Of(Remux);

        Assert.Matches("^[0-9a-f]{12}$", revision);
        Assert.Equal(revision, StreamRevision.Of(Remux with { Reasons = [PlaybackReasons.ContainerUnsupported] }));
    }

    [Fact]
    public void File_of_the_current_revision_is_the_path_after_it()
    {
        var revision = StreamRevision.Of(Remux);

        Assert.Equal("master.m3u8", StreamRevision.FileOf($"{revision}/master.m3u8", Remux));
        Assert.Equal("12.m4s", StreamRevision.FileOf($"{revision}/12.m4s", Remux with { SubtitleStreamId = Subtitle }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("master.m3u8")]
    [InlineData("000000000000/master.m3u8")]
    [InlineData("0123456789abcdef/master.m3u8")]
    public void Another_or_missing_revision_has_no_file(string? path) =>
        Assert.Null(StreamRevision.FileOf(path, Remux));

    [Fact]
    public void Revision_without_a_file_has_no_file() =>
        Assert.Null(StreamRevision.FileOf(StreamRevision.Of(Remux) + "/", Remux));

    // Written by the code before the forced-transcode marker (D157 (10)); stored sessions keep this text and its revision.
    private const string StoredRemuxJson = "{\"mode\":\"remux\",\"reasons\":[\"container_unsupported\"],"
        + "\"videoStreamId\":\"00000000-0000-0000-0000-000000000001\",\"audioStreamId\":\"00000000-0000-0000-0000-000000000002\","
        + "\"burn\":false,\"container\":\"hls-fmp4\",\"videoCodec\":\"h264\",\"audioCodec\":\"aac\",\"resolution\":\"1080p\","
        + "\"videoCopy\":true,\"audioCopy\":true}";

    [Fact]
    public void A_stored_decision_without_the_forced_marker_keeps_its_text_and_revision()
    {
        var stored = PlaybackJson.ReadDecision(StoredRemuxJson)!;

        Assert.Null(stored.Fallback);
        Assert.Equal(Remux, stored with { Reasons = Remux.Reasons });
        Assert.Equal(StoredRemuxJson, PlaybackJson.Serialize(stored));
        Assert.Equal(StoredRemuxJson, StreamRevision.DecisionKey(stored));
        Assert.Equal("16e578556b0c", StreamRevision.Of(stored));
    }

    [Fact]
    public void The_forced_marker_is_part_of_key_and_revision()
    {
        var forced = Remux with { Mode = PlaybackMode.Transcode, VideoCopy = false, Fallback = PlaybackFallback.DecodeError };
        var unforced = forced with { Fallback = null };

        Assert.EndsWith(",\"fallback\":\"decodeError\"}", StreamRevision.DecisionKey(forced), StringComparison.Ordinal);
        Assert.NotEqual(StreamRevision.Of(unforced), StreamRevision.Of(forced));
        Assert.Equal(PlaybackFallback.DecodeError, PlaybackJson.ReadDecision(PlaybackJson.Serialize(forced))!.Fallback);
    }

    [Fact]
    public void Old_revision_after_an_audio_change_has_no_file()
    {
        var old = StreamRevision.Of(Remux);

        Assert.Null(StreamRevision.FileOf($"{old}/main.m3u8", Remux with { AudioStreamId = OtherAudio }));
    }
}
