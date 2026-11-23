using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Beschreibung einer Testdatei für <see cref="TestMedia.CreateAsync"/>: Container <c>mkv</c> oder <c>mp4</c>, Länge,
/// Auflösung, Keyframe-Abstand (<see cref="GopSeconds"/>, für Remux-Segmentgrenzen), Audiospuren je Sprache (ISO 639-2/B),
/// eine eingebettete SRT-Spur (nur MKV) und eine externe <c>.srt</c> neben der Datei.
/// </summary>
public sealed record TestMediaSpec(
    string Container = "mkv",
    int Seconds = 4,
    int Width = 320,
    int Height = 180,
    int GopSeconds = 2,
    IReadOnlyList<string>? AudioLanguages = null,
    string? EmbeddedSubtitleLanguage = null,
    string? ExternalSubtitleLanguage = null)
{
    public IReadOnlyList<string> Audio => AudioLanguages ?? ["ger"];
}

/// <summary>Eine Spur der erzeugten Datei, so wie der Scanner sie anlegen würde.</summary>
public sealed record TestMediaStream(
    int Index,
    MediaStreamType Type,
    string Codec,
    string? Language = null,
    int? Channels = null,
    bool IsDefault = false,
    bool IsForced = false,
    string? ExternalPath = null,
    string? Profile = null,
    int? BitDepth = null);

/// <summary>Ergebnis von <see cref="TestMedia.CreateAsync"/>.</summary>
public sealed record GeneratedMedia(string Path, IReadOnlyList<TestMediaStream> Streams);

/// <summary>
/// Erzeugt kurze Testmedien zur Laufzeit mit dem installierten ffmpeg über <c>lavfi</c> (M3 Welle 0b, B-9): h264 (High,
/// 8 Bit, <c>ultrafast</c>) und je Sprache eine AAC-Stereospur mit eigenem Ton. Keine Binärdateien im Repo. Höchstens
/// zwei Threads je Aufruf (Ressourcen-Deckel). Ohne ffmpeg wird der Test übersprungen.
/// </summary>
public static class TestMedia
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    public static async Task<GeneratedMedia> CreateAsync(string folder, TestMediaSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(spec);
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
        {
            Assert.Skip("ffmpeg not found (tools/install-jellyfin-ffmpeg.sh or PATH).");
            throw new InvalidOperationException("unreachable");
        }
        if (spec.Container is not ("mkv" or "mp4"))
            throw new ArgumentException("Container must be mkv or mp4.", nameof(spec));
        if (spec.EmbeddedSubtitleLanguage is not null && spec.Container != "mkv")
            throw new ArgumentException("Embedded SRT needs mkv.", nameof(spec));

        Directory.CreateDirectory(folder);
        var name = $"test-{Guid.NewGuid():N}";
        var path = Path.Combine(folder, $"{name}.{spec.Container}");
        var inv = CultureInfo.InvariantCulture;
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-threads", "2",
            "-f", "lavfi", "-i", $"testsrc2=size={spec.Width}x{spec.Height}:rate=24:duration={spec.Seconds.ToString(inv)}" };
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={(440 + (110 * i)).ToString(inv)}:sample_rate=48000:duration={spec.Seconds.ToString(inv)}"]);
        string? embedded = null;
        if (spec.EmbeddedSubtitleLanguage is not null)
        {
            embedded = Path.Combine(folder, $"{name}.embedded.srt");
            await WriteSrtAsync(embedded, spec.Seconds, cancellationToken);
            args.AddRange(["-i", embedded]);
        }

        args.AddRange(["-map", "0:v"]);
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-map", $"{(i + 1).ToString(inv)}:a"]);
        if (embedded is not null)
            args.AddRange(["-map", $"{(spec.Audio.Count + 1).ToString(inv)}:s"]);
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-profile:v", "high", "-pix_fmt", "yuv420p",
            "-g", (spec.GopSeconds * 24).ToString(inv), "-keyint_min", (spec.GopSeconds * 24).ToString(inv), "-sc_threshold", "0",
            "-c:a", "aac", "-ac", "2", "-b:a", "96k"]);
        if (embedded is not null)
            args.AddRange(["-c:s", "srt"]);
        var streams = new List<TestMediaStream> { new(0, MediaStreamType.Video, "h264", Profile: "High", BitDepth: 8) };
        for (var i = 0; i < spec.Audio.Count; i++)
        {
            args.AddRange([$"-metadata:s:a:{i.ToString(inv)}", $"language={spec.Audio[i]}"]);
            streams.Add(new TestMediaStream(i + 1, MediaStreamType.Audio, "aac", spec.Audio[i], 2, IsDefault: i == 0));
        }
        if (embedded is not null)
        {
            args.AddRange(["-metadata:s:s:0", $"language={spec.EmbeddedSubtitleLanguage}"]);
            streams.Add(new TestMediaStream(spec.Audio.Count + 1, MediaStreamType.Subtitle, "subrip", spec.EmbeddedSubtitleLanguage));
        }
        if (spec.Container == "mp4")
            args.AddRange(["-movflags", "+faststart"]);
        args.Add(path);

        var result = await FfmpegTools.RunAsync(ffmpeg, args, Timeout, cancellationToken);
        if (embedded is not null)
            File.Delete(embedded);
        Assert.True(result.ExitCode == 0, $"ffmpeg failed: {result.Errors}");

        if (spec.ExternalSubtitleLanguage is { } external)
        {
            // Wie der Scanner: Index ab 1000 für externe Untertitel (ExternalIndexBase), Sprache aus dem Dateinamen.
            var srt = Path.Combine(folder, $"{name}.{external}.srt");
            await WriteSrtAsync(srt, spec.Seconds, cancellationToken);
            streams.Add(new TestMediaStream(1000, MediaStreamType.Subtitle, "subrip", external, ExternalPath: srt));
        }
        return new GeneratedMedia(path, streams);
    }

    /// <summary>Ein SRT mit einer Zeile je Sekunde.</summary>
    public static Task WriteSrtAsync(string path, int seconds, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        for (var i = 0; i < seconds; i++)
        {
            lines.Add((i + 1).ToString(CultureInfo.InvariantCulture));
            lines.Add($"00:00:{i:00},000 --> 00:00:{i:00},900");
            lines.Add($"Line {i + 1}");
            lines.Add(string.Empty);
        }
        return File.WriteAllLinesAsync(path, lines, cancellationToken);
    }
}
