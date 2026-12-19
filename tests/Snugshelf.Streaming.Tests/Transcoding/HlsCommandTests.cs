using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>Kommandozeile von FFmpeg (<see cref="HlsCommand"/>): Zeitstempel, Seek, Encoder, Filter, Maskierung.</summary>
public sealed class HlsCommandTests
{
    private static readonly PlaybackDecision Remux = new(PlaybackMode.Remux, [], Guid.NewGuid(), Guid.NewGuid(), null, false, MediaContainers.HlsFmp4,
        VideoCodecs.H264, AudioCodecs.Aac);

    private static readonly PlaybackDecision Transcode = Remux with
    {
        Mode = PlaybackMode.Transcode, VideoCopy = false, AudioCopy = false, MaxBitrate = 4_000_000, Resolution = "720p", AudioChannels = 2,
    };

    private static HlsJob Job(PlaybackDecision decision, string encoder, int start = 0, BurnSubtitle? burn = null, bool hdr = false,
        int sourceHeight = 1080, bool hardwareDecode = false) =>
        new("/media/a b.mkv", "/transcode/s", decision.VideoCopy ? HlsPlan.ForCopy(new KeyframeList(0, 60, [0, 2, 4, 6, 8, 10, 12, 14, 16]))
            : HlsPlan.ForTranscode(0, 60), start, decision, 0, 1, encoder, burn, hdr, sourceHeight,
            Filters: new HashSet<string> { "tonemapx", "subtitles" }, Threads: 2, HardwareDecode: hardwareDecode);

    [Fact]
    public void Remux_copies_with_source_timestamps_and_seeks_to_the_pre_roll_keyframe()
    {
        var args = HlsCommand.Build(Job(Remux, "copy", start: 2));
        var text = string.Join(' ', args);
        // Segment 2 starts at fragment 6 (12 s), the run pre-rolls fragment 5 (10 s). Seek between keyframe 10 and 12:
        // fftools seeks 3/23 s early for B-frame sources and copy starts at the keyframe before.
        Assert.Contains("-copyts -ss 11 -readrate 2 -readrate_initial_burst 30 -i /media/a b.mkv", text, StringComparison.Ordinal);
        Assert.Contains("-map 0:0 -map 0:1", text, StringComparison.Ordinal);
        Assert.Contains("-c:v copy", text, StringComparison.Ordinal);
        Assert.Contains("-c:a copy", text, StringComparison.Ordinal);
        Assert.Contains("-output_ts_offset 1", text, StringComparison.Ordinal);
        Assert.Contains("-hls_time 0", text, StringComparison.Ordinal);
        Assert.Equal("movflags=+frag_discont+skip_sidx:use_editlist=0:avoid_negative_ts=disabled", args[args.ToList().IndexOf("-hls_segment_options") + 1]);
        Assert.Contains("-start_number 5", text, StringComparison.Ordinal);
        Assert.Equal("2", args[args.ToList().IndexOf("-threads") + 1]);
        Assert.DoesNotContain(args, a => a.Contains("://", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_a_copy_run_inside_the_file_pre_rolls_one_fragment()
    {
        Assert.Equal(0, HlsCommand.FirstWrittenFragment(Job(Remux, "copy")));
        Assert.Equal(2, HlsCommand.FirstWrittenFragment(Job(Remux, "copy", start: 1)));
        Assert.Equal(5, HlsCommand.FirstWrittenFragment(Job(Remux, "copy", start: 2)));
        var transcode = HlsCommand.Build(Job(Transcode, "libx264", start: 2));
        Assert.Equal(2, HlsCommand.FirstWrittenFragment(Job(Transcode, "libx264", start: 2)));
        Assert.Equal("2", transcode[transcode.ToList().IndexOf("-start_number") + 1]);
        Assert.Equal("12", transcode[transcode.ToList().IndexOf("-ss") + 1]);
    }

    [Fact]
    public void Transcode_forces_keyframes_at_the_boundaries_scales_and_limits_the_bitrate()
    {
        var args = HlsCommand.Build(Job(Transcode, "libx264", start: 3)).ToList();
        Assert.Equal("18,24,30,36,42,48,54", args[args.IndexOf("-force_key_frames") + 1]);
        Assert.Equal("[0:0]scale=-2:720,format=yuv420p[v]", args[args.IndexOf("-filter_complex") + 1]);
        Assert.Equal("3808000", args[args.IndexOf("-b:v") + 1]);
        Assert.Equal("aac", args[args.IndexOf("-c:a") + 1]);
        Assert.Contains("-sc_threshold", args);
    }

    [Fact]
    public void A_stereo_target_downmixes_with_the_dialog_formula_and_no_ac()
    {
        var args = HlsCommand.Build(Job(Transcode, "libx264")).ToList();

        Assert.Equal("pan=stereo|FL<FC+0.707*FL+0.5*SL+0.5*BL|FR<FC+0.707*FR+0.5*SR+0.5*BR", args[args.IndexOf("-af") + 1]);
        Assert.DoesNotContain("-ac", args);
        Assert.Equal(["-c:a", "aac", "-b:a", "192000", "-af"], args.Skip(args.IndexOf("-c:a")).Take(5));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void A_multichannel_target_keeps_ac_and_no_downmix_filter(int channels)
    {
        var args = HlsCommand.Build(Job(Transcode with { AudioChannels = channels }, "libx264")).ToList();

        Assert.Equal(channels.ToString(System.Globalization.CultureInfo.InvariantCulture), args[args.IndexOf("-ac") + 1]);
        Assert.Equal("384000", args[args.IndexOf("-b:a") + 1]);
        Assert.DoesNotContain("-af", args);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Every_audio_output_drops_packets_before_source_time_zero(bool transcode, bool audioCopy)
    {
        var decision = (transcode ? Transcode : Remux) with { AudioCopy = audioCopy };
        var args = HlsCommand.Build(Job(decision, transcode ? "libx264" : "copy")).ToList();

        var bsf = args.IndexOf("-bsf:a");
        Assert.Equal("noise=drop=lt(pts\\,0)", args[bsf + 1]);
        Assert.Equal(1, args.Count(a => a == "-bsf:a"));
        Assert.True(bsf > args.IndexOf("-c:a") && bsf < args.IndexOf("-f", args.IndexOf("-c:a")), "the filter belongs to the audio output options");
    }

    [Fact]
    public void Without_audio_there_is_no_audio_filter()
    {
        var args = HlsCommand.Build(Job(Remux, "copy") with { AudioIndex = null }).ToList();

        Assert.DoesNotContain("-bsf:a", args);
    }

    [Fact]
    public void Copied_audio_has_neither_filter_nor_ac()
    {
        var args = HlsCommand.Build(Job(Transcode with { AudioCopy = true }, "libx264")).ToList();

        Assert.Equal("copy", args[args.IndexOf("-c:a") + 1]);
        Assert.DoesNotContain("-af", args);
        Assert.DoesNotContain("-ac", args);
    }

    [Fact]
    public void Hdr_to_sdr_tonemaps_and_image_subtitles_are_overlaid()
    {
        var hdr = Transcode with { VideoRange = VideoRanges.Sdr };
        var args = HlsCommand.Build(Job(hdr, "h264_nvenc", burn: new BurnSubtitle(true, null, 3), hdr: true)).ToList();
        var filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.StartsWith("[0:0][0:3]overlay=eof_action=pass,scale=-2:720,tonemapx=", filter, StringComparison.Ordinal);
        Assert.Contains("-forced-idr", args);
    }

    [Fact]
    public void Hdr_scales_before_tonemapping_and_text_subtitles_render_at_the_target_size()
    {
        var hdr = Transcode with { VideoRange = VideoRanges.Sdr, Resolution = "1080p" };
        var args = HlsCommand.Build(Job(hdr, "libx264", burn: new BurnSubtitle(false, "/m/x.srt", 0), hdr: true, sourceHeight: 2160)).ToList();
        var filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.StartsWith("[0:0]scale=-2:1080,tonemapx=", filter, StringComparison.Ordinal);
        Assert.True(filter.IndexOf("tonemapx=", StringComparison.Ordinal) < filter.IndexOf("subtitles=", StringComparison.Ordinal), filter);
        Assert.EndsWith("format=yuv420p[v]", filter, StringComparison.Ordinal);
    }

    [Fact]
    public void Hardware_decode_adds_cuda_before_the_source_only_with_nvenc()
    {
        var hdr = Transcode with { VideoRange = VideoRanges.Sdr };
        var nvenc = HlsCommand.Build(Job(hdr, "h264_nvenc", start: 2, hdr: true, sourceHeight: 2160, hardwareDecode: true)).ToList();
        var accel = nvenc.IndexOf("-hwaccel");
        Assert.Equal("cuda", nvenc[accel + 1]);
        Assert.True(accel < nvenc.IndexOf("-i"));
        Assert.DoesNotContain("-hwaccel_output_format", nvenc);
        Assert.StartsWith("[0:0]scale=-2:720,tonemapx=", nvenc[nvenc.IndexOf("-filter_complex") + 1], StringComparison.Ordinal);
        Assert.Contains("-forced-idr", nvenc);
        Assert.Equal("12,18,24,30,36,42,48,54", nvenc[nvenc.IndexOf("-force_key_frames") + 1]);

        Assert.DoesNotContain("-hwaccel", HlsCommand.Build(Job(hdr, "libx264", hardwareDecode: true)));
        Assert.DoesNotContain("-hwaccel", HlsCommand.Build(Job(Remux, "copy", hardwareDecode: true)));
        Assert.DoesNotContain("-hwaccel", HlsCommand.Build(Job(hdr, "h264_nvenc")));
    }

    [Fact]
    public void Text_subtitles_are_burned_with_escaped_path_and_vaapi_uploads()
    {
        var args = HlsCommand.Build(Job(Transcode, "h264_vaapi", burn: new BurnSubtitle(false, "/m/it's: [x].srt", 0))).ToList();
        var filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains(@"subtitles=filename=/m/it\\\'s\\: \[x\].srt", filter, StringComparison.Ordinal);
        Assert.EndsWith("format=nv12,hwupload[v]", filter, StringComparison.Ordinal);
        Assert.Contains("-vaapi_device", args);
    }

    [Theory]
    [InlineData("a,b;c", @"a\,b\;c")]
    [InlineData(@"C:\x", @"C\\:\\\\x")]
    public void Escape_masks_both_levels(string value, string expected) => Assert.Equal(expected, HlsCommand.Escape(value));

    [Fact]
    public void Clean_error_hides_paths() =>
        Assert.Equal("Error opening <path> No such file", TranscodeManager.CleanError("Error opening /media/x.mkv No such file\nmore"));
}
