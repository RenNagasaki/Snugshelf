using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Encoder side of a program process: <see cref="Encoder"/> (<c>libx264</c> or a hardware H.264 encoder), the filters of
/// the installed FFmpeg (<see cref="FfmpegFeatures.Filters"/>, for tone mapping), <see cref="Threads"/> for
/// <c>-threads</c>, <c>-filter_threads</c> and <c>-filter_complex_threads</c> (<c>null</c> = FFmpeg decides), the
/// pacing <see cref="ReadRate"/> (0 = none, tests drive the schedule clock instead) and <see cref="BurstSeconds"/>, the
/// seconds read at once before the pacing starts (<c>null</c> = <c>AheadSeconds</c>).
/// </summary>
public sealed record ProgramEncoder(string Encoder, IReadOnlySet<string> Filters, int? Threads = null, double ReadRate = 1, string? VaapiDevice = null,
    int? BurstSeconds = null);

/// <summary>
/// The FFmpeg arguments of one program process. <see cref="PartsList"/>: text of <see cref="ConcatList.FileName"/> and
/// <see cref="SubtitlePartsList"/>: text of <see cref="ConcatList.SubtitleFileName"/>, both to be written into the output
/// folder before the start. <see cref="Audio"/> and <see cref="Subtitle"/> are the streams the channel rules chose.
/// </summary>
public sealed record ProgramCommandResult(
    IReadOnlyList<string> Arguments,
    string? PartsList,
    string? SubtitlePartsList,
    ProgramAudio? Audio,
    ProgramSubtitle? Subtitle,
    bool Logo);

/// <summary>
/// FFmpeg command of one program process of a channel run or a shift stream (work package Scope 2, plan D-12, the form
/// measured in LIVE_TV S1). No <c>-copyts</c>: input <c>-ss</c> = source position of the process start, output
/// <c>-t</c> = the rest of the program on the frame grid, <c>-output_ts_offset</c> = 1 + frame-grid time of the process
/// start since the epoch, so every output starts at its own time 0 and all programs share one timeline and one init.
/// </summary>
public static class ProgramCommand
{
    public const string PlaylistFile = "ffmpeg.m3u8";

    public const string FragmentPattern = "f%06d.m4s";

    public const int AudioBitrate = 160_000;

    public const int AudioSampleRate = 48_000;

    public const int LogoIntervalSeconds = 600;

    public const int LogoShowSeconds = 15;

    private const int AacFrameSamples = 1024;

    private const string ColorTags = "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly (int Level, long FrameMbs, long MbsPerSecond)[] H264Levels =
    [
        (41, 8192, 245_760), (42, 8704, 522_240), (51, 36_864, 983_040), (52, 36_864, 2_073_600),
        (60, 139_264, 4_177_920), (61, 139_264, 8_355_840), (62, 139_264, 16_711_680),
    ];

    public static ProgramCommandResult Build(ProgramSource source, ChannelRules rules, LiveTvProfile profile, LiveTvSettings settings,
        ProgramEncoder encoder, SegmentGrid grid, DateTimeOffset processStart, string? logoPath, string outputFolder)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentException.ThrowIfNullOrEmpty(outputFolder);
        if (processStart < source.StartsAt || processStart >= source.EndsAt)
            throw new ArgumentOutOfRangeException(nameof(processStart), "The process start must lie inside its program.");
        var frames = new FrameGrid(grid.Epoch, profile.Fps);
        var startFrame = frames.FrameOf(processStart);
        var endFrame = frames.FrameOf(source.EndsAt);
        if (endFrame <= startFrame)
            throw new ArgumentOutOfRangeException(nameof(processStart), "No frame of the program is left after the process start.");
        var duration = Num(frames.SecondsOf(endFrame - startFrame));
        var intoProgram = frames.SecondsOf(startFrame - frames.FrameOf(source.StartsAt));
        var seek = ((decimal)source.InPoint.Ticks / TimeSpan.TicksPerSecond) + intoProgram;

        var audio = source.IsSlate ? null : ChannelTracks.Audio(source.Audio, source.AudioPin, rules.AudioLanguage);
        var subtitle = source.IsSlate || source.Video is null ? null : ChannelTracks.Subtitle(source.Subtitles, rules.SubtitleRule, rules.SubtitleLanguage, audio);
        var logoEnable = logoPath is null ? null : LogoEnable(rules.LogoMode, source.Role, intoProgram, frames.SecondsOf(endFrame - startFrame));
        var multiPart = source.Parts.Count > 1;
        if (multiPart && subtitle is { Image: false, External: false })
            throw new ArgumentException("An embedded text subtitle of a multi-part version needs the merged WebVTT file.", nameof(source));

        var family = HardwareKinds.FamilyOf(encoder.Encoder);
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-stats" };
        if (encoder.Threads is { } threads)
            args.AddRange(["-filter_threads", Int(threads), "-filter_complex_threads", Int(threads), "-threads", Int(threads)]);
        if (family == HardwareKinds.Vaapi)
            args.AddRange(["-vaapi_device", encoder.VaapiDevice ?? "/dev/dri/renderD128"]);
        else if (family == HardwareKinds.Qsv)
            args.AddRange(["-init_hw_device", $"vaapi=va:{encoder.VaapiDevice ?? "/dev/dri/renderD128"}", "-init_hw_device", "qsv=qs@va", "-filter_hw_device", "qs"]);
        string[] pace = encoder.ReadRate > 0
            ? ["-readrate", encoder.ReadRate.ToString("0.##", Inv), "-readrate_initial_burst", Int(encoder.BurstSeconds ?? settings.AheadSeconds)]
            : [];
        var generated = new Func<string, string[]>(filter => [.. pace, "-f", "lavfi", "-t", duration, "-i", filter]);
        var black = $"color=c=black:s={Int(profile.Width)}x{Int(profile.Height)}:r={Int(profile.Fps)}";

        string? partsList = null;
        string? subtitlePartsList = null;
        string videoIn;
        if (source.IsSlate)
        {
            args.AddRange(generated(black));
            videoIn = "[0:v]";
        }
        else
        {
            if (seek > 0)
                args.AddRange(["-ss", Num(seek)]);
            args.AddRange(pace);
            if (multiPart)
            {
                partsList = ConcatList.Build([.. source.Parts.Select(p => (p.Path, p.Duration))]);
                args.AddRange(["-f", "concat", "-safe", "0", "-i", Path.Combine(outputFolder, ConcatList.FileName)]);
            }
            else
            {
                args.AddRange(["-i", source.Parts[0].Path]);
            }
            videoIn = source.Video is { } video ? $"[0:{Int(video.Index)}]" : "";
        }
        var input = 1;

        string? overlayIn = null;
        var subtitleChain = "";
        if (subtitle is { Image: true })
        {
            if (subtitle.ExternalPath is { } external)
            {
                // Without -copyts FFmpeg would also subtract the file's start_time (the first subtitle): -seek_timestamp
                // keeps the file's own times from the seek point, setpts below moves the main input's -ss to time 0.
                var subtitleSeek = Math.Max(0, seek - (decimal)HlsCommand.SubtitleLeadSeconds);
                args.AddRange(["-seek_timestamp", "1"]);
                if (subtitleSeek > 0)
                    args.AddRange(["-ss", Num(subtitleSeek)]);
                if (multiPart && subtitle.PartPaths is { } paths && paths.Count == source.Parts.Count)
                {
                    subtitlePartsList = ConcatList.Build([.. paths.Select((p, i) => (p, source.Parts[i].Duration))],
                        [.. paths.Select((p, i) => IsVobSubIndex(p) ? (double?)null : source.Parts[i].StartTime)]);
                    args.AddRange(["-f", "concat", "-safe", "0", "-i", Path.Combine(outputFolder, ConcatList.SubtitleFileName)]);
                }
                else
                {
                    args.AddRange(["-i", external]);
                }
                var shift = seek - subtitleSeek;
                overlayIn = $"[{Int(input)}:{Int(subtitle.ExternalStreamIndex ?? 0)}]";
                if (shift > 0)
                {
                    subtitleChain = $"{overlayIn}setpts=PTS-{Num(shift)}/TB[sub];";
                    overlayIn = "[sub]";
                }
                input++;
            }
            else
            {
                overlayIn = $"[0:{Int(subtitle.Index)}]";
            }
        }
        if (videoIn.Length == 0)
        {
            args.AddRange(generated(black));
            videoIn = $"[{Int(input)}:v]";
            input++;
        }
        string audioIn;
        if (audio is { } chosen)
        {
            audioIn = $"[0:{Int(chosen.Index)}]";
        }
        else
        {
            args.AddRange(generated($"anullsrc=r={Int(AudioSampleRate)}:cl=stereo"));
            audioIn = $"[{Int(input)}:a]";
            input++;
        }
        int? logoIn = null;
        if (logoEnable is not null)
        {
            args.AddRange([.. pace, "-loop", "1", "-framerate", Int(profile.Fps), "-t", duration, "-i", logoPath!]);
            logoIn = input;
        }

        var graph = subtitleChain + VideoGraph(source, subtitle, profile, encoder, family, videoIn, overlayIn, seek, logoIn, logoEnable, rules.LogoPosition)
            + ";" + AudioGraph(audioIn, settings.Loudnorm && audio is not null, downmix: audio is not null);
        args.AddRange(["-filter_complex", graph, "-map", "[v]", "-map", "[a]"]);
        args.AddRange(VideoEncoding(encoder.Encoder, family, profile, KeyframeTimes(grid, frames, source, processStart, startFrame)));
        if (encoder.Threads is { } encoderThreads)
            args.AddRange(["-threads", Int(encoderThreads)]);
        args.AddRange([
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-color_range", "tv",
            "-c:a", "aac", "-b:a", Int(AudioBitrate), "-ar", Int(AudioSampleRate), "-ac", "2",
            "-fflags", "+bitexact", "-flags:v", "+bitexact", "-flags:a", "+bitexact", "-map_metadata", "-1", "-map_chapters", "-1",
            "-t", duration, "-output_ts_offset", Num((decimal)HlsCommand.TimestampOffset + frames.SecondsOf(startFrame)),
            "-max_muxing_queue_size", "2048",
            "-f", "hls", "-hls_time", "0", "-hls_list_size", "0", "-hls_segment_type", "fmp4",
            "-hls_fmp4_init_filename", HlsCommand.InitFile, "-hls_segment_options", HlsCommand.SegmentOptions, "-hls_flags", "temp_file",
            "-start_number", "0", "-hls_segment_filename", Path.Combine(outputFolder, FragmentPattern), Path.Combine(outputFolder, PlaylistFile),
        ]);
        return new ProgramCommandResult(args, partsList, subtitlePartsList, audio, subtitle, logoIn is not null);
    }

    /// <summary>
    /// <c>null</c> = no logo input; <c>""</c> = always; else the <c>enable</c> expression of the windows
    /// <c>[k x 600, k x 600 + 15)</c> s after the content program's start, relative to the process start.
    /// </summary>
    private static string? LogoEnable(LogoMode mode, ProgramRole role, decimal intoProgram, decimal duration)
    {
        if (mode == LogoMode.Always)
            return "";
        if (role != ProgramRole.Content)
            return null;
        var windows = new List<string>();
        for (var k = 0; (k * LogoIntervalSeconds) - intoProgram < duration; k++)
        {
            var from = (k * LogoIntervalSeconds) - intoProgram;
            var to = from + LogoShowSeconds;
            if (to > 0)
                windows.Add($"between(t,{Num(Math.Max(0, from))},{Num(to)})");
        }
        return windows.Count == 0 ? null : string.Join('+', windows);
    }

    private static string VideoGraph(ProgramSource source, ProgramSubtitle? subtitle, LiveTvProfile profile, ProgramEncoder encoder, string family,
        string videoIn, string? overlayIn, decimal seek, int? logoIn, string? logoEnable, LogoPosition position)
    {
        var size = $"{Int(profile.Width)}:{Int(profile.Height)}";
        var head = videoIn;
        var pre = new List<string>();
        if (source is { IsSlate: false, Video: { } video })
        {
            if (overlayIn is not null)
            {
                head += overlayIn;
                pre.Add("overlay=eof_action=pass");
            }
            if (SquarePixels(video) is { } square)
                pre.Add(square);
            pre.AddRange([$"scale={size}:force_original_aspect_ratio=decrease", $"pad={size}:-1:-1", "setsar=1"]);
            if (IsHdr(video) && ToneMapping(encoder.Filters) is { } toneMapping)
                pre.Add(toneMapping);
            if (subtitle is { Image: false })
            {
                var file = HlsCommand.Escape(subtitle.ExternalPath ?? source.Parts[0].Path);
                var filter = subtitle.External ? $"subtitles=filename={file}" : $"subtitles=filename={file}:si={Int(EmbeddedSubtitleIndex(source, subtitle))}";
                pre.AddRange([$"setpts=PTS+{Num(seek)}/TB", filter, $"setpts=PTS-{Num(seek)}/TB"]);
            }
            // Containers often outlast their video (audio tail); the last frame fills up to -t, so the boundary cell has no gap.
            pre.AddRange([$"fps={Int(profile.Fps)}", "tpad=stop=-1:stop_mode=clone"]);
        }
        var post = new List<string> { family is HardwareKinds.Vaapi or HardwareKinds.Qsv ? "format=nv12" : "format=yuv420p", ColorTags };
        if (family == HardwareKinds.Vaapi)
            post.Add("hwupload");
        else if (family == HardwareKinds.Qsv)
            post.Add("hwupload=extra_hw_frames=64");
        if (logoIn is not { } logo)
            return $"{head}{string.Join(',', pre.Concat(post))}[v]";

        var margin = Int(profile.Height / 24);
        var place = position switch
        {
            LogoPosition.TopLeft => $"{margin}:{margin}",
            LogoPosition.TopRight => $"W-w-{margin}:{margin}",
            LogoPosition.BottomLeft => $"{margin}:H-h-{margin}",
            _ => $"W-w-{margin}:H-h-{margin}",
        };
        var overlay = string.IsNullOrEmpty(logoEnable) ? $"overlay={place}" : $"overlay={place}:enable='{logoEnable}'";
        var logoChain = $"[{Int(logo)}:v]scale=-2:{Int(Even(profile.Height / 10.0))}[logo]";
        var main = pre.Count > 0 ? $"{head}{string.Join(',', pre)}[vb];" : "";
        var mainIn = pre.Count > 0 ? "[vb]" : head;
        return $"{logoChain};{main}{mainIn}[logo]{overlay},{string.Join(',', post)}[v]";
    }

    private static string AudioGraph(string audioIn, bool loudnorm, bool downmix)
    {
        var chain = new List<string>();
        if (downmix)
            chain.Add(DownmixFilter.Stereo);
        chain.AddRange([$"aresample={Int(AudioSampleRate)}", "aformat=sample_fmts=fltp:channel_layouts=stereo"]);
        // loudnorm stamps its end-of-input flush (the last ~3 s) 89 ms late (jellyfin-ffmpeg 8.1.3, measured): the
        // samples are all there, so their count restores the timestamps (start pts kept, gapless audio, A/V in sync).
        if (loudnorm)
            chain.AddRange(["loudnorm=I=-23:TP=-2:LRA=11", $"aresample={Int(AudioSampleRate)}", "asetpts=STARTPTS+N/SR/TB"]);
        chain.Add("apad");
        // AAC priming: the encoder starts one frame early; shifting by it lets audio and video start together (LIVE_TV S1).
        chain.Add($"asetpts=PTS+{Int(AacFrameSamples)}/{Int(AudioSampleRate)}/TB");
        return $"{audioIn}{string.Join(',', chain)}[a]";
    }

    private static List<string> VideoEncoding(string encoderName, string family, LiveTvProfile profile, string keyframes)
    {
        var args = new List<string> { "-c:v", encoderName };
        switch (family)
        {
            case HardwareKinds.Nvenc:
                args.AddRange(["-preset", "p4", "-forced-idr", "1", "-no-scenecut", "1", "-g", "999999", "-rc", "vbr"]);
                break;
            case HardwareKinds.Vaapi:
                args.AddRange(["-g", "999999"]);
                break;
            case HardwareKinds.Qsv:
                args.AddRange(["-preset", "veryfast", "-g", "999999"]);
                break;
            default:
                args.AddRange(["-preset", "veryfast", "-g", "999999", "-keyint_min", "1", "-sc_threshold", "0"]);
                break;
        }
        var bitrate = profile.VideoBitrate.ToString(Inv);
        // No B-frames: the decode time of a keyframe then equals its cut point, so audio before it stays in the fragment
        // before; with B-frames a crash restart lost that audio tail (85 ms gap measured in ChannelRunFailureTests).
        args.AddRange(["-bf", "0", "-profile:v", "high", "-level:v", Int(Level(profile)), "-b:v", bitrate, "-maxrate", bitrate,
            "-bufsize", (profile.VideoBitrate * 2).ToString(Inv), "-force_key_frames", keyframes]);
        return args;
    }

    /// <summary>Grid points of the rest of the program relative to the process start, floored to microseconds so FFmpeg never rounds past the frame.</summary>
    private static string KeyframeTimes(SegmentGrid grid, FrameGrid frames, ProgramSource source, DateTimeOffset processStart, long startFrame) =>
        string.Join(',', grid.GridPointsIn(processStart, source.EndsAt)
            .Select(p => Math.Floor(frames.SecondsOf(Math.Max(0, frames.FrameOf(p) - startFrame)) * 1_000_000m) / 1_000_000m)
            .Distinct()
            .Select(Num));

    private static int Level(LiveTvProfile profile)
    {
        var frameMbs = (long)((profile.Width + 15) / 16) * ((profile.Height + 15) / 16);
        var perSecond = frameMbs * profile.Fps;
        return H264Levels.FirstOrDefault(l => frameMbs <= l.FrameMbs && perSecond <= l.MbsPerSecond, H264Levels[^1]).Level;
    }

    private static string? SquarePixels(ProgramVideo video)
    {
        if (video.SampleAspect?.Split(':') is not [var n, var d]
            || !int.TryParse(n, NumberStyles.None, Inv, out var num) || !int.TryParse(d, NumberStyles.None, Inv, out var den)
            || num <= 0 || den <= 0 || num == den)
            return null;
        return video is { Width: > 0 and var width, Height: > 0 and var height }
            ? $"scale={Int(Even((double)width * num / den))}:{Int(height)},setsar=1"
            : "scale='trunc(iw*sar/2)*2':ih,setsar=1";
    }

    private static bool IsHdr(ProgramVideo video) =>
        !string.IsNullOrEmpty(video.VideoRange) && !string.Equals(video.VideoRange, "sdr", StringComparison.OrdinalIgnoreCase);

    private static string? ToneMapping(IReadOnlySet<string> filters)
    {
        if (filters.Contains("tonemapx"))
            return "tonemapx=tonemap=bt2390:transfer=bt709:matrix=bt709:primaries=bt709:range=tv:format=yuv420p";
        if (filters.Contains("zscale") && filters.Contains("tonemap"))
            return "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv";
        return null;
    }

    /// <summary>Index among the embedded subtitle streams, what the <c>subtitles</c> filter calls <c>si</c>.</summary>
    private static int EmbeddedSubtitleIndex(ProgramSource source, ProgramSubtitle subtitle) =>
        source.Subtitles.Count(s => !s.External && s.Index < subtitle.Index);

    private static bool IsVobSubIndex(string path) => Path.GetExtension(path).Equals(".idx", StringComparison.OrdinalIgnoreCase);

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2);

    private static string Int(long value) => value.ToString(Inv);

    private static string Num(decimal value) => value.ToString("0.######", Inv);
}
