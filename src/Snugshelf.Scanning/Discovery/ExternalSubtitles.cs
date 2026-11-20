using System.Text.RegularExpressions;

namespace Snugshelf.Scanning.Discovery;

/// <summary>Externe Untertiteldatei neben einem Video (ARCHITECTURE §5 Schritt 3, <c>.de.srt</c>, <c>.en.forced.ass</c>).</summary>
internal sealed record ExternalSubtitle(string Path, string Codec, string? Language, string? Title, bool IsForced, bool IsDefault);

/// <summary>
/// Findet Untertitel nach der Konvention von Plex, Jellyfin und Bazarr: <c>&lt;Video ohne Endung&gt;[.Sprache][.forced|.sdh|.cc|.default].Endung</c>.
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
        foreach (var name in siblingNames.Order(StringComparer.Ordinal))
        {
            var extension = Path.GetExtension(name);
            if (!Codecs.TryGetValue(extension, out var codec))
                continue;
            var nameStem = Path.GetFileNameWithoutExtension(name);
            if (nameStem != stem && !nameStem.StartsWith(stem + ".", StringComparison.Ordinal))
                continue;
            result.Add(Describe(Path.Combine(directory, name), codec, nameStem.Length > stem.Length ? nameStem[(stem.Length + 1)..] : string.Empty));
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
