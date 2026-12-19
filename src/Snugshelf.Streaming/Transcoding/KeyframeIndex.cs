using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Keyframes einer Quelldatei für die Segmentgrenzen beim Remux (H-5): ffprobe über die Pakete der Videospur, Ergebnis
/// unter <c>{Paths:Cache}/keyframes/{fileId:N}-{mtime}.txt</c>. Erste Zeile Startzeit und Länge, danach je Zeile ein
/// Keyframe (Sekunden, invariant). Matroska/WebM zuerst aus den Cues (<see cref="MatroskaCues"/>, liest nur Kopf und
/// Index), geprüft per Stichprobe; sonst (MP4, keine oder lückenhafte Cues) ffprobe über die ganze Datei.
/// </summary>
public sealed class KeyframeIndex(SnugshelfSettings settings)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Länge einer Stichprobe gegen die Cues (deckt auch 10-s-GOPs mit zwei Keyframes ab).</summary>
    public const int SampleSeconds = 12;

    private int _fromCues;
    private int _fullScans;

    /// <summary>Keyframes der Spur <paramref name="videoIndex"/> (absoluter Stream-Index), aus dem Cache oder per ffprobe.</summary>
    public async Task<KeyframeList> GetAsync(Guid fileId, string path, DateTimeOffset mtime, int videoIndex, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(settings.Paths.Cache, "keyframes");
        var cache = Path.Combine(directory, $"{fileId:N}-{mtime.UtcTicks.ToString(CultureInfo.InvariantCulture)}-{videoIndex.ToString(CultureInfo.InvariantCulture)}.txt");
        if (File.Exists(cache) && Read(await File.ReadAllLinesAsync(cache, cancellationToken).ConfigureAwait(false)) is { } cached)
            return cached;

        var (start, duration) = await ProbeFormatAsync(path, cancellationToken).ConfigureAwait(false);
        var keyframes = await FromCuesAsync(path, videoIndex, start, duration, cancellationToken).ConfigureAwait(false);
        if (keyframes is null)
        {
            Interlocked.Increment(ref _fullScans);
            keyframes = await ProbeKeyframesAsync(path, videoIndex, null, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            Interlocked.Increment(ref _fromCues);
        }
        keyframes.Sort();
        var list = new KeyframeList(start, duration, keyframes);

        Directory.CreateDirectory(directory);
        var temp = cache + ".tmp";
        await File.WriteAllLinesAsync(temp, Write(list), cancellationToken).ConfigureAwait(false);
        File.Move(temp, cache, overwrite: true);
        return list;
    }

    /// <summary>Zähler für Tests: Listen aus Matroska-Cues bzw. per ffprobe über die ganze Datei.</summary>
    public int FromCues => Volatile.Read(ref _fromCues);

    public int FullScans => Volatile.Read(ref _fullScans);

    /// <summary>
    /// Keyframes aus den Matroska-Cues, wenn zwei Stichproben (Anfang und Mitte, je <see cref="SampleSeconds"/>, ffprobe mit
    /// <c>-read_intervals</c> liest nur diese Stellen) genau dieselben Keyframes zeigen. Sonst <c>null</c> (voller Scan).
    /// </summary>
    private static async Task<List<double>?> FromCuesAsync(string path, int videoIndex, double start, double duration, CancellationToken cancellationToken)
    {
        IReadOnlyList<double>? cues;
        try
        {
            cues = await MatroskaCues.ReadAsync(path, videoIndex, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
        if (cues is null || cues.Count < 2)
            return null;
        var inv = CultureInfo.InvariantCulture;
        string[] windows = duration > 4 * SampleSeconds
            ? [$"%+{SampleSeconds.ToString(inv)}", $"{(start + (duration / 2)).ToString("0.###", inv)}%+{SampleSeconds.ToString(inv)}"]
            : [$"%+{SampleSeconds.ToString(inv)}"];
        foreach (var window in windows)
        {
            var sampled = await ProbeKeyframesAsync(path, videoIndex, window, cancellationToken).ConfigureAwait(false);
            if (!CuesCheck.Matches(cues, sampled))
                return null;
        }
        return [.. cues];
    }

    /// <summary>Keyframes per ffprobe, ganz oder nur im Bereich <paramref name="interval"/> (<c>-read_intervals</c>).</summary>
    public static async Task<List<double>> ProbeKeyframesAsync(string path, int videoIndex, string? interval, CancellationToken cancellationToken)
    {
        var ffprobe = FfmpegTools.Ffprobe ?? throw new InvalidOperationException("ffprobe not found.");
        List<string> args = ["-v", "error", "-select_streams", videoIndex.ToString(CultureInfo.InvariantCulture), "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0"];
        if (interval is not null)
            args.AddRange(["-read_intervals", interval]);
        args.Add(path);
        var result = await FfmpegTools.RunAsync(ffprobe, args, ProbeTimeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("ffprobe could not read the keyframes.");
        var keyframes = new List<double>();
        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',');
            if (parts.Length >= 2 && parts[1].Contains('K', StringComparison.Ordinal)
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
                keyframes.Add(time);
        }
        return keyframes;
    }

    /// <summary>Startzeit und Länge (<c>format.start_time</c>, <c>format.duration</c>), liest nur den Kopf.</summary>
    public static async Task<(double Start, double Duration)> ProbeFormatAsync(string path, CancellationToken cancellationToken)
    {
        var ffprobe = FfmpegTools.Ffprobe ?? throw new InvalidOperationException("ffprobe not found.");
        var result = await FfmpegTools.RunAsync(ffprobe, ["-v", "error", "-show_entries", "format=start_time,duration", "-of", "csv=p=0", path],
            TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("ffprobe could not read the file.");
        var parts = result.Output.Trim().Split(',');
        var start = parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0;
        var duration = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        return (start, duration);
    }

    private static IEnumerable<string> Write(KeyframeList list)
    {
        var inv = CultureInfo.InvariantCulture;
        yield return $"{list.StartTime.ToString("R", inv)} {list.Duration.ToString("R", inv)}";
        foreach (var keyframe in list.Keyframes)
            yield return keyframe.ToString("R", inv);
    }

    private static KeyframeList? Read(string[] lines)
    {
        if (lines.Length == 0)
            return null;
        var head = lines[0].Split(' ');
        if (head.Length != 2 || !double.TryParse(head[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var start)
            || !double.TryParse(head[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
            return null;
        var keyframes = new List<double>(lines.Length - 1);
        foreach (var line in lines.Skip(1))
        {
            if (!double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
                return null;
            keyframes.Add(time);
        }
        return new KeyframeList(start, duration, keyframes);
    }
}
