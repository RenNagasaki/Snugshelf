using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>
/// FFmpeg command of a program process (work package Scope 2, plan D-12): exact argument lists and filter graphs for
/// every channel rule, time base, slate, parts, encoder and thread case. No FFmpeg is started.
/// </summary>
public sealed class ProgramCommandTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SegmentGrid Grid = new(Epoch, 6);

    private static readonly LiveTvProfile Profile = new() { Key = "test", Width = 320, Height = 180, Fps = 30, VideoBitrate = 1_000_000 };

    private static readonly LiveTvSettings Settings = new() { Loudnorm = true };

    private static readonly ProgramEncoder Software = new("libx264", new HashSet<string> { "tonemapx", "subtitles" }, Threads: 1);

    private static readonly ChannelRules NoRules = new(null, ChannelSubtitleRule.Off, null, LogoPosition.TopRight, LogoMode.Always);

    private const string Out = "/transcode/live/c/test/run/7";

    private const string Movie = "/media/movie one.mkv";

    private const string Logo = "/config/channel-logos/c-abc.png";

    private const string Fit = "scale=320:180:force_original_aspect_ratio=decrease,pad=320:180:-1:-1,setsar=1";

    private const string Tail = "format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv";

    private const string Downmix = "pan=stereo|FL<FC+0.707*FL+0.5*SL+0.5*BL|FR<FC+0.707*FR+0.5*SR+0.5*BR";

    private const string AudioChain = Downmix + ",aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,loudnorm=I=-23:TP=-2:LRA=11,aresample=48000,asetpts=STARTPTS+N/SR/TB,apad,asetpts=PTS+1024/48000/TB";

    private const string SilenceChain = "aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,apad,asetpts=PTS+1024/48000/TB";

    private static DateTimeOffset At(double seconds) => Epoch + TimeSpan.FromSeconds(seconds);

    /// <summary>A movie program [4.5 s, 64.5 s) with in-point 30 s; tune-in at 12 s = 7.5 s into it.</summary>
    private static ProgramSource Program(
        IReadOnlyList<ProgramAudio>? audio = null,
        IReadOnlyList<ProgramSubtitle>? subtitles = null,
        ProgramVideo? video = null,
        ProgramRole role = ProgramRole.Content) =>
        new(7, role, At(4.5), At(64.5), TimeSpan.FromSeconds(30), [new ProgramPart(Movie, 120)],
            video ?? new ProgramVideo(0, 1920, 1080, "1:1", "sdr"),
            audio ?? [new ProgramAudio(1, "eng", true), new ProgramAudio(2, "ger", false)],
            subtitles ?? []);

    private static ProgramCommandResult Build(ProgramSource source, ChannelRules? rules = null, double processStart = 12, string? logo = null,
        ProgramEncoder? encoder = null, LiveTvSettings? settings = null, LiveTvProfile? profile = null) =>
        ProgramCommand.Build(source, rules ?? NoRules, profile ?? Profile, settings ?? Settings, encoder ?? Software, Grid, At(processStart), logo, Out);

    private static string Value(IReadOnlyList<string> args, string flag)
    {
        var index = args.ToList().IndexOf(flag);
        Assert.True(index >= 0, $"{flag} missing");
        return args[index + 1];
    }

    private static string Graph(ProgramCommandResult result) => Value(result.Arguments, "-filter_complex");

    private static string VideoGraph(ProgramCommandResult result) => Graph(result)[..Graph(result).LastIndexOf(';')];

    private static string AudioGraph(ProgramCommandResult result) => Graph(result)[(Graph(result).LastIndexOf(';') + 1)..];

    /// <summary>The input part: everything after the global options up to <c>-filter_complex</c>.</summary>
    private static string[] Inputs(ProgramCommandResult result)
    {
        var args = result.Arguments.ToList();
        var first = args.IndexOf("-threads") is >= 0 and var t && t < args.IndexOf("-filter_complex") ? t + 2 : 5;
        return [.. args.Skip(first).Take(args.IndexOf("-filter_complex") - first)];
    }

    private static string[] Words(string text) => text.Split(' ');

    [Fact]
    public void Tune_in_at_7_5_s_into_a_program_with_in_point_30_s_gives_the_exact_command()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", Forced: false, Default: false, Image: false)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        string[] expected =
        [
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-stats",
            "-filter_threads", "1", "-filter_complex_threads", "1", "-threads", "1",
            "-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-filter_complex",
            $"[0:0]{Fit},setpts=PTS+37.5/TB,subtitles=filename=/media/movie one.mkv:si=0,setpts=PTS-37.5/TB,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v];[0:1]{AudioChain}[a]",
            "-map", "[v]", "-map", "[a]",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "999999", "-keyint_min", "1", "-sc_threshold", "0", "-bf", "0",
            "-profile:v", "high", "-level:v", "41", "-b:v", "1000000", "-maxrate", "1000000", "-bufsize", "2000000",
            "-force_key_frames", "0,6,12,18,24,30,36,42,48",
            "-threads", "1",
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-color_range", "tv",
            "-c:a", "aac", "-b:a", "160000", "-ar", "48000", "-ac", "2",
            "-fflags", "+bitexact", "-flags:v", "+bitexact", "-flags:a", "+bitexact", "-map_metadata", "-1", "-map_chapters", "-1",
            "-t", "52.5", "-output_ts_offset", "13", "-max_muxing_queue_size", "2048",
            "-f", "hls", "-hls_time", "0", "-hls_list_size", "0", "-hls_segment_type", "fmp4",
            "-hls_fmp4_init_filename", "init.mp4",
            "-hls_segment_options", "movflags=+frag_discont+skip_sidx:use_editlist=0:avoid_negative_ts=disabled",
            "-hls_flags", "temp_file", "-start_number", "0",
            "-hls_segment_filename", "/transcode/live/c/test/run/7/f%06d.m4s", "/transcode/live/c/test/run/7/ffmpeg.m3u8",
        ];
        Assert.Equal(expected, result.Arguments);
        Assert.Null(result.PartsList);
        Assert.False(result.Logo);
        Assert.Equal(1, result.Audio?.Index);
        Assert.Equal(3, result.Subtitle?.Index);
    }

    [Fact]
    public void Process_at_the_program_start_seeks_to_the_in_point_and_forces_the_program_start_and_grid_points()
    {
        var result = Build(Program(), processStart: 4.5);

        Assert.Equal(Words("-ss 30 -readrate 1 -readrate_initial_burst 18 -i"), Inputs(result)[..^1]);
        Assert.Equal("0,1.5,7.5,13.5,19.5,25.5,31.5,37.5,43.5,49.5,55.5", Value(result.Arguments, "-force_key_frames"));
        Assert.Equal("60", Value(result.Arguments, "-t"));
        Assert.Equal("5.5", Value(result.Arguments, "-output_ts_offset"));
    }

    [Theory]
    [InlineData(25, "20", "1", "30.04", "21")]
    [InlineData(30, "20", "1", "30.033333", "21")]
    public void Programs_of_20_013_s_then_30_017_s_meet_on_one_frame(int fps, string firstT, string firstOffset, string secondT, string secondOffset)
    {
        var profile = new LiveTvProfile { Key = "test", Width = 320, Height = 180, Fps = fps, VideoBitrate = 1_000_000 };
        var first = Program() with { StartsAt = Epoch, EndsAt = At(20.013), InPoint = TimeSpan.Zero };
        var second = Program() with { StartsAt = At(20.013), EndsAt = At(50.030), InPoint = TimeSpan.Zero };

        var a = Build(first, processStart: 0, profile: profile).Arguments;
        var b = Build(second, processStart: 20.013, profile: profile).Arguments;

        Assert.Equal(firstT, Value(a, "-t"));
        Assert.Equal(firstOffset, Value(a, "-output_ts_offset"));
        Assert.Equal(secondT, Value(b, "-t"));
        Assert.Equal(secondOffset, Value(b, "-output_ts_offset"));
        Assert.Equal(decimal.Parse(firstOffset, System.Globalization.CultureInfo.InvariantCulture)
            + decimal.Parse(firstT, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(secondOffset, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Forced_keyframe_times_never_round_past_their_frame()
    {
        // 25 fps: the program starts at frame 113 (4.52 s), the grid point 6 s is frame 150 = 37 frames = 1.48 s later;
        // 30 fps with a start at 4.51 s (frame 135): offsets are exact multiples of 1/30, floored to microseconds.
        var at25 = Build(Program(), processStart: 4.5, profile: new LiveTvProfile { Key = "t", Width = 320, Height = 180, Fps = 25, VideoBitrate = 1 });
        var at30 = Build(Program() with { StartsAt = At(4.51) }, processStart: 4.51,
            profile: new LiveTvProfile { Key = "t", Width = 320, Height = 180, Fps = 30, VideoBitrate = 1 });

        Assert.StartsWith("0,1.48,7.48,", Value(at25.Arguments, "-force_key_frames"), StringComparison.Ordinal);
        Assert.Equal("30", Value(at25.Arguments, "-ss"));
        Assert.StartsWith("0,1.5,7.5,", Value(at30.Arguments, "-force_key_frames"), StringComparison.Ordinal);
    }

    [Fact]
    public void Keyframe_times_are_floored_to_microseconds()
    {
        // 30 fps, program start 4.533 s = frame 136; grid point 6 s = frame 180: 44 frames = 1.4666... s.
        var result = Build(Program() with { StartsAt = At(4.533) }, processStart: 4.533);

        Assert.StartsWith("0,1.466666,7.466666,", Value(result.Arguments, "-force_key_frames"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("eng", 1)]
    [InlineData("fre", 2)]
    [InlineData("ger", 2)]
    [InlineData("de", 2)]
    public void Audio_rule_language_hit_else_default(string? language, int index)
    {
        var source = Program(audio: [new ProgramAudio(1, "eng", false), new ProgramAudio(2, "ger", true), new ProgramAudio(3, "ger", false)]);

        var result = Build(source, NoRules with { AudioLanguage = language });

        Assert.Equal($"[0:{index}]{AudioChain}[a]", AudioGraph(result));
    }

    [Fact]
    public void Audio_rule_two_streams_of_the_language_without_default_takes_the_lowest_index()
    {
        var source = Program(audio: [new ProgramAudio(1, "eng", true), new ProgramAudio(3, "ger", false), new ProgramAudio(2, "ger", false)]);

        Assert.Equal($"[0:2]{AudioChain}[a]", AudioGraph(Build(source, NoRules with { AudioLanguage = "ger" })));
    }

    [Fact]
    public void Audio_rule_without_any_default_takes_the_lowest_index()
    {
        var source = Program(audio: [new ProgramAudio(4, "eng", false), new ProgramAudio(2, "ita", false)]);

        Assert.Equal($"[0:2]{AudioChain}[a]", AudioGraph(Build(source, NoRules with { AudioLanguage = "fre" })));
    }

    [Fact]
    public void A_pin_of_the_item_takes_the_pinned_stream_over_the_channel_language_and_the_default_flag()
    {
        var source = Program(audio: [new ProgramAudio(1, "ger", true, "Original", 2), new ProgramAudio(2, "ger", false, "Comedy dub", 2)])
            with { AudioPin = new AudioPinRef(2, "ger", "Comedy dub", 2) };

        var result = Build(source, NoRules with { AudioLanguage = "ger" });

        Assert.Equal($"[0:2]{AudioChain}[a]", AudioGraph(result));
        Assert.Equal(2, result.Audio?.Index);
    }

    [Fact]
    public void A_pin_whose_index_moved_takes_the_one_stream_equal_to_it()
    {
        var source = Program(audio: [new ProgramAudio(1, "ger", true, "Original", 2), new ProgramAudio(3, "ger", false, "Comedy dub", 2)])
            with { AudioPin = new AudioPinRef(2, "ger", "Comedy dub", 2) };

        Assert.Equal($"[0:3]{AudioChain}[a]", AudioGraph(Build(source, NoRules with { AudioLanguage = "ger" })));
    }

    [Fact]
    public void A_pin_that_resolves_to_no_stream_leaves_the_channel_rule()
    {
        var source = Program(audio: [new ProgramAudio(1, "eng", true, null, 2), new ProgramAudio(2, "ger", false, null, 6)])
            with { AudioPin = new AudioPinRef(2, "ger", null, 2) };

        Assert.Equal($"[0:1]{AudioChain}[a]", AudioGraph(Build(source)));
    }

    [Fact]
    public void A_forced_subtitle_follows_the_language_of_the_pinned_stream()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", true, false, false), new ProgramSubtitle(4, "ger", true, false, false)])
            with { AudioPin = new AudioPinRef(2, "ger", null, null) };

        var result = Build(source, NoRules with { AudioLanguage = "eng", SubtitleRule = ChannelSubtitleRule.Forced });

        Assert.Equal((2, 4), (result.Audio?.Index, result.Subtitle?.Index));
        Assert.Equal(
            $"[0:0]{Fit},setpts=PTS+37.5/TB,subtitles=filename=/media/movie one.mkv:si=1,setpts=PTS-37.5/TB,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(result));
    }

    [Fact]
    public void Source_without_audio_gets_silence_with_the_same_layout_and_no_loudnorm()
    {
        var result = Build(Program(audio: []));

        Assert.Equal([
            "-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-readrate", "1", "-readrate_initial_burst", "18", "-f", "lavfi", "-t", "52.5", "-i", "anullsrc=r=48000:cl=stereo",
        ], Inputs(result));
        Assert.Equal($"[1:a]{SilenceChain}[a]", AudioGraph(result));
        Assert.Null(result.Audio);
    }

    [Fact]
    public void Loudnorm_off_downmixes_and_resamples_only()
    {
        var result = Build(Program(), settings: new LiveTvSettings { Loudnorm = false });

        Assert.Equal($"[0:1]{Downmix},{SilenceChain}[a]", AudioGraph(result));
    }

    private static readonly ProgramAudio English = new(1, "eng", true);

    [Fact]
    public void Subtitle_rule_off_burns_nothing()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", false, true, false), new ProgramSubtitle(4, "eng", true, false, false)]);

        var result = Build(source);

        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
        Assert.Null(result.Subtitle);
    }

    [Fact]
    public void Subtitle_rule_forced_takes_the_forced_track_of_the_selected_audio_language()
    {
        var source = Program(subtitles: [
            new ProgramSubtitle(3, "ger", Forced: true, Default: false, Image: false),
            new ProgramSubtitle(4, "eng", Forced: false, Default: true, Image: false),
            new ProgramSubtitle(5, "eng", Forced: true, Default: false, Image: false),
        ]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Forced, SubtitleLanguage = "ger" });

        Assert.Equal(
            $"[0:0]{Fit},setpts=PTS+37.5/TB,subtitles=filename=/media/movie one.mkv:si=2,setpts=PTS-37.5/TB,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(result));
    }

    [Fact]
    public void Subtitle_rule_forced_with_a_forced_track_only_in_another_language_burns_nothing()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "ger", true, true, false), new ProgramSubtitle(4, "eng", false, false, false)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Forced });

        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
    }

    [Fact]
    public void Subtitle_rule_forced_with_an_audio_stream_without_language_burns_nothing()
    {
        var source = Program(audio: [new ProgramAudio(1, null, true)], subtitles: [new ProgramSubtitle(3, "eng", true, true, false)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Forced });

        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
        Assert.Null(result.Subtitle);
    }

    [Fact]
    public void Subtitle_rule_language_prefers_text_over_an_image_track_even_with_its_default_flag()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", false, true, Image: true), new ProgramSubtitle(4, "eng", false, false, Image: false)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal(
            $"[0:0]{Fit},setpts=PTS+37.5/TB,subtitles=filename=/media/movie one.mkv:si=1,setpts=PTS-37.5/TB,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(result));
    }

    [Theory]
    [InlineData(false, false, false, true, 4)]
    [InlineData(false, false, false, false, 3)]
    [InlineData(true, false, false, false, 4)]
    [InlineData(true, true, false, false, 4)]
    public void Subtitle_rule_language_tie_breaks(bool firstForced, bool firstDefault, bool secondForced, bool secondDefault, int chosen)
    {
        var source = Program(subtitles: [
            new ProgramSubtitle(3, "eng", firstForced, firstDefault, false),
            new ProgramSubtitle(4, "eng", secondForced, secondDefault, false),
            new ProgramSubtitle(5, "ger", false, true, false),
        ]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal(chosen, result.Subtitle?.Index);
        Assert.Contains($"subtitles=filename=/media/movie one.mkv:si={chosen - 3},", VideoGraph(result), StringComparison.Ordinal);
    }

    [Fact]
    public void Subtitle_rule_language_counts_external_files_after_the_embedded_streams()
    {
        var source = Program(subtitles: [
            new ProgramSubtitle(0, "eng", false, false, false, ExternalPath: "/media/movie one.en.srt"),
            new ProgramSubtitle(5, "eng", false, false, false),
        ]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal(5, result.Subtitle?.Index);
        Assert.False(result.Subtitle?.External);
    }

    [Fact]
    public void Subtitle_rule_language_without_a_track_of_the_language_burns_nothing()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "ger", false, true, false)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Null(result.Subtitle);
    }

    [Fact]
    public void External_text_subtitle_goes_through_libass_inside_the_setpts_shifts_with_escaping()
    {
        var source = Program(subtitles: [new ProgramSubtitle(9, "eng", false, false, false, ExternalPath: "/media/it's: a.srt")]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal($@"[0:0]{Fit},setpts=PTS+37.5/TB,subtitles=filename=/media/it\\\'s\\: a.srt,setpts=PTS-37.5/TB,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(result));
        Assert.Equal(["-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie], Inputs(result));
    }

    [Fact]
    public void Embedded_image_subtitle_is_overlaid_at_source_size_before_scaling()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", false, false, Image: true)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal($"[0:0][0:3]overlay=eof_action=pass,{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
    }

    [Fact]
    public void External_image_subtitle_gets_its_own_input_seeked_by_timestamp_the_lead_earlier()
    {
        var source = Program(subtitles: [new ProgramSubtitle(0, "eng", false, false, Image: true, ExternalPath: "/media/movie.idx", ExternalStreamIndex: 1)]);

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal([
            "-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-seek_timestamp", "1", "-ss", "7.5", "-i", "/media/movie.idx",
        ], Inputs(result));
        Assert.Equal($"[1:1]setpts=PTS-30/TB[sub];[0:0][sub]overlay=eof_action=pass,{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
    }

    [Fact]
    public void External_image_subtitle_near_the_file_start_reads_from_its_beginning()
    {
        var source = Program(subtitles: [new ProgramSubtitle(0, "eng", false, false, Image: true, ExternalPath: "/media/movie.sup")])
            with { InPoint = TimeSpan.Zero };

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" });

        Assert.Equal([
            "-ss", "7.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-seek_timestamp", "1", "-i", "/media/movie.sup",
        ], Inputs(result));
        Assert.StartsWith("[1:0]setpts=PTS-7.5/TB[sub];[0:0][sub]overlay=eof_action=pass,", VideoGraph(result), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(LogoPosition.TopLeft, "7:7")]
    [InlineData(LogoPosition.TopRight, "W-w-7:7")]
    [InlineData(LogoPosition.BottomLeft, "7:H-h-7")]
    [InlineData(LogoPosition.BottomRight, "W-w-7:H-h-7")]
    public void Logo_always_is_burned_in_at_its_position(LogoPosition position, string place)
    {
        var result = Build(Program(), NoRules with { LogoPosition = position }, logo: Logo);

        Assert.Equal([
            "-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-readrate", "1", "-readrate_initial_burst", "18", "-loop", "1", "-framerate", "30", "-t", "52.5", "-i", Logo,
        ], Inputs(result));
        Assert.Equal($"[1:v]scale=-2:18[logo];[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone[vb];[vb][logo]overlay={place},{Tail}[v]", VideoGraph(result));
        Assert.True(result.Logo);
    }

    [Fact]
    public void Logo_always_is_burned_in_on_a_filler_too()
    {
        var result = Build(Program(role: ProgramRole.PostRoll), logo: Logo);

        Assert.True(result.Logo);
        Assert.Contains("[vb][logo]overlay=W-w-7:7,", VideoGraph(result), StringComparison.Ordinal);
    }

    private static readonly ChannelRules Intermittent = NoRules with { LogoMode = LogoMode.Intermittent };

    /// <summary>A content program [0 s, 1800 s).</summary>
    private static ProgramSource Long(ProgramRole role = ProgramRole.Content) =>
        Program(role: role) with { StartsAt = Epoch, EndsAt = At(1800), InPoint = TimeSpan.Zero };

    [Fact]
    public void Logo_intermittent_from_the_program_start_shows_15_s_every_600_s()
    {
        var result = Build(Long(), Intermittent, processStart: 0, logo: Logo);

        Assert.Equal(
            $"[1:v]scale=-2:18[logo];[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone[vb];[vb][logo]overlay=W-w-7:7:enable='between(t,0,15)+between(t,600,615)+between(t,1200,1215)',{Tail}[v]",
            VideoGraph(result));
    }

    [Fact]
    public void Logo_intermittent_windows_are_relative_to_the_process_start()
    {
        var result = Build(Long(), Intermittent, processStart: 594, logo: Logo);

        Assert.Contains("enable='between(t,6,21)+between(t,606,621)'", VideoGraph(result), StringComparison.Ordinal);
    }

    [Fact]
    public void Logo_intermittent_tune_in_inside_a_window_shows_its_rest()
    {
        var result = Build(Program(), Intermittent, logo: Logo);

        Assert.Contains("enable='between(t,0,7.5)'", VideoGraph(result), StringComparison.Ordinal);
    }

    [Fact]
    public void Logo_intermittent_without_a_window_in_the_rest_of_the_program_has_no_logo_input()
    {
        var result = Build(Program(), Intermittent, processStart: 24, logo: Logo);

        Assert.DoesNotContain("-loop", result.Arguments);
        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result));
        Assert.False(result.Logo);
    }

    [Theory]
    [InlineData(ProgramRole.PreRoll)]
    [InlineData(ProgramRole.MidRoll)]
    [InlineData(ProgramRole.PostRoll)]
    [InlineData(ProgramRole.Tail)]
    [InlineData(ProgramRole.Fallback)]
    [InlineData(ProgramRole.Ident)]
    public void Logo_intermittent_on_a_filler_has_no_logo_input_at_all(ProgramRole role)
    {
        var result = Build(Long(role), Intermittent, processStart: 0, logo: Logo);

        Assert.Equal(["-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie], Inputs(result));
        Assert.DoesNotContain(Logo, result.Arguments);
        Assert.False(result.Logo);
    }

    [Fact]
    public void Missing_logo_file_burns_nothing()
    {
        var result = Build(Program(), logo: null);

        Assert.False(result.Logo);
        Assert.DoesNotContain("-loop", result.Arguments);
    }

    [Fact]
    public void Hdr_source_is_tone_mapped_after_scaling()
    {
        var hdr = new ProgramVideo(0, 3840, 2160, "1:1", "hdr10");

        var tonemapx = Build(Program(video: hdr));
        var zscale = Build(Program(video: hdr), encoder: Software with { Filters = new HashSet<string> { "zscale", "tonemap" } });
        var none = Build(Program(video: hdr), encoder: Software with { Filters = new HashSet<string>() });

        Assert.Equal(
            $"[0:0]{Fit},tonemapx=tonemap=bt2390:transfer=bt709:matrix=bt709:primaries=bt709:range=tv:format=yuv420p,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(tonemapx));
        Assert.Equal(
            $"[0:0]{Fit},zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]",
            VideoGraph(zscale));
        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(none));
    }

    [Fact]
    public void Anamorphic_source_is_scaled_to_square_pixels_before_fitting()
    {
        var known = Build(Program(video: new ProgramVideo(0, 720, 480, "32:27", "sdr")));
        var unknown = Build(Program(video: new ProgramVideo(0, null, null, "32:27", null)));
        var square = Build(Program(video: new ProgramVideo(0, 720, 480, "1:1", null)));

        Assert.Equal($"[0:0]scale=854:480,setsar=1,{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(known));
        Assert.Equal($"[0:0]scale='trunc(iw*sar/2)*2':ih,setsar=1,{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(unknown));
        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(square));
    }

    [Fact]
    public void Slate_is_black_in_the_profile_with_silence_and_the_logo()
    {
        var slate = ProgramSource.Slate(8, ProgramRole.Content, At(4.5), At(64.5));

        var result = Build(slate, logo: Logo);

        Assert.Equal([
            "-readrate", "1", "-readrate_initial_burst", "18", "-f", "lavfi", "-t", "52.5", "-i", "color=c=black:s=320x180:r=30",
            "-readrate", "1", "-readrate_initial_burst", "18", "-f", "lavfi", "-t", "52.5", "-i", "anullsrc=r=48000:cl=stereo",
            "-readrate", "1", "-readrate_initial_burst", "18", "-loop", "1", "-framerate", "30", "-t", "52.5", "-i", Logo,
        ], Inputs(result));
        Assert.Equal($"[2:v]scale=-2:18[logo];[0:v][logo]overlay=W-w-7:7,{Tail}[v];[1:a]{SilenceChain}[a]", Graph(result));
        Assert.Equal("52.5", Value(result.Arguments, "-t"));
        Assert.Equal("13", Value(result.Arguments, "-output_ts_offset"));
        Assert.Equal("0,6,12,18,24,30,36,42,48", Value(result.Arguments, "-force_key_frames"));
    }

    [Fact]
    public void Slate_without_logo()
    {
        var result = Build(ProgramSource.Slate(8, ProgramRole.Fallback, At(4.5), At(64.5)), Intermittent, logo: Logo);

        Assert.Equal($"[0:v]{Tail}[v];[1:a]{SilenceChain}[a]", Graph(result));
    }

    [Fact]
    public void Source_without_video_plays_black_with_its_audio()
    {
        var result = Build(Program(video: null) with { Video = null });

        Assert.Equal([
            "-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "18", "-i", Movie,
            "-readrate", "1", "-readrate_initial_burst", "18", "-f", "lavfi", "-t", "52.5", "-i", "color=c=black:s=320x180:r=30",
        ], Inputs(result));
        Assert.Equal($"[1:v]{Tail}[v];[0:1]{AudioChain}[a]", Graph(result));
    }

    [Fact]
    public void Multi_part_version_starting_in_its_second_part_seeks_in_the_concat_list()
    {
        var source = Program() with
        {
            StartsAt = Epoch, EndsAt = At(3500), InPoint = TimeSpan.Zero,
            Parts = [new ProgramPart("/media/cd1.mkv", 1800, 0), new ProgramPart("/media/cd2.mkv", 1700, 0)],
        };

        var result = Build(source, processStart: 1830);

        Assert.Equal([
            "-ss", "1830", "-readrate", "1", "-readrate_initial_burst", "18", "-f", "concat", "-safe", "0",
            "-i", "/transcode/live/c/test/run/7/parts.ffconcat",
        ], Inputs(result));
        Assert.Equal("ffconcat version 1.0\nfile '/media/cd1.mkv'\nduration 1800\nfile '/media/cd2.mkv'\nduration 1700\n", result.PartsList);
        Assert.Null(result.SubtitlePartsList);
    }

    [Fact]
    public void Multi_part_external_image_subtitles_get_their_own_list_with_inpoints()
    {
        var source = Program(subtitles: [new ProgramSubtitle(0, "eng", false, false, true, "/media/cd1.sup", PartPaths: ["/media/cd1.sup", "/media/cd2.idx"])]) with
        {
            StartsAt = Epoch, EndsAt = At(3500), InPoint = TimeSpan.Zero,
            Parts = [new ProgramPart("/media/cd1.mkv", 1800, 0.08), new ProgramPart("/media/cd2.mkv", 1700, 0.5)],
        };

        var result = Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" }, processStart: 1830);

        Assert.Equal([
            "-ss", "1830", "-readrate", "1", "-readrate_initial_burst", "18", "-f", "concat", "-safe", "0",
            "-i", "/transcode/live/c/test/run/7/parts.ffconcat",
            "-seek_timestamp", "1", "-ss", "1800", "-f", "concat", "-safe", "0", "-i", "/transcode/live/c/test/run/7/subtitles.ffconcat",
        ], Inputs(result));
        Assert.Equal("ffconcat version 1.0\nfile '/media/cd1.sup'\ninpoint 0.08\nduration 1800\nfile '/media/cd2.idx'\nduration 1700\n",
            result.SubtitlePartsList);
    }

    [Fact]
    public void Multi_part_embedded_text_subtitle_without_the_merged_file_is_refused()
    {
        var source = Program(subtitles: [new ProgramSubtitle(3, "eng", false, false, false)]) with
        {
            Parts = [new ProgramPart("/media/cd1.mkv", 60), new ProgramPart("/media/cd2.mkv", 60)],
        };

        Assert.Throws<ArgumentException>(() => Build(source, NoRules with { SubtitleRule = ChannelSubtitleRule.Language, SubtitleLanguage = "eng" }));
    }

    [Fact]
    public void Nvenc_uses_forced_idr_without_scene_cuts()
    {
        var result = Build(Program(), encoder: Software with { Encoder = "h264_nvenc" });

        var args = result.Arguments.ToList();
        var from = args.IndexOf("-c:v");
        Assert.Equal(Words("-c:v h264_nvenc -preset p4 -forced-idr 1 -no-scenecut 1 -g 999999 -rc vbr -bf 0 -profile:v high -level:v 41 -b:v 1000000 -maxrate 1000000 -bufsize 2000000 -force_key_frames 0,6,12,18,24,30,36,42,48"),
            args.GetRange(from, 26));
        Assert.EndsWith($",fps=30,tpad=stop=-1:stop_mode=clone,{Tail}[v]", VideoGraph(result), StringComparison.Ordinal);
    }

    [Fact]
    public void Vaapi_initialises_the_device_and_uploads_nv12_frames()
    {
        var result = Build(Program(), encoder: Software with { Encoder = "h264_vaapi", VaapiDevice = "/dev/dri/renderD129" });

        Assert.Equal(Words("-filter_threads 1 -filter_complex_threads 1 -threads 1 -vaapi_device /dev/dri/renderD129"), result.Arguments.Skip(6).Take(8));
        Assert.Equal($"[0:0]{Fit},fps=30,tpad=stop=-1:stop_mode=clone,format=nv12,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv,hwupload[v]",
            VideoGraph(result));
        var args = result.Arguments.ToList();
        Assert.Equal(Words("-c:v h264_vaapi -g 999999 -bf 0 -profile:v high"), args.GetRange(args.IndexOf("-c:v"), 8));
    }

    [Fact]
    public void Qsv_initialises_the_device_and_uploads_frames()
    {
        var result = Build(Program(), encoder: Software with { Encoder = "h264_qsv", Threads = null });

        Assert.Equal(Words("-init_hw_device vaapi=va:/dev/dri/renderD128 -init_hw_device qsv=qs@va -filter_hw_device qs"), result.Arguments.Skip(6).Take(6));
        Assert.EndsWith(",format=nv12,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv,hwupload=extra_hw_frames=64[v]",
            VideoGraph(result), StringComparison.Ordinal);
        var args = result.Arguments.ToList();
        Assert.Equal(Words("-c:v h264_qsv -preset veryfast -g 999999 -bf 0 -profile:v high"), args.GetRange(args.IndexOf("-c:v"), 10));
    }

    [Fact]
    public void Threads_apply_to_decoder_filters_and_encoder_and_are_absent_when_ffmpeg_decides()
    {
        var two = Build(Program(), encoder: Software with { Threads = 2 }).Arguments.ToList();
        var auto = Build(Program(), encoder: Software with { Threads = null }).Arguments;

        Assert.Equal(Words("-filter_threads 2 -filter_complex_threads 2 -threads 2 -ss"), two.GetRange(6, 7));
        Assert.Equal(["-threads", "2", "-color_primaries"], two.GetRange(two.IndexOf("-color_primaries") - 2, 3));
        Assert.DoesNotContain("-threads", auto);
        Assert.DoesNotContain("-filter_threads", auto);
        Assert.DoesNotContain("-filter_complex_threads", auto);
        Assert.Equal("veryfast", Value(auto, "-preset"));
    }

    [Fact]
    public void Read_rate_0_does_not_pace_any_input()
    {
        var result = Build(Program(audio: []), encoder: Software with { ReadRate = 0 }, logo: Logo);

        Assert.DoesNotContain("-readrate", result.Arguments);
        Assert.DoesNotContain("-readrate_initial_burst", result.Arguments);
        Assert.Equal(["-ss", "37.5", "-i", Movie, "-f", "lavfi", "-t", "52.5", "-i", "anullsrc=r=48000:cl=stereo",
            "-loop", "1", "-framerate", "30", "-t", "52.5", "-i", Logo], Inputs(result));
    }

    [Fact]
    public void A_burst_of_the_encoder_replaces_ahead_seconds_on_every_paced_input()
    {
        var result = Build(Program(audio: []), encoder: Software with { BurstSeconds = 36 }, logo: Logo);

        Assert.Equal(["-ss", "37.5", "-readrate", "1", "-readrate_initial_burst", "36", "-i", Movie,
            "-readrate", "1", "-readrate_initial_burst", "36", "-f", "lavfi", "-t", "52.5", "-i", "anullsrc=r=48000:cl=stereo",
            "-readrate", "1", "-readrate_initial_burst", "36", "-loop", "1", "-framerate", "30", "-t", "52.5", "-i", Logo], Inputs(result));
    }

    [Theory]
    [InlineData(1920, 1080, 25, "41")]
    [InlineData(1920, 1080, 30, "41")]
    [InlineData(1920, 1080, 60, "42")]
    [InlineData(3840, 2160, 30, "51")]
    [InlineData(3840, 2160, 60, "52")]
    public void Level_is_fixed_by_the_profile(int width, int height, int fps, string level)
    {
        var profile = new LiveTvProfile { Key = "p", Width = width, Height = height, Fps = fps, VideoBitrate = 8_000_000 };

        Assert.Equal(level, Value(Build(Program(), profile: profile).Arguments, "-level:v"));
    }

    [Theory]
    [InlineData(4.4)]
    [InlineData(64.5)]
    [InlineData(70)]
    public void Process_start_outside_the_program_is_refused(double processStart)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(Program(), processStart: processStart));
    }

    [Fact]
    public void Process_start_in_the_last_half_frame_is_refused()
    {
        // 64.49 s rounds to the end frame 1935 at 30 fps: no frame is left to encode.
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(Program(), processStart: 64.49));
    }

    [Fact]
    public void Command_carries_no_url()
    {
        var result = Build(Program(), logo: Logo);

        Assert.DoesNotContain(result.Arguments, a => a.Contains("://", StringComparison.Ordinal));
        Assert.Equal(HlsCommand.SegmentOptions, Value(result.Arguments, "-hls_segment_options"));
    }
}
