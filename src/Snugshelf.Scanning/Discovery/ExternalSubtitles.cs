using System.Text.RegularExpressions;

namespace Snugshelf.Scanning.Discovery;

/// <summary>
/// Externe Untertiteldatei neben einem Video (ARCHITECTURE §5 Schritt 3, <c>.de.srt</c>, <c>.en.forced.ass</c>).
/// <see cref="StreamIndex"/>: Spur in der Datei, nur bei einer VobSub-<c>.idx</c> mit mehreren Sprachen über 0.
/// </summary>
internal sealed record ExternalSubtitle(string Path, string Codec, string? Language, string? Title, bool IsForced, bool IsDefault, int StreamIndex = 0);

/// <summary>
/// Findet Untertitel nach der Konvention von Plex, Jellyfin und Bazarr: <c>&lt;Video ohne Endung&gt;[.Sprache][.forced|.sdh|.cc|.default].Endung</c>.
/// VobSub (D88 Nachzug 2): Liegt neben der <c>.sub</c> eine <c>.idx</c> gleichen Namens, ist die <c>.idx</c> die Spur
/// (FFmpeg liest über sie Palette, Größe und Sprache, die <c>.sub</c> allein dekodiert mit geratenen Farben), je
/// <c>id:</c>-Zeile eine Spur (<see cref="VobSubIndex"/>), die <c>.sub</c> fällt weg. Eine <c>.sub</c> ohne <c>.idx</c> bleibt Spur,
/// ihr Codec kommt aus dem Inhalt (<see cref="SubContent"/>, D89: VobSub, MicroDVD oder SubViewer, sonst keine Spur).
/// </summary>
internal static partial class ExternalSubtitles
{
    /// <summary>Endung → Codec-Name wie ffprobe ihn nennt.</summary>
    private static readonly IReadOnlyDictionary<string, string> Codecs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".srt"] = "subrip",
        [".ass"] = "ass",
        [".ssa"] = "ssa",
        [".vtt"] = "webvtt",
        [".sup"] = "hdmv_pgs_subtitle",
        [".sub"] = "dvd_subtitle",
        [".idx"] = "dvd_subtitle",
    };

    private static readonly IReadOnlySet<string> HearingImpaired = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sdh", "cc", "hi" };

    [GeneratedRegex(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    public static bool IsSubtitle(string fileName) => Codecs.ContainsKey(Path.GetExtension(fileName));

    /// <summary>Untertitel zu <paramref name="videoPath"/> unter <paramref name="siblingNames"/> (Dateinamen im selben Ordner), sortiert nach Namen.</summary>
    public static IReadOnlyList<ExternalSubtitle> Find(string videoPath, IEnumerable<string> siblingNames)
    {
        ArgumentNullException.ThrowIfNull(videoPath);
        ArgumentNullException.ThrowIfNull(siblingNames);
        var directory = Path.GetDirectoryName(videoPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        var result = new List<ExternalSubtitle>();
        var names = siblingNames.Order(StringComparer.Ordinal).ToList();
        var indexed = names.Where(n => Path.GetExtension(n).Equals(".idx", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var extension = Path.GetExtension(name);
            if (!Codecs.TryGetValue(extension, out var codec))
                continue;
            var nameStem = Path.GetFileNameWithoutExtension(name);
            if (nameStem != stem && !nameStem.StartsWith(stem + ".", StringComparison.Ordinal))
                continue;
            var sub = extension.Equals(".sub", StringComparison.OrdinalIgnoreCase);
            if (sub && indexed.Contains(nameStem))
                continue;
            var path = Path.Combine(directory, name);
            // Ohne .idx entscheidet der Inhalt (D89): VobSub, MicroDVD, SubViewer oder keine Spur.
            if (sub)
            {
                if (SubContent.Detect(path) is not { } detected)
                    continue;
                codec = detected;
            }
            var subtitle = Describe(path, codec, nameStem.Length > stem.Length ? nameStem[(stem.Length + 1)..] : string.Empty);
            if (!extension.Equals(".idx", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(subtitle);
                continue;
            }
            var tracks = VobSubIndex.Read(path);
            if (tracks.Count == 0)
                result.Add(subtitle);
            // Sprache aus der .idx vor der aus dem Dateinamen, ohne (`--`) die aus dem Namen.
            for (var i = 0; i < tracks.Count; i++)
                result.Add(subtitle with { Language = tracks[i] ?? subtitle.Language, StreamIndex = i });
        }
        return result;
    }

    private static ExternalSubtitle Describe(string path, string codec, string flags)
    {
        string? language = null;
        string? title = null;
        bool forced = false, isDefault = false;
        foreach (var token in flags.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("forced", StringComparison.OrdinalIgnoreCase) || token.Equals("foreign", StringComparison.OrdinalIgnoreCase))
                forced = true;
            else if (token.Equals("default", StringComparison.OrdinalIgnoreCase))
                isDefault = true;
            else if (HearingImpaired.Contains(token))
                title = "SDH";
            else if (language is null && LanguageTag().IsMatch(token))
                language = token.ToLowerInvariant();
        }
        return new ExternalSubtitle(path, codec, language, title, forced, isDefault);
    }
}
