using System.Globalization;
using System.Xml;

namespace Snugshelf.Scanning.Discovery;

/// <summary>
/// <c>&lt;dateadded&gt;</c> aus der NFO neben dem Video (Kodi-Format, ARCHITECTURE §5 „AddedAt“). Das Lesen des Datums gehört
/// zum Scan (Rangfolge von <c>AddedAt</c>), das übrige NFO liest der Metadaten-Abgleich. Ohne DTD und externe Entitäten.
/// </summary>
internal static class NfoDateAdded
{
    private const long MaxBytes = 1024 * 1024;

    private static readonly string[] Formats = ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"];

    /// <summary>Kandidaten in dieser Reihenfolge: <c>&lt;Video&gt;.nfo</c>, dann <c>movie.nfo</c> im selben Ordner.</summary>
    public static string? Locate(string videoPath, IReadOnlyCollection<string> siblingNames)
    {
        ArgumentNullException.ThrowIfNull(siblingNames);
        var own = Path.GetFileNameWithoutExtension(videoPath) + ".nfo";
        var directory = Path.GetDirectoryName(videoPath) ?? string.Empty;
        foreach (var candidate in new[] { own, "movie.nfo" })
        {
            if (siblingNames.Contains(candidate))
                return Path.Combine(directory, candidate);
        }
        return null;
    }

    /// <summary>Datum aus der Datei oder <c>null</c> (fehlt, unlesbar, kein XML, kein Datum). Ohne Zeitzone gilt UTC.</summary>
    public static DateTimeOffset? Read(string nfoPath)
    {
        try
        {
            var info = new FileInfo(nfoPath);
            if (!info.Exists || info.Length > MaxBytes)
                return null;
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                IgnoreComments = true,
            };
            using var reader = XmlReader.Create(nfoPath, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Name.Equals("dateadded", StringComparison.OrdinalIgnoreCase))
                    return Parse(reader.ReadElementContentAsString());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
        {
            // Eine kaputte NFO ist keine belastbare Quelle, der Scan läuft weiter.
        }
        return null;
    }

    public static DateTimeOffset? Parse(string? value) =>
        DateTime.TryParseExact(value?.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? new DateTimeOffset(parsed, TimeSpan.Zero)
            : null;
}
