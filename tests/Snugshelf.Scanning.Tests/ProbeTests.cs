using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Tests;

/// <summary>ffprobe-Analyse (ARCHITECTURE §5 Schritt 3): Abbildung der JSON-Ausgabe und ein echter Lauf auf einer kleinen Datei.</summary>
public class ProbeTests
{
    [Fact]
    public void Output_maps_versions_and_streams()
    {
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 3840, "height": 2160, "color_transfer": "smpte2084",
              "disposition": { "default": 1, "forced": 0, "attached_pic": 0 } },
            { "index": 1, "codec_name": "eac3", "codec_type": "audio", "channels": 6,
              "disposition": { "default": 1, "forced": 0 }, "tags": { "language": "ger", "title": "Deutsch DD+" } },
            { "index": 2, "codec_name": "subrip", "codec_type": "subtitle",
              "disposition": { "default": 0, "forced": 1 }, "tags": { "LANGUAGE": "und" } },
            { "index": 3, "codec_name": "mjpeg", "codec_type": "video", "disposition": { "attached_pic": 1 } },
            { "index": 4, "codec_name": "ttf", "codec_type": "attachment" }
          ],
          "format": { "format_name": "matroska,webm", "duration": "5400.250000", "bit_rate": "25000000" }
        }
        """;
        var result = FfprobeOutput.Parse(json, "/media/Movie (2010)/Movie (2010).MKV");

        Assert.NotNull(result);
        Assert.Equal(("mkv", 25_000_000L, 3840, 2160, "HDR10"), (result.Container, result.Bitrate, result.Width, result.Height, result.VideoRange));
        Assert.Equal(TimeSpan.FromSeconds(5400.25), result.Runtime);
        Assert.Equal(
            [
                new ProbedStream(0, MediaStreamType.Video, "hevc", null, null, null, true, false, Width: 3840, Height: 2160),
                new ProbedStream(1, MediaStreamType.Audio, "eac3", "ger", "Deutsch DD+", 6, true, false),
                new ProbedStream(2, MediaStreamType.Subtitle, "subrip", null, null, null, false, true),
            ],
            result.Streams);
    }

    [Theory]
    [InlineData("""{ "codec_type": "video", "color_transfer": "arib-std-b67" }""", "HLG")]
    [InlineData("""{ "codec_type": "video", "color_transfer": "bt709" }""", "SDR")]
    [InlineData("""{ "codec_type": "video", "color_transfer": "smpte2084", "side_data_list": [ { "side_data_type": "DOVI configuration record" } ] }""", "DV")]
    public void Video_range_follows_transfer_and_dolby_vision_side_data(string stream, string expected)
    {
        Assert.Equal(expected, FfprobeOutput.Parse($$"""{ "streams": [ {{stream}} ], "format": {} }""", "a.mkv")!.VideoRange);
    }

    /// <summary>Profil, Level und Bittiefe der Videospur (M3 Welle 0b, B-4), Bittiefe auch aus <c>pix_fmt</c>.</summary>
    [Theory]
    [InlineData("""{ "codec_type": "video", "codec_name": "h264", "profile": "High 10", "level": 41, "pix_fmt": "yuv420p10le" }""", "High 10", 41, 10)]
    [InlineData("""{ "codec_type": "video", "codec_name": "hevc", "profile": "Main 10", "level": 153, "bits_per_raw_sample": "10" }""", "Main 10", 153, 10)]
    [InlineData("""{ "codec_type": "video", "codec_name": "h264", "profile": "High", "level": -99, "pix_fmt": "yuv420p" }""", "High", null, 8)]
    public void Video_profile_level_and_bit_depth_are_read(string stream, string profile, int? level, int bitDepth)
    {
        var video = Assert.Single(FfprobeOutput.Parse($$"""{ "streams": [ {{stream}} ], "format": {} }""", "a.mkv")!.Streams);
        Assert.Equal((profile, level, (int?)bitDepth), (video.Profile, video.Level, video.BitDepth));
    }

    /// <summary>Bildrate der Videospur (D89) aus <c>avg_frame_rate</c>, sonst <c>r_frame_rate</c>, <c>0/0</c> = unbekannt.</summary>
    [Theory]
    [InlineData("""{ "codec_type": "video", "avg_frame_rate": "25/1", "r_frame_rate": "50/1" }""", 25d)]
    [InlineData("""{ "codec_type": "video", "avg_frame_rate": "0/0", "r_frame_rate": "24000/1001" }""", 24000d / 1001)]
    [InlineData("""{ "codec_type": "video", "avg_frame_rate": "0/0", "r_frame_rate": "0/0" }""", null)]
    [InlineData("""{ "codec_type": "audio", "avg_frame_rate": "25/1" }""", null)]
    public void Frame_rate_is_read_for_video_only(string stream, double? expected)
    {
        var parsed = Assert.Single(FfprobeOutput.Parse($$"""{ "streams": [ {{stream}} ], "format": {} }""", "a.mkv")!.Streams);
        Assert.Equal(expected, parsed.FrameRate);
    }

    [Fact]
    public void Audio_has_no_video_details()
    {
        var audio = Assert.Single(FfprobeOutput.Parse("""{ "streams": [ { "codec_type": "audio", "codec_name": "aac", "profile": "LC" } ], "format": {} }""", "a.mkv")!.Streams);
        Assert.Equal((null, null, null), (audio.Profile, audio.Level, audio.BitDepth));
    }

    [Fact]
    public void Broken_output_is_no_result()
    {
        Assert.Null(FfprobeOutput.Parse("not json", "a.mkv"));
        Assert.Null(FfprobeOutput.Parse("[]", "a.mkv"));
    }

    /// <summary>Echter Lauf. In der CI aus jellyfin-ffmpeg (.test-server), lokal aus dem PATH.</summary>
    [Fact]
    public async Task Real_ffprobe_reads_the_sample_file()
    {
        if (FfprobeMediaProbe.Locate() is null)
            Assert.Skip("ffprobe is not installed.");
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "probe-sample.mkv");

        var result = await new FfprobeMediaProbe(NullLogger<FfprobeMediaProbe>.Instance).ProbeAsync(path, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(("mkv", 64, 48, "SDR"), (result.Container, result.Width, result.Height, result.VideoRange));
        Assert.Equal([MediaStreamType.Video, MediaStreamType.Audio], result.Streams.Select(s => s.Type));
        var audio = result.Streams[1];
        Assert.Equal(("aac", "ger", "Deutsch", true), (audio.Codec, audio.Language, audio.Title, audio.IsDefault));
        Assert.InRange(result.Runtime!.Value.TotalSeconds, 0.5, 2);
    }

    [Fact]
    public async Task Unreadable_file_gives_no_result()
    {
        if (FfprobeMediaProbe.Locate() is null)
            Assert.Skip("ffprobe is not installed.");
        var path = Path.Combine(Path.GetTempPath(), "snugshelf-probe-" + Guid.NewGuid().ToString("N") + ".mkv");
        await File.WriteAllTextAsync(path, "not a video", TestContext.Current.CancellationToken);
        try
        {
            Assert.Null(await new FfprobeMediaProbe(NullLogger<FfprobeMediaProbe>.Instance).ProbeAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
