using System.Text;
using System.Text.RegularExpressions;

namespace Snugshelf.Scanning.Discovery;

/// <summary>
/// Liest die Spuren einer VobSub-<c>.idx</c> (D88 Nachzug 2): je Zeile <c>id: de, index: 0</c> eine Spur, in derselben
/// Reihenfolge, in der der vobsub-Demuxer von FFmpeg seine Streams anlegt (auch eine <c>id:</c> ohne Zeitstempel zählt).
/// Die Sprache ist der Code vor dem Komma, <c>--</c> = unbekannt (<c>null</c>).
/// </summary>
internal static partial class VobSubIndex
{
    /// <summary>Größer ist keine echte <c>.idx</c> (eine Zeile je Untertitel, ein Film hat einige Tausend).</summary>
    private const long MaxBytes = 16 * 1024 * 1024;

    [GeneratedRegex(@"^\s*id:\s*([A-Za-z]{2,3}|--)?\s*,\s*index:\s*\d+", RegexOptions.CultureInvariant)]
    private static partial Regex IdLine();

    /// <summary>Sprachen der Spuren in Reihenfolge, leer bei einer unlesbaren, zu großen oder fremden Datei.</summary>
    public static IReadOnlyList<string?> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes)
                return [];
            return Parse(File.ReadLines(path, Encoding.Latin1));
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<string?> Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new List<string?>();
        foreach (var line in lines)
        {
            var match = IdLine().Match(line);
            if (!match.Success)
                continue;
            var language = match.Groups[1].Value;
            result.Add(language is "" or "--" ? null : language.ToLowerInvariant());
        }
        return result;
    }
}
