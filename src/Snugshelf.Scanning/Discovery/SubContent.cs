using System.Text;
using System.Text.RegularExpressions;
using Snugshelf.Core.Playback;

namespace Snugshelf.Scanning.Discovery;

/// <summary>
/// Inhalt einer <c>.sub</c> ohne <c>.idx</c> (D89): Die Endung teilen sich VobSub (MPEG-PS, Bild) und die Textformate
/// MicroDVD (<c>{1}{25}Text</c>) und SubViewer 2 (<c>[INFORMATION]</c>, <c>00:00:01.00,00:00:02.00</c>). Gelesen wird
/// nur der Anfang (<see cref="SampleBytes"/>).
/// </summary>
internal static partial class SubContent
{
    public const int SampleBytes = 4096;

    /// <summary>MPEG-PS-Packheader, mit dem jede VobSub-<c>.sub</c> beginnt.</summary>
    private static readonly byte[] PackHeader = [0x00, 0x00, 0x01, 0xBA];

    [GeneratedRegex(@"^\{\d+\}\{\d*\}", RegexOptions.CultureInvariant)]
    private static partial Regex MicroDvdLine();

    [GeneratedRegex(@"^\d{1,2}:\d{2}:\d{2}\.\d{2},\d{1,2}:\d{2}:\d{2}\.\d{2}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SubViewerTiming();

    /// <summary>
    /// Codec wie ffprobe ihn nennt, <c>null</c> = weder VobSub noch ein bekanntes Textformat (keine Spur). Eine unlesbare
    /// Datei gilt weiter als VobSub, damit eine kurz nicht erreichbare Platte die Spur nicht bei jedem Scan ersetzt.
    /// </summary>
    public static string? Detect(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] sample;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1);
            sample = new byte[SampleBytes];
            var read = 0;
            while (read < sample.Length && stream.Read(sample, read, sample.Length - read) is > 0 and var n)
                read += n;
            Array.Resize(ref sample, read);
        }
        catch (IOException)
        {
            return SubtitleCodecs.DvdSubtitle;
        }
        catch (UnauthorizedAccessException)
        {
            return SubtitleCodecs.DvdSubtitle;
        }
        return Classify(sample);
    }

    /// <summary>Wie <see cref="Detect"/> für den schon gelesenen Anfang einer Datei.</summary>
    public static string? Classify(ReadOnlySpan<byte> sample)
    {
        if (sample.StartsWith(PackHeader))
            return SubtitleCodecs.DvdSubtitle;
        foreach (var raw in Lines(sample))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (MicroDvdLine().IsMatch(line))
                return SubtitleCodecs.MicroDvd;
            if (line.Equals("[INFORMATION]", StringComparison.OrdinalIgnoreCase) || line.Equals("[SUBTITLE]", StringComparison.OrdinalIgnoreCase)
                || SubViewerTiming().IsMatch(line))
                return SubtitleCodecs.SubViewer;
            // Die erste nicht-leere Zeile entscheidet: Beide Formate beginnen damit, Text davor ist kein Untertitel.
            return null;
        }
        return null;
    }

    private static string[] Lines(ReadOnlySpan<byte> sample)
    {
        if (sample.StartsWith((byte[])[0xEF, 0xBB, 0xBF]))
            sample = sample[3..];
        // Latin1 bildet jedes Byte ab, die Muster bestehen nur aus ASCII. Die letzte Zeile kann abgeschnitten sein.
        return Encoding.Latin1.GetString(sample).Split('\n');
    }
}
