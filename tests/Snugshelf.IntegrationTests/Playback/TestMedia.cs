using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Beschreibung einer Testdatei für <see cref="TestMedia.CreateAsync"/>: Container <c>mkv</c> oder <c>mp4</c>, Länge,
/// Auflösung, Keyframe-Abstand (<see cref="GopSeconds"/>, für Remux-Segmentgrenzen), Audiospuren je Sprache (ISO 639-2/B),
/// eine eingebettete SRT-Spur (nur MKV), eine externe <c>.srt</c> und eine externe VobSub-<c>.sub</c>
/// (<see cref="TestMedia.WriteVobSubAsync"/>) neben der Datei. <see cref="Pattern"/>: Bildquelle von <c>lavfi</c>
/// (Standard <c>testsrc2</c>, z. B. <c>color=c=black</c> für Pixelprüfungen). <see cref="EmbeddedAss"/>: an embedded ASS track
/// (script text, after the SRT), <see cref="Attachments"/>: MKV attachments such as fonts (D134). <see cref="OpenGop"/>: <c>hevc</c> (libx265) oder
/// <c>h264</c> (libx264) mit offener GOP und B-Frames, nach jedem Keyframe außer dem ersten folgen Leading Pictures mit kleinerer PTS.
/// </summary>
public sealed record TestMediaSpec(
    string Container = "mkv",
    int Seconds = 4,
    int Width = 320,
    int Height = 180,
    int GopSeconds = 2,
    IReadOnlyList<string>? AudioLanguages = null,
    string? EmbeddedSubtitleLanguage = null,
    string? ExternalSubtitleLanguage = null,
    string? ExternalVobSubLanguage = null,
    string Pattern = "testsrc2",
    string AudioCodec = "aac",
    int AudioChannels = 2,
    int SampleRate = 48_000,
    bool VobSubIndex = false,
    string? OpenGop = null,
    string? EmbeddedAss = null,
    string? EmbeddedAssLanguage = null,
    IReadOnlyList<TestMediaAttachment>? Attachments = null)
{
    public IReadOnlyList<string> Audio => AudioLanguages ?? ["ger"];
}

/// <summary>An MKV attachment of <see cref="TestMediaSpec.Attachments"/>: bytes with the <c>filename</c> and <c>mimetype</c> tags.</summary>
public sealed record TestMediaAttachment(byte[] Bytes, string FileName, string MimeType);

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
    int? BitDepth = null,
    int? Width = null,
    int? Height = null,
    int? SampleRate = null);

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
        if ((spec.EmbeddedSubtitleLanguage is not null || spec.EmbeddedAss is not null || spec.Attachments is { Count: > 0 }) && spec.Container != "mkv")
            throw new ArgumentException("Embedded subtitles and attachments need mkv.", nameof(spec));

        Directory.CreateDirectory(folder);
        var name = $"test-{Guid.NewGuid():N}";
        var path = Path.Combine(folder, $"{name}.{spec.Container}");
        var inv = CultureInfo.InvariantCulture;
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-threads", "2",
            "-f", "lavfi", "-i", $"{spec.Pattern}{(spec.Pattern.Contains('=', StringComparison.Ordinal) ? ':' : '=')}size={spec.Width}x{spec.Height}:rate=24:duration={spec.Seconds.ToString(inv)}" };
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={(440 + (110 * i)).ToString(inv)}:sample_rate={spec.SampleRate.ToString(inv)}:duration={spec.Seconds.ToString(inv)}"]);
        string? embedded = null;
        if (spec.EmbeddedSubtitleLanguage is not null)
        {
            embedded = Path.Combine(folder, $"{name}.embedded.srt");
            await WriteSrtAsync(embedded, spec.Seconds, cancellationToken);
            args.AddRange(["-i", embedded]);
        }
        string? embeddedAss = null;
        if (spec.EmbeddedAss is not null)
        {
            embeddedAss = Path.Combine(folder, $"{name}.embedded.ass");
            await File.WriteAllTextAsync(embeddedAss, spec.EmbeddedAss, cancellationToken);
            args.AddRange(["-i", embeddedAss]);
        }

        args.AddRange(["-map", "0:v"]);
        for (var i = 0; i < spec.Audio.Count; i++)
            args.AddRange(["-map", $"{(i + 1).ToString(inv)}:a"]);
        if (embedded is not null)
            args.AddRange(["-map", $"{(spec.Audio.Count + 1).ToString(inv)}:s"]);
        var assInput = spec.Audio.Count + 1 + (embedded is null ? 0 : 1);
        if (embeddedAss is not null)
            args.AddRange(["-map", $"{assInput.ToString(inv)}:s"]);
        var keyint = (spec.GopSeconds * 24).ToString(inv);
        var minKeyint = (spec.GopSeconds * 12).ToString(inv);
        args.AddRange(spec.OpenGop switch
        {
            null => ["-c:v", "libx264", "-preset", "ultrafast", "-profile:v", "high", "-g", keyint, "-keyint_min", keyint, "-sc_threshold", "0"],
            "hevc" => ["-c:v", "libx265", "-preset", "ultrafast", "-x265-params", $"open-gop=1:keyint={keyint}:min-keyint={minKeyint}:bframes=4:scenecut=0:log-level=error"],
            "h264" => ["-c:v", "libx264", "-preset", "ultrafast", "-profile:v", "high", "-g", keyint, "-keyint_min", minKeyint, "-sc_threshold", "0", "-bf", "4",
                "-x264-params", "open_gop=1"],
            _ => throw new ArgumentException("OpenGop must be hevc or h264.", nameof(spec)),
        });
        if (spec.OpenGop == "hevc" && spec.Container == "mp4")
            args.AddRange(["-tag:v", "hvc1"]);
        args.AddRange(["-pix_fmt", "yuv420p",
            "-c:a", spec.AudioCodec, "-ac", spec.AudioChannels.ToString(inv), "-b:a", spec.AudioChannels > 2 ? "192k" : "96k"]);
        if (embedded is not null && embeddedAss is null)
            args.AddRange(["-c:s", "srt"]);
        if (embedded is not null && embeddedAss is not null)
            args.AddRange(["-c:s:0", "srt", "-c:s:1", "copy"]);
        if (embedded is null && embeddedAss is not null)
            args.AddRange(["-c:s", "copy"]);
        var streams = new List<TestMediaStream>
        {
            new(0, MediaStreamType.Video, spec.OpenGop ?? "h264", Profile: spec.OpenGop == "hevc" ? "Main" : "High", BitDepth: 8, Width: spec.Width, Height: spec.Height),
        };
        for (var i = 0; i < spec.Audio.Count; i++)
        {
            args.AddRange([$"-metadata:s:a:{i.ToString(inv)}", $"language={spec.Audio[i]}"]);
            streams.Add(new TestMediaStream(i + 1, MediaStreamType.Audio, spec.AudioCodec, spec.Audio[i], spec.AudioChannels, IsDefault: i == 0,
                SampleRate: spec.SampleRate));
        }
        if (embedded is not null)
        {
            args.AddRange(["-metadata:s:s:0", $"language={spec.EmbeddedSubtitleLanguage}"]);
            streams.Add(new TestMediaStream(spec.Audio.Count + 1, MediaStreamType.Subtitle, "subrip", spec.EmbeddedSubtitleLanguage));
        }
        if (embeddedAss is not null)
        {
            var subtitleIndex = embedded is null ? 0 : 1;
            if (spec.EmbeddedAssLanguage is not null)
                args.AddRange([$"-metadata:s:s:{subtitleIndex.ToString(inv)}", $"language={spec.EmbeddedAssLanguage}"]);
            streams.Add(new TestMediaStream(spec.Audio.Count + 1 + subtitleIndex, MediaStreamType.Subtitle, "ass", spec.EmbeddedAssLanguage));
        }
        var attachmentFiles = new List<string>();
        foreach (var (attachment, i) in (spec.Attachments ?? []).Select((a, i) => (a, i)))
        {
            var file = Path.Combine(folder, $"{name}.attachment{i.ToString(inv)}.bin");
            await File.WriteAllBytesAsync(file, attachment.Bytes, cancellationToken);
            attachmentFiles.Add(file);
            var tag = $"-metadata:s:t:{i.ToString(inv)}";
            args.AddRange(["-attach", file, tag, $"mimetype={attachment.MimeType}", tag, $"filename={attachment.FileName}"]);
        }
        if (spec.Container == "mp4")
            args.AddRange(["-movflags", "+faststart"]);
        args.Add(path);

        var result = await FfmpegTools.RunAsync(ffmpeg, args, Timeout, cancellationToken);
        foreach (var input in attachmentFiles.Append(embedded).Append(embeddedAss).OfType<string>())
            File.Delete(input);
        Assert.True(result.ExitCode == 0, $"ffmpeg failed: {result.Errors}");

        if (spec.ExternalSubtitleLanguage is { } external)
        {
            // Wie der Scanner: Index ab 1000 für externe Untertitel (ExternalIndexBase), Sprache aus dem Dateinamen.
            var srt = Path.Combine(folder, $"{name}.{external}.srt");
            await WriteSrtAsync(srt, spec.Seconds, cancellationToken);
            streams.Add(new TestMediaStream(1000, MediaStreamType.Subtitle, "subrip", external, ExternalPath: srt));
        }
        if (spec.ExternalVobSubLanguage is { } vobsub)
        {
            var sub = Path.Combine(folder, $"{name}.{vobsub}.sub");
            await WriteVobSubAsync(sub, spec.Seconds, cancellationToken);
            // Mit .idx ist sie die Spur, wie beim Scanner (D88 Nachzug 2).
            var track = sub;
            if (spec.VobSubIndex)
            {
                track = Path.ChangeExtension(sub, ".idx");
                await WriteVobSubIndexAsync(track, spec, vobsub, cancellationToken);
            }
            streams.Add(new TestMediaStream(1001, MediaStreamType.Subtitle, "dvd_subtitle", vobsub, ExternalPath: track));
        }
        return new GeneratedMedia(path, streams);
    }

    /// <summary>Rechteck der VobSub-Untertitel aus <see cref="WriteVobSubAsync"/> (x, y, Breite, Höhe), ab Auflösung 320x180.</summary>
    public static (int X, int Y, int Width, int Height) VobSubBox => (80, 40, 160, 100);

    /// <summary>Anzeigedauer eines VobSub-Untertitels in Sekunden.</summary>
    public const int VobSubSeconds = 2;

    /// <summary>
    /// Eine VobSub-<c>.sub</c> (MPEG-PS, je Untertitel ein Pack mit einem DVD-SPU) ab Sekunde 1 alle 4 s für
    /// <see cref="VobSubSeconds"/> s: ein deckendes Rechteck <see cref="VobSubBox"/> in Farbe 1. FFmpeg kann Bild-Untertitel
    /// nicht aus Text erzeugen, deshalb von Hand. Ohne <c>.idx</c> rät der Decoder die Palette (eine deckende Farbe = weiß).
    /// </summary>
    public static Task WriteVobSubAsync(string path, int seconds, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        for (var start = 1; start + VobSubSeconds <= seconds; start += 4)
            WritePack(output, start * 90_000L, Spu(VobSubBox, VobSubSeconds * 1000));
        return File.WriteAllBytesAsync(path, output.ToArray(), cancellationToken);
    }

    /// <summary>DVD-SPU: Größe, Versatz der Steuerfolgen, RLE je Halbbild (jede Zeile „Farbe 1 bis zum Zeilenende“), Start, Ende.</summary>
    private static byte[] Spu((int X, int Y, int Width, int Height) box, int milliseconds)
    {
        var rle = new byte[box.Height / 2 * 2];
        for (var i = 1; i < rle.Length; i += 2)
            rle[i] = 0x01;
        const int top = 4;
        var bottom = top + rle.Length;
        var control = bottom + rle.Length;
        var (x2, y2) = (box.X + box.Width - 1, box.Y + box.Height - 1);
        byte[] Start(int next) =>
        [
            0, 0, (byte)(next >> 8), (byte)next,
            0x03, 0x00, 0x10, // Farbe 1 → Palette 1
            0x04, 0x00, 0xF0, // nur Farbe 1 deckend
            0x05, (byte)(box.X >> 4), (byte)(((box.X & 15) << 4) | (x2 >> 8)), (byte)x2, (byte)(box.Y >> 4), (byte)(((box.Y & 15) << 4) | (y2 >> 8)), (byte)y2,
            0x06, top >> 8, top & 0xFF, (byte)(bottom >> 8), (byte)bottom,
            0x01, 0xFF,
        ];
        var stopControl = control + Start(0).Length;
        var delay = milliseconds * 90 / 1024;
        byte[] stop = [(byte)(delay >> 8), (byte)delay, (byte)(stopControl >> 8), (byte)stopControl, 0x02, 0xFF];
        var size = stopControl + stop.Length;
        return [(byte)(size >> 8), (byte)size, (byte)(control >> 8), (byte)control, .. rle, .. rle, .. Start(stopControl), .. stop];
    }

    /// <summary>Ein 2048-Byte-Pack: Pack-Header, PES private stream 1 (Unterstrom 0x20) mit PTS, Rest Padding.</summary>
    private static void WritePack(MemoryStream output, long pts, byte[] spu)
    {
        byte[] header = [0x81, 0x80, 0x05, (byte)(0x21 | ((pts >> 29) & 0x0E)), (byte)(pts >> 22), (byte)(((pts >> 14) & 0xFE) | 1), (byte)(pts >> 7),
            (byte)(((pts << 1) & 0xFE) | 1), 0x20];
        var pesLength = header.Length + spu.Length;
        byte[] pack = [0x00, 0x00, 0x01, 0xBA, 0x44, 0x00, 0x04, 0x00, 0x04, 0x01, 0x01, 0x89, 0xC3, 0xF8,
            0x00, 0x00, 0x01, 0xBD, (byte)(pesLength >> 8), (byte)pesLength, .. header, .. spu];
        var padding = 2048 - pack.Length - 6;
        output.Write(pack);
        output.Write([0x00, 0x00, 0x01, 0xBE, (byte)(padding >> 8), (byte)padding]);
        output.Write(Enumerable.Repeat((byte)0xFF, padding).ToArray());
    }

    /// <summary>Helligkeit von Farbe 1 der Palette aus <see cref="WriteVobSubIndexAsync"/> (grau 808080).</summary>
    public const int VobSubIndexLuma = 128;

    /// <summary>
    /// Die <c>.idx</c> zu <see cref="WriteVobSubAsync"/>: Größe, Palette (Farbe 1 grau, ohne <c>.idx</c> rät der Decoder
    /// weiß), Sprache und je Untertitel Zeit und Position des Packs (alle 2048 Byte).
    /// </summary>
    public static Task WriteVobSubIndexAsync(string path, TestMediaSpec spec, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            "# VobSub index file, v7 (do not modify this line!)",
            $"size: {spec.Width.ToString(inv)}x{spec.Height.ToString(inv)}",
            "org: 0, 0", "scale: 100%, 100%", "alpha: 100%", "smooth: OFF", "fadein/out: 0, 0", "align: OFF at LEFT TOP", "time offset: 0",
            "forced subs: OFF",
            "palette: 000000, 808080, " + string.Join(", ", Enumerable.Repeat("000000", 14)),
            "custom colors: OFF, tridx: 0000, colors: 000000, 000000, 000000, 000000",
            "langidx: 0",
            $"id: {language[..2]}, index: 0",
        };
        var pack = 0;
        for (var start = 1; start + VobSubSeconds <= spec.Seconds; start += 4)
            lines.Add($"timestamp: 00:00:{start.ToString("00", inv)}:000, filepos: {(pack++ * 2048).ToString("x9", inv)}");
        return File.WriteAllLinesAsync(path, lines, cancellationToken);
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
