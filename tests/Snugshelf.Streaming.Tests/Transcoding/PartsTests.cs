using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Subtitles;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>Mehrteilige Versionen (D88): Zeitachse der Teile, Concat-Liste, Kommandozeile, zusammengeführte Untertitel.</summary>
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
    public void Concat_input_reads_the_list_with_the_concat_demuxer()
    {
        var decision = new PlaybackDecision(PlaybackMode.Remux, [], Guid.NewGuid(), Guid.NewGuid(), null, false, MediaContainers.HlsFmp4,
            VideoCodecs.H264, AudioCodecs.Aac);
        var job = new HlsJob("/transcode/s/parts.ffconcat", "/transcode/s", HlsPlan.ForCopy(new KeyframeList(0, 60, [0, 6, 12])), 0, decision, 0, 1, "copy",
            ConcatInput: true);
        var text = string.Join(' ', HlsCommand.Build(job));
        Assert.Contains("-f concat -safe 0 -i /transcode/s/parts.ffconcat", text, StringComparison.Ordinal);
        Assert.DoesNotContain("-f concat", string.Join(' ', HlsCommand.Build(job with { ConcatInput = false })), StringComparison.Ordinal);
        // Seek bei Copy über die Liste mitten zwischen zwei Keyframes (Fragment 1 von 6 bis 12 s), Fragmentnummer bleibt.
        var seek = string.Join(' ', HlsCommand.Build(job with { StartSegment = 1 }));
        Assert.Contains("-ss 9 ", seek, StringComparison.Ordinal);
        Assert.Contains("-start_number 1", seek, StringComparison.Ordinal);
        Assert.Contains("-ss 6 ", string.Join(' ', HlsCommand.Build(job with { StartSegment = 1, ConcatInput = false })), StringComparison.Ordinal);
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
