using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Decision;

namespace Snugshelf.Streaming.Tests.Decision;

public sealed class CarriedTracksTests
{
    private static readonly DeviceProfile Browser = new(
        ["mp4", MediaContainers.HlsFmp4], [new VideoCodecProfile(VideoCodecs.H264)], [new AudioCodecProfile(AudioCodecs.Aac, 2)]);

    [Fact]
    public void Carried_tracks_decide_like_named_ones_but_are_not_remembered_at_the_series()
    {
        var (version, japanese, german) = Episode();
        var context = Context(new ShowPlaybackPrefs(Guid.CreateVersion7(), "eng", SubtitleMode.Off));
        var carried = new PlaybackDecisionInput(context, version, Browser, japanese.Id, german.Id, AudioCarried: true, SubtitleCarried: true);
        var decider = new PlaybackDecider();

        var decision = decider.Decide(carried);

        Assert.Equal((japanese.Id, german.Id), (decision.AudioStreamId, decision.SubtitleStreamId));
        Assert.Null(decider.ShowPrefsFor(carried.Requested(), decision));
        Assert.Equal(new ShowPrefsChange("jpn", SubtitleMode.Always, "ger"), decider.ShowPrefsFor(carried with { AudioCarried = false, SubtitleCarried = false }, decision));
    }

    [Fact]
    public void Requested_keeps_named_values_and_drops_a_carried_subtitle_off()
    {
        var (version, japanese, _) = Episode();
        var input = new PlaybackDecisionInput(Context(null), version, Browser, japanese.Id, null, SubtitleOff: true, SubtitleCarried: true);

        var requested = input.Requested();

        Assert.Equal((japanese.Id, (Guid?)null, false, false, false),
            (requested.AudioStreamId, requested.SubtitleStreamId, requested.SubtitleOff, requested.AudioCarried, requested.SubtitleCarried));
    }

    private static PlaybackContext Context(ShowPlaybackPrefs? show) => new(
        new User { Name = "viewer", NameKey = "viewer" }, new Device { Name = "test", Platform = "web" }, false, null, PlaybackPrefs.Empty, show,
        TranscodeCapabilities.Software);

    private static (MediaVersion Version, MediaStream Japanese, MediaStream German) Episode()
    {
        var version = new MediaVersion { Container = "mp4", Height = 720 };
        var file = new MediaFile { MediaVersionId = version.Id, Path = "/media/episode.mp4", MTime = DateTimeOffset.UnixEpoch };
        version.Files.Add(file);
        var japanese = new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "jpn" };
        var german = new MediaStream { MediaFileId = file.Id, Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "ger" };
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng", IsDefault = true });
        file.Streams.Add(japanese);
        file.Streams.Add(german);
        return (version, japanese, german);
    }
}
