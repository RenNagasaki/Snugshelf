using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// A source file for the channel run tests (<see cref="LiveMedia.CreateAsync"/>): frame rate as a fraction
/// (<c>24000/1001</c>), size, sample aspect, audio channels per track (0 = no audio; track i is a sine of
/// <see cref="AudioFrequencies"/>[i], default 440 + 110 x i Hz, languages from <see cref="AudioLanguages"/>), B-frames, a
/// start time offset (MP4 only) and SRT cues as (from, to) seconds (MKV only, one embedded track per language of
/// <see cref="SubtitleLanguages"/>, default one in <see cref="SubtitleLanguage"/>), an external VobSub <c>.sub</c> in
/// <see cref="VobSubLanguage"/> (<see cref="TestMedia.WriteVobSubAsync"/>: from 1 s every 4 s for 2 s). <see cref="Pattern"/>
/// is the lavfi picture.
/// </summary>
public sealed record LiveMediaSpec(
    double Seconds,
    string Container = "mkv",
    string Rate = "25",
    int Width = 320,
    int Height = 180,
    string? SampleAspect = null,
    int AudioChannels = 2,
    IReadOnlyList<string>? AudioLanguages = null,
    int BFrames = 0,
    double StartTime = 0,
    IReadOnlyList<(double From, double To)>? Cues = null,
    string? SubtitleLanguage = null,
    string Pattern = "testsrc2",
    string? VobSubLanguage = null,
    IReadOnlyList<int>? AudioFrequencies = null,
    IReadOnlyList<string>? SubtitleLanguages = null)
{
    public IReadOnlyList<string> Audio => AudioChannels == 0 ? [] : AudioLanguages ?? ["eng"];

    public int Frequency(int track) => AudioFrequencies?[track] ?? 440 + (110 * track);

    public IReadOnlyList<string?> Subtitles => Cues is not { Count: > 0 } ? [] : SubtitleLanguages is { } languages ? [.. languages] : [SubtitleLanguage];
}

/// <summary>Generated file with the streams as the scanner would record them.</summary>
public sealed record LiveMediaFile(string Path, IReadOnlyList<MediaStream> Streams);

/// <summary>Generates short sources with the installed ffmpeg (two threads at most); skips the test without ffmpeg.</summary>
public static class LiveMedia
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<LiveMediaFile> CreateAsync(string folder, LiveMediaSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
        {
            Assert.Skip("ffmpeg not found (tools/install-jellyfin-ffmpeg.sh or PATH).");
            throw new InvalidOperationException("unreachable");
        }
        Directory.CreateDirectory(folder);
        var name = $"live-{Guid.NewGuid():N}";
        var path = Path.Combine(folder, $"{name}.{spec.Container}");
        var seconds = spec.Seconds.ToString("0.###", Inv);
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-threads", "2",
            "-f", "lavfi", "-i", $"{spec.Pattern}{(spec.Pattern.Contains('=', StringComparison.Ordinal) ? ':' : '=')}size={spec.Width}x{spec.Height}:rate={spec.Rate}:duration={seconds}" };
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={spec.Frequency(i).ToString(Inv)}:sample_rate=48000:duration={seconds}"]);
        string? srt = null;
        if (spec.Cues is { Count: > 0 } cues)
        {
            srt = Path.Combine(folder, $"{name}.srt");
            await File.WriteAllLinesAsync(srt, cues.SelectMany((c, i) => new[]
            {
                (i + 1).ToString(Inv), $"{Stamp(c.From)} --> {Stamp(c.To)}", "LIVE TEST SUBTITLE", "",
            }), cancellationToken);
            args.AddRange(["-i", srt]);
        }
        args.AddRange(["-map", "0:v"]);
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-map", $"{(i + 1).ToString(Inv)}:a"]);
        if (srt is not null)
        {
            foreach (var _ in spec.Subtitles)
                args.AddRange(["-map", $"{(spec.Audio.Count + 1).ToString(Inv)}:s"]);
            args.AddRange(["-c:s", "srt"]);
        }
        var filters = spec.SampleAspect is { } sar ? $"setsar={sar.Replace(':', '/')}" : "null";
        args.AddRange(["-vf", filters, "-c:v", "libx264", "-preset", "ultrafast", "-profile:v", "high", "-pix_fmt", "yuv420p", "-g", "48",
            "-bf", spec.BFrames.ToString(Inv)]);
        if (spec.BFrames == 0)
            args.AddRange(["-x264-params", "bframes=0"]);
        if (spec.Audio.Count > 0)
        {
            args.AddRange(["-c:a", "aac", "-ac", spec.AudioChannels.ToString(Inv), "-b:a", spec.AudioChannels > 2 ? "192k" : "96k"]);
            for (var i = 0; i < spec.Audio.Count; i++)
                args.AddRange([$"-metadata:s:a:{i.ToString(Inv)}", $"language={spec.Audio[i]}"]);
        }
        for (var i = 0; i < spec.Subtitles.Count; i++)
        {
            if (spec.Subtitles[i] is { } language)
                args.AddRange([$"-metadata:s:s:{i.ToString(Inv)}", $"language={language}"]);
        }
        if (spec.StartTime > 0)
            args.AddRange(["-output_ts_offset", spec.StartTime.ToString("0.###", Inv)]);
        if (spec.Container == "mp4")
            args.AddRange(["-movflags", "+faststart"]);
        args.Add(path);
        var result = await FfmpegTools.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(1), cancellationToken);
        if (srt is not null)
            File.Delete(srt);
        Assert.True(result.ExitCode == 0, $"ffmpeg failed: {result.Errors}");

        var streams = new List<MediaStream>
        {
            new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", BitDepth = 8, Width = spec.Width, Height = spec.Height },
        };
        for (var i = 0; i < spec.Audio.Count; i++)
        {
            streams.Add(new MediaStream
            {
                Index = i + 1, Type = MediaStreamType.Audio, Codec = "aac", Language = spec.Audio[i], Channels = spec.AudioChannels, IsDefault = i == 0,
                SampleRate = 48_000,
            });
        }
        for (var i = 0; i < spec.Subtitles.Count; i++)
        {
            streams.Add(new MediaStream
            {
                Index = spec.Audio.Count + 1 + i, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = spec.Subtitles[i],
            });
        }
        if (spec.VobSubLanguage is { } vobsub)
        {
            var sub = Path.Combine(folder, $"{name}.{vobsub}.sub");
            await TestMedia.WriteVobSubAsync(sub, (int)spec.Seconds, cancellationToken);
            streams.Add(new MediaStream { Index = 1001, Type = MediaStreamType.Subtitle, Codec = "dvd_subtitle", Language = vobsub, ExternalPath = sub });
        }
        return new LiveMediaFile(path, streams);
    }

    private static string Stamp(double seconds) =>
        TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\,fff", Inv);
}
