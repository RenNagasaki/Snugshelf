using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Snugshelf.Addons.Video;

/// <summary>Title, year, id tags and version text of a folder or file name without its extension.</summary>
internal sealed record NamePart(string Title, int? Year, IReadOnlyDictionary<string, string> ExternalIds, string? Rest);

/// <summary>Naming rules shared by movies and shows: the Plex and Jellyfin convention and dotted release names.</summary>
internal static partial class VideoNames
{
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mts", ".webm", ".mpg", ".mpeg", ".flv", ".ogv",
        ".divx", ".3gp", ".vob",
    };

    /// <summary>Local extras (Plex and Jellyfin convention) and disc structures, which are not scanned.</summary>
    private static readonly IReadOnlySet<string> IgnoredFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "extras", "featurettes", "behind the scenes", "deleted scenes", "interviews", "scenes", "shorts", "trailers",
        "other", "others", "sample", "samples", "bdmv", "video_ts", "backdrops", "theme-music",
    };

    /// <summary>Folders of NAS systems (Synology thumbnails, recycle bins), skipped by every library type.</summary>
    private static readonly IReadOnlySet<string> SystemFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "@eadir", "#recycle",
    };

    private static readonly string[] IgnoredSuffixes =
    [
        "-trailer", "-sample", "-featurette", "-behindthescenes", "-deleted", "-deletedscene", "-interview", "-scene",
        "-short", "-other", ".sample", "_sample", " sample",
    ];

    [GeneratedRegex(@"[\{\[](?<p>tmdb|tvdb|imdb)(?:id)?[-=](?<v>tt\d+|\d+)[\}\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IdTag();

    [GeneratedRegex(@"\{edition-(?<e>[^}]*)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionTag();

    [GeneratedRegex(@"\((?<y>(?:19|20)\d{2})\)")]
    private static partial Regex ParenYear();

    [GeneratedRegex(@"(?<![\dA-Za-z])(?<y>(?:19|20)\d{2})(?![\dA-Za-z])")]
    private static partial Regex BareYear();

    /// <summary>Start of the technical part of a release name; the title stands before it.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:2160p|1080p|1080i|720p|576p|480p|4k|uhd|bluray|blu-ray|bdrip|brrip|bdremux|remux|web-?dl|webrip|web|hdtv|pdtv|sdtv|dvdrip|dvd|hdrip|x264|x265|h\.?264|h\.?265|hevc|avc|xvid|divx|proper|repack|extended|unrated|directors\.? ?cut|imax|multi|german|dl|ac3|dts|aac|hdr|dv|internal|limited)(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QualityToken();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^\[[^\]]*\]\s*")]
    private static partial Regex LeadingGroup();

    /// <summary>Part suffix like in Plex (D88): cd, disc, disk, dvd, part or pt with a number.</summary>
    [GeneratedRegex(@"[ \-_.]+(?:cd|disc|disk|dvd|part|pt)[ \-_.]?(?<n>\d{1,2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartSuffix();

    public const int MaxPartNumber = 99;

    /// <summary>Splits a part suffix off: <c>Film (2010) - cd2</c> gives <c>Film (2010)</c> and 2; id and edition tags stay in the stem.</summary>
    public static (string Stem, int? Part) SplitPart(string stem)
    {
        var tail = EditionTag().Replace(IdTag().Replace(stem, string.Empty), string.Empty).TrimEnd();
        var m = PartSuffix().Match(tail);
        if (!m.Success)
            return (stem, null);
        var number = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        if (number is < 1 or > MaxPartNumber)
            return (stem, null);
        var tags = string.Concat(IdTag().Matches(stem).Concat(EditionTag().Matches(stem)).Select(t => " " + t.Value));
        var rest = tail[..m.Index].TrimEnd();
        return rest.Length == 0 ? (stem, null) : (rest + tags, number);
    }

    public static bool IsVideo(string fileName) => VideoExtensions.Contains(Path.GetExtension(fileName));

    public static bool IsIgnored(IReadOnlyList<string> segments, string stem)
    {
        for (var i = 0; i < segments.Count - 1; i++)
        {
            if (IgnoredFolders.Contains(segments[i]) || IsSystemFolder(segments[i]))
                return true;
        }
        if (stem.Equals("sample", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var suffix in IgnoredSuffixes)
        {
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>System folders and hidden dot folders (Discover does not read dot folders at all).</summary>
    public static bool IsSystemFolder(string segment) => SystemFolders.Contains(segment) || segment.StartsWith('.');

    public static string[] Segments(string relativePath) =>
        relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Without a year, <paramref name="splitVersion"/> takes the text after the first " - " as the version (movie files);
    /// show names carry no version, there it belongs to the title (<c>Star Trek - Deep Space Nine</c>).</summary>
    public static NamePart ParseName(string name, bool stripLeadingGroup = false, bool splitVersion = true)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in IdTag().Matches(name))
            ids.TryAdd(m.Groups["p"].Value.ToLowerInvariant(), m.Groups["v"].Value.ToLowerInvariant());
        var text = IdTag().Replace(name, " ");
        text = EditionTag().Replace(text, " ");
        if (stripLeadingGroup)
            text = LeadingGroup().Replace(text, string.Empty);

        var paren = ParenYear().Match(text);
        if (paren.Success)
        {
            var title = CleanTitle(text[..paren.Index], dotted: !text[..paren.Index].Contains(' ', StringComparison.Ordinal));
            if (title.Length > 0)
                return new NamePart(title, int.Parse(paren.Groups["y"].Value, CultureInfo.InvariantCulture), ids, Rest(text[(paren.Index + paren.Length)..]));
        }

        var dotted = IsDotted(text);
        var normalized = dotted ? Undot(text) : text;
        var cut = QualityStart(normalized);
        var head = cut >= 0 ? normalized[..cut] : normalized;

        // The last year before the technical part, never the first word: titles such as "2012" or "1917".
        Match? year = null;
        foreach (Match m in BareYear().Matches(head))
        {
            if (head[..m.Index].Trim().Length > 0)
                year = m;
        }
        if (year is not null && (dotted || cut >= 0 || head[(year.Index + year.Length)..].Trim().Length == 0))
        {
            var title = CleanTitle(head[..year.Index], dotted: false);
            if (title.Length > 0)
                return new NamePart(title, int.Parse(year.Groups["y"].Value, CultureInfo.InvariantCulture), ids, dotted ? null : Rest(normalized[(year.Index + year.Length)..]));
        }

        if (!dotted && splitVersion)
        {
            var dash = head.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
                return new NamePart(CleanTitle(head[..dash], dotted: false), null, ids, Rest(normalized[dash..]));
        }
        var plain = CleanTitle(head, dotted: false);
        return new NamePart(plain.Length > 0 ? plain : CleanTitle(normalized, dotted: false), null, ids, null);
    }

    public static int QualityStart(string text)
    {
        var m = QualityToken().Match(text);
        return m.Success ? m.Index : -1;
    }

    public static bool IsDotted(string text) =>
        !text.Trim().Contains(' ', StringComparison.Ordinal) && (text.Contains('.', StringComparison.Ordinal) || text.Contains('_', StringComparison.Ordinal));

    /// <summary>Dots and underscores to spaces; acronyms such as <c>S.H.I.E.L.D</c> stay together.</summary>
    public static string Undot(string text)
    {
        var kept = Acronym().Replace(text, m => m.Value.Replace('.', '\u0001'));
        return kept.Replace('.', ' ').Replace('_', ' ').Replace('\u0001', '.');
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:[A-Za-z]\.){2,}[A-Za-z](?![A-Za-z0-9])|(?<![A-Za-z0-9])(?:[A-Za-z]\.){3,}")]
    private static partial Regex Acronym();

    public static string CleanTitle(string text, bool dotted)
    {
        var value = dotted && IsDotted(text) ? Undot(text) : text;
        value = Spaces().Replace(value, " ").Trim();
        value = value.TrimStart(' ', '-', '_', '.', ',').TrimEnd(' ', '-', '_', '.', ',', '(', '[').Trim();
        return value.Length > 500 ? value[..500] : value;
    }

    public static string? Rest(string text)
    {
        var value = text.Trim().TrimStart('-', '\u2013', ' ', '.', '_').Trim();
        value = Spaces().Replace(value, " ");
        if (value.Length == 0)
            return null;
        return value.Length > 200 ? value[..200] : value;
    }

    public static string Key(string title, int? year)
    {
        var builder = new StringBuilder(title.Length + 6);
        foreach (var c in title.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        }
        if (year is { } y)
            builder.Append('|').Append(y.ToString(CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    public static IReadOnlyDictionary<string, string> MergeIds(IReadOnlyDictionary<string, string> first, IReadOnlyDictionary<string, string> second)
    {
        if (second.Count == 0)
            return first;
        var merged = new Dictionary<string, string>(first, StringComparer.Ordinal);
        foreach (var (key, value) in second)
            merged.TryAdd(key, value);
        return merged;
    }
}
