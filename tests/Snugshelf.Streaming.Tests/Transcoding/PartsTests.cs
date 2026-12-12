using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Subtitles;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>Mehrteilige Versionen (D88): Zeitachse der Teile, Concat-Liste, Kommandozeile, zusammengeführte Untertitel, abweichendes Video und Bild-Untertitel je Teil (Nachzug), abweichendes Audio und VobSub-.idx (Nachzug 2).</summary>
public sealed class PartsTests
{
    [Fact]
    public void Keyframes_of_parts_follow_each_other_without_their_own_start_time()
    {
        var timeline = KeyframeList.Concat([
            new KeyframeList(0, 20, [0, 6, 12, 18]),
            new KeyframeList(1.4, 15, [1.4, 7.4, 13.4]),
        ]);
        Assert.Equal(0, timeline.StartTime);
        Assert.Equal(35, timeline.Duration, 6);
        Assert.Equal([0, 6, 12, 18, 20, 26, 32], timeline.Keyframes.Select(k => Math.Round(k, 6)));

        var plan = HlsPlan.ForCopy(timeline);
        Assert.Equal(35, plan.Segments.Sum(s => s.Duration), 6);
        // Teil 2 beginnt mit einem Keyframe, also mit einem Fragment (die Segmentgrenze folgt der 6-s-Regel, D86).
        Assert.Equal(20, plan.FragmentStart(4), 6);
    }

    [Fact]
    public void Concat_list_quotes_paths_and_gives_each_duration()
    {
        var list = ConcatList.Build([("/media/It's (2017) - cd1.mkv", 2520.5), ("/media/b.mkv", 1800)]);
        Assert.Equal("ffconcat version 1.0\nfile '/media/It'\\''s (2017) - cd1.mkv'\nduration 2520.5\nfile '/media/b.mkv'\nduration 1800\n", list);
    }

    [Fact]
    public void Concat_list_of_subtitles_starts_each_file_at_the_start_of_its_video_part() =>
        Assert.Equal("ffconcat version 1.0\nfile '/m/a.sub'\ninpoint 0\nduration 20.5\nfile '/m/b.sub'\ninpoint 1.4\nduration 10\n",
            ConcatList.Build([("/m/a.sub", 20.5), ("/m/b.sub", 10)], [0, 1.4]));

    [Fact]
    public void Concat_input_reads_the_list_with_the_concat_demuxer()
    {
        var decision = new PlaybackDecision(PlaybackMode.Remux, [], Guid.NewGuid(), Guid.NewGuid(), null, false, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac);
        var job = new HlsJob("/transcode/s/parts.ffconcat", "/transcode/s", HlsPlan.ForCopy(new KeyframeList(0, 60, [0, 6, 12])), 0, decision, 0, 1, "copy",
            ConcatInput: true);
        var text = string.Join(' ', HlsCommand.Build(job));
        Assert.Contains("-f concat -safe 0 -i /transcode/s/parts.ffconcat", text, StringComparison.Ordinal);
        Assert.DoesNotContain("-f concat", string.Join(' ', HlsCommand.Build(job with { ConcatInput = false })), StringComparison.Ordinal);
        // Copy from segment 2 pre-rolls fragment 1 (6 to 12 s): seek through the list between both keyframes, numbering stays.
        var seek = string.Join(' ', HlsCommand.Build(job with { StartSegment = 2 }));
        Assert.Contains("-ss 9 ", seek, StringComparison.Ordinal);
        Assert.Contains("-start_number 1", seek, StringComparison.Ordinal);
        Assert.Contains("-ss 9 ", string.Join(' ', HlsCommand.Build(job with { StartSegment = 2, ConcatInput = false })), StringComparison.Ordinal);
        Assert.Contains("-ss 6 ", string.Join(' ', HlsCommand.Build(job with { StartSegment = 1, VideoEncoder = "libx264", Decision = decision with
        {
            Mode = PlaybackMode.Transcode, VideoCopy = false,
        } })), StringComparison.Ordinal);
    }

    [Fact]
    public void Subtitles_of_parts_are_shifted_by_the_length_of_the_parts_before()
    {
        const string first = "WEBVTT\n\n00:00:01.000 --> 00:00:02.500\nHallo\n\nNOTE nichts\n";
        const string second = "WEBVTT\r\n\r\n1\r\n00:05.000 --> 00:06.000 align:start\r\nWelt\r\nzweite Zeile\r\n";
        var merged = PartSubtitles.Merge([(first, 0), (second, 3600.25)]);
        Assert.Equal("WEBVTT\n\n00:00:01.000 --> 00:00:02.500\nHallo\n\n1\n01:00:05.250 --> 01:00:06.250 align:start\nWelt\nzweite Zeile\n", merged);
    }

    [Fact]
    public void Parts_of_a_subtitle_take_the_counterpart_of_each_part()
    {
        var version = new MediaVersion();
        var cd1 = File(version, "/m/F - cd1.mkv", 1);
        var cd2 = File(version, "/m/F - cd2.mkv", 2);
        var embedded = Add(cd1, 2, MediaStreamType.Subtitle, "subrip", "ger");
        Add(cd2, 2, MediaStreamType.Subtitle, "subrip", "ger");
        var external = Add(cd1, 1000, MediaStreamType.Subtitle, "subrip", "eng", "/m/F - cd1.en.srt");
        Add(cd2, 1000, MediaStreamType.Subtitle, "subrip", "ger", "/m/F - cd2.de.srt");

        var parts = PartSubtitles.PartsOf(version, embedded);
        Assert.Equal(["/m/F - cd1.mkv", "/m/F - cd2.mkv"], parts.Select(p => p.Source!.Path));
        Assert.All(parts, p => Assert.Equal(2, p.Source!.StreamIndex));

        var onlyFirst = PartSubtitles.PartsOf(version, external);
        Assert.Equal("/m/F - cd1.en.srt", onlyFirst[0].Source!.Path);
        Assert.Null(onlyFirst[0].Source!.StreamIndex);
        Assert.Null(onlyFirst[1].Source);
        Assert.Equal("/m/F - cd2.mkv", onlyFirst[1].MediaPath);
    }

    [Fact]
    public void Video_of_parts_differs_only_with_known_other_size_profile_or_bit_depth()
    {
        var version = new MediaVersion();
        var cd1 = File(version, "/m/F - cd1.mkv", 1);
        var cd2 = File(version, "/m/F - cd2.mkv", 2);
        var first = Add(cd1, 0, MediaStreamType.Video, "h264", "und");
        var second = Add(cd2, 0, MediaStreamType.Video, "h264", "und");
        (first.Width, first.Height, first.Profile, first.BitDepth) = (1920, 1080, "High", 8);
        Assert.False(MediaParts.VideoDiffers(version));
        Assert.Null(MediaParts.Problem(version));

        (second.Width, second.Height) = (0, null);
        Assert.False(MediaParts.VideoDiffers(version));
        (second.Width, second.Height) = (1920, 1080);
        second.Profile = "high";
        Assert.False(MediaParts.VideoDiffers(version));

        (second.Width, second.Height) = (1280, 720);
        Assert.True(MediaParts.VideoDiffers(version));
        Assert.Null(MediaParts.Problem(version));
        Assert.Equal((1920, 1080), MediaParts.FrameSize(version, 0));
        (second.Width, second.Height) = (1920, 1080);
        second.Profile = "High 10";
        Assert.True(MediaParts.VideoDiffers(version));
        second.Profile = null;
        second.BitDepth = 10;
        Assert.True(MediaParts.VideoDiffers(version));
        Assert.False(MediaParts.VideoDiffers(new MediaVersion { Files = { cd1 } }));
    }

    [Fact]
    public void Transcode_of_differing_parts_scales_and_pads_to_one_frame_size()
    {
        var decision = new PlaybackDecision(PlaybackMode.Transcode, [], Guid.NewGuid(), Guid.NewGuid(), null, false, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac, VideoCopy: false, Resolution: "720p");
        var job = new HlsJob("/transcode/s/parts.ffconcat", "/transcode/s", HlsPlan.ForTranscode(0, 60), 0, decision, 0, 1, "libx264",
            SourceHeight: 1080, ConcatInput: true, FrameSize: (1920, 1080));
        string Filter(HlsJob j)
        {
            var args = HlsCommand.Build(j).ToList();
            return args[args.IndexOf("-filter_complex") + 1];
        }
        Assert.Equal("[0:0]scale=1280:720:force_original_aspect_ratio=decrease,pad=1280:720:-1:-1,setsar=1,format=yuv420p[v]", Filter(job));
        Assert.Equal("[0:0]scale=720:406:force_original_aspect_ratio=decrease,pad=720:406:-1:-1,setsar=1,format=yuv420p[v]",
            Filter(job with { FrameSize = (720, 405), Decision = decision with { Resolution = null } }));
        Assert.Equal("[0:0]scale=-2:720,format=yuv420p[v]", Filter(job with { FrameSize = null }));
    }

    [Fact]
    public void External_image_subtitles_of_parts_are_a_second_concat_input()
    {
        var decision = new PlaybackDecision(PlaybackMode.Transcode, [], Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac, VideoCopy: false);
        var job = new HlsJob("/transcode/s/parts.ffconcat", "/transcode/s", HlsPlan.ForTranscode(0, 120), 8, decision, 0, 1, "libx264",
            new BurnSubtitle(true, "/transcode/s/subtitles.ffconcat", 0, Concat: true), ConcatInput: true);
        var args = HlsCommand.Build(job).ToList();
        var text = string.Join(' ', args);
        // Video ab 48 s, das Untertitel-Input 30 s davor, damit der dort laufende Untertitel nicht fehlt.
        Assert.Contains("-ss 48 -readrate", text, StringComparison.Ordinal);
        Assert.Contains("-ss 18 -f concat -safe 0 -i /transcode/s/subtitles.ffconcat", text, StringComparison.Ordinal);
        Assert.StartsWith("[0:0][1:0]overlay=eof_action=pass,", args[args.IndexOf("-filter_complex") + 1], StringComparison.Ordinal);
        var single = string.Join(' ', HlsCommand.Build(job with { Burn = new BurnSubtitle(true, "/m/F - cd1.sub", 0) }));
        Assert.Contains("-ss 18 -i /m/F - cd1.sub", single, StringComparison.Ordinal);
        Assert.DoesNotContain("-ss", string.Join(' ', HlsCommand.Build(job with { StartSegment = 4 })).Split("-i /transcode/s/parts.ffconcat")[1],
            StringComparison.Ordinal);
    }

    [Fact]
    public void Concat_list_of_vobsub_index_files_has_no_inpoint() =>
        Assert.Equal("ffconcat version 1.0\nfile '/m/a.idx'\nduration 20.5\nfile '/m/b.sub'\ninpoint 1.4\nduration 10\n",
            ConcatList.Build([("/m/a.idx", 20.5), ("/m/b.sub", 10)], [null, 1.4]));

    [Fact]
    public void Audio_of_parts_differs_only_with_known_other_channels_or_sample_rate()
    {
        var version = new MediaVersion();
        var cd1 = File(version, "/m/F - cd1.avi", 1);
        var cd2 = File(version, "/m/F - cd2.avi", 2);
        Add(cd1, 0, MediaStreamType.Video, "mpeg4", "und");
        Add(cd2, 0, MediaStreamType.Video, "mpeg4", "und");
        var first = Add(cd1, 1, MediaStreamType.Audio, "ac3", "ger");
        var second = Add(cd2, 1, MediaStreamType.Audio, "ac3", "ger");
        (first.Channels, first.SampleRate) = (2, 48_000);
        Assert.False(MediaParts.AudioDiffers(version, first));

        (second.Channels, second.SampleRate) = (null, 0);
        Assert.False(MediaParts.AudioDiffers(version, first));
        (second.Channels, second.SampleRate) = (2, 48_000);
        Assert.False(MediaParts.AudioDiffers(version, first));
        second.Channels = 6;
        Assert.True(MediaParts.AudioDiffers(version, first));
        // AC3 trägt Kanäle und Rate in jedem Frame: abspielbar, Audio wird neu kodiert.
        Assert.Null(MediaParts.Problem(version));
        (second.Channels, second.SampleRate) = (2, 44_100);
        Assert.True(MediaParts.AudioDiffers(version, first));
        Assert.False(MediaParts.AudioDiffers(new MediaVersion { Files = { cd1 } }, first));

        // AAC hängt an der Extradata von Teil 1: Teil 2 dekodiert nicht, die Version ist nicht abspielbar.
        (first.Codec, second.Codec) = ("aac", "aac");
        Assert.Equal(PlaybackErrors.PartsIncompatible, MediaParts.Problem(version));
        second.SampleRate = 48_000;
        Assert.Null(MediaParts.Problem(version));
    }

    [Fact]
    public void Audio_of_differing_parts_is_encoded_with_a_fixed_sample_rate()
    {
        var decision = new PlaybackDecision(PlaybackMode.Remux, [], Guid.NewGuid(), Guid.NewGuid(), null, false, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac, AudioCopy: false, AudioChannels: 2);
        var job = new HlsJob("/transcode/s/parts.ffconcat", "/transcode/s", HlsPlan.ForCopy(new KeyframeList(0, 60, [0, 6, 12])), 0, decision, 0, 1, "copy",
            ConcatInput: true, AudioSampleRate: 44_100);
        var text = string.Join(' ', HlsCommand.Build(job));
        Assert.Contains("-c:v copy", text, StringComparison.Ordinal);
        Assert.Contains("-c:a aac -b:a 192000 -af pan=stereo|FL<FC+0.707*FL+0.5*SL+0.5*BL|FR<FC+0.707*FR+0.5*SR+0.5*BR -ar 44100", text, StringComparison.Ordinal);
        Assert.DoesNotContain("-ar", string.Join(' ', HlsCommand.Build(job with { AudioSampleRate = null })), StringComparison.Ordinal);
    }

    [Fact]
    public void External_image_subtitle_overlays_its_stream_in_the_file()
    {
        var decision = new PlaybackDecision(PlaybackMode.Transcode, [], Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac, VideoCopy: false);
        var job = new HlsJob("/m/F.mkv", "/transcode/s", HlsPlan.ForTranscode(0, 120), 0, decision, 0, 1, "libx264",
            new BurnSubtitle(true, "/m/F.idx", 1));
        var args = HlsCommand.Build(job).ToList();
        Assert.StartsWith("[0:0][1:1]overlay=eof_action=pass,", args[args.IndexOf("-filter_complex") + 1], StringComparison.Ordinal);
    }

    private static MediaFile File(MediaVersion version, string path, int part)
    {
        var file = new MediaFile { MediaVersionId = version.Id, Path = path, PartNumber = part };
        version.Files.Add(file);
        return file;
    }

    private static MediaStream Add(MediaFile file, int index, MediaStreamType type, string codec, string language, string? external = null)
    {
        var stream = new MediaStream { MediaFileId = file.Id, Index = index, Type = type, Codec = codec, Language = language, ExternalPath = external };
        file.Streams.Add(stream);
        return stream;
    }
}
