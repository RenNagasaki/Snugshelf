using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Keyframes einer Quelldatei für die Segmentgrenzen beim Remux (H-5): ffprobe über die Pakete der Videospur, Ergebnis
/// unter <c>{Paths:Cache}/keyframes/{fileId:N}-{mtime}.txt</c>. Erste Zeile Startzeit und Länge, danach je Zeile ein
/// Keyframe (Sekunden, invariant). ffprobe liest dabei die ganze Datei (bei großen Dateien auf HDD Minuten, Befund für
/// den Nachzug: Cues bei MKV lesen oder beim Scan vorberechnen).
/// </summary>
public sealed class KeyframeIndex(SnugshelfSettings settings)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Keyframes der Spur <paramref name="videoIndex"/> (absoluter Stream-Index), aus dem Cache oder per ffprobe.</summary>
    public async Task<KeyframeList> GetAsync(Guid fileId, string path, DateTimeOffset mtime, int videoIndex, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(settings.Paths.Cache, "keyframes");
        var cache = Path.Combine(directory, $"{fileId:N}-{mtime.UtcTicks.ToString(CultureInfo.InvariantCulture)}-{videoIndex.ToString(CultureInfo.InvariantCulture)}.txt");
        if (File.Exists(cache) && Read(await File.ReadAllLinesAsync(cache, cancellationToken).ConfigureAwait(false)) is { } cached)
            return cached;

        var (start, duration) = await ProbeFormatAsync(path, cancellationToken).ConfigureAwait(false);
        var ffprobe = FfmpegTools.Ffprobe ?? throw new InvalidOperationException("ffprobe not found.");
        var result = await FfmpegTools.RunAsync(ffprobe,
            ["-v", "error", "-select_streams", videoIndex.ToString(CultureInfo.InvariantCulture), "-show_entries", "packet=pts_time,flags",
                "-of", "csv=p=0", path], ProbeTimeout, cancellationToken).ConfigureAwait(false);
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
        keyframes.Sort();
        var list = new KeyframeList(start, duration, keyframes);

        Directory.CreateDirectory(directory);
        var temp = cache + ".tmp";
        await File.WriteAllLinesAsync(temp, Write(list), cancellationToken).ConfigureAwait(false);
        File.Move(temp, cache, overwrite: true);
        return list;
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
