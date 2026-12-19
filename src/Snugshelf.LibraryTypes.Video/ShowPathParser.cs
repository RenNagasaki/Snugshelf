using System.Globalization;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// Serien (ARCHITECTURE §5): <c>Serie (Jahr)/Season 01/Serie - S01E02 - Titel.mkv</c>, Doppelfolgen <c>S01E01-E02</c>,
/// Specials in <c>Season 00</c>/<c>Specials</c>, <c>1x02</c> und Absolutnummern (Anime, <c>Serie - 012 - Titel</c>).
/// Die Serie erkennt der Ordner wieder, nicht der Titel.
/// </summary>
internal static partial class ShowPathParser
{
    private const string IndexNumberEnd = ShowsHandler.IndexNumberEnd;
    private const string AbsoluteNumbering = ShowsHandler.AbsoluteNumbering;

    [GeneratedRegex(@"(?<![A-Za-z0-9])S(?<s>\d{1,4})[ ._-]?E(?<e>\d{1,4})(?<more>(?:(?:[ ._]?-[ ._]?|[ ._]?)E\d{1,4}|-\d{1,4}(?![\dpP]))*)(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"\d{1,4}")]
    private static partial Regex Number();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<s>\d{1,2})x(?<e>\d{2,3})(?:[-_]?x?(?<e2>\d{2,3}))?(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CrossFormat();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:Episode|Ep|E)[ ._-]?(?<e>\d{1,4})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodeOnly();

    [GeneratedRegex(@"(?:^|\s)-\s(?<e>\d{1,4})(?:v\d)?(?=\s|$|\[|\()", RegexOptions.CultureInvariant)]
    private static partial Regex AbsoluteDash();

    [GeneratedRegex(@"^(?:season|staffel|saison|temporada|stagione|series|seizoen)[ ._-]*(?<n>\d{1,4})$|^s(?<n>\d{1,4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolder();

    [GeneratedRegex(@"^(?:specials?|season[ ._-]*0+|staffel[ ._-]*0+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialsFolder();

    [GeneratedRegex(@"^\d{1,4}\s-\s")]
    private static partial Regex LeadingAbsolute();

    [GeneratedRegex(@"\[[^\]]*\]|\((?:[^)]*\d{3,4}p[^)]*)\)")]
    private static partial Regex Brackets();

    public static ParsedMediaPath? Parse(string relativePath)
    {
        var segments = VideoNames.Segments(relativePath);
        if (segments.Length == 0)
            return null;
        var file = segments[^1];
        if (!VideoNames.IsVideo(file))
            return null;
        var stem = Path.GetFileNameWithoutExtension(file);
        if (VideoNames.IsIgnored(segments, stem))
            return null;

        // Von unten: Entpacker-Ordner mit Folgenangabe („Show.S01E02.720p…“), dann Staffelordner, darüber die Serie.
        var directories = segments[..^1];
        var showIndex = directories.Length - 1;
        while (showIndex >= 0 && HasEpisode(directories[showIndex]))
            showIndex--;
        int? folderSeason = null;
        if (showIndex >= 0 && SeasonOf(directories[showIndex]) is { } season)
        {
            folderSeason = season;
            showIndex--;
        }

        if (Locate(stem, folderSeason) is not { } episode)
            return null;

        NamePart? show = null;
        string anchor;
        if (showIndex >= 0)
        {
            show = VideoNames.ParseName(directories[showIndex], splitVersion: false);
            anchor = string.Join('/', directories[..(showIndex + 1)]);
        }
        else
        {
            anchor = string.Join('/', directories[..Math.Max(showIndex + 1, 0)]);
        }

        var fromFile = TitleBefore(stem, episode.Start);
        if (show is null || show.Title.Length == 0)
        {
            if (fromFile is null || fromFile.Title.Length == 0)
                return null;
            show = fromFile;
            anchor += "|" + VideoNames.Key(fromFile.Title, fromFile.Year);
        }

        var ids = fromFile is null ? show.ExternalIds : VideoNames.MergeIds(show.ExternalIds, fromFile.ExternalIds);
        var showItem = new ParsedItem(VideoKinds.Show, show.Title, show.Year, ExternalIds: ids.Count > 0 ? ids : null);
        var seasonNumber = episode.Season;
        var seasonItem = new ParsedItem(VideoKinds.Season, seasonNumber == 0 ? "Specials" : $"Season {seasonNumber}",
            IndexNumber: seasonNumber);

        Dictionary<string, int>? extra = null;
        if (episode.End is { } end && end > episode.Number)
            (extra ??= new(StringComparer.Ordinal))[IndexNumberEnd] = end;
        if (episode.Absolute)
            (extra ??= new(StringComparer.Ordinal))[AbsoluteNumbering] = 1;
        var title = EpisodeTitle(stem[episode.Stop..]);
        var episodeItem = new ParsedItem(VideoKinds.Episode,
            string.IsNullOrEmpty(title) ? $"Episode {episode.Number}" : title,
            IndexNumber: episode.Number, ParentIndexNumber: seasonNumber, Extra: extra);
        return new ParsedMediaPath([showItem, seasonItem, episodeItem], anchor);
    }

    /// <summary>Staffelnummer eines Staffelordners, sonst <c>null</c>.</summary>
    public static int? SeasonOf(string folder)
    {
        if (SpecialsFolder().IsMatch(folder))
            return 0;
        var m = SeasonFolder().Match(folder.Trim());
        return m.Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : null;
    }

    private static bool HasEpisode(string name) => SeasonEpisode().IsMatch(name) || CrossFormat().IsMatch(name);

    private sealed record EpisodeMatch(int Season, int Number, int? End, bool Absolute, int Start, int Stop);

    private static EpisodeMatch? Locate(string stem, int? folderSeason)
    {
        var se = SeasonEpisode().Match(stem);
        if (se.Success)
        {
            var season = int.Parse(se.Groups["s"].Value, CultureInfo.InvariantCulture);
            var number = int.Parse(se.Groups["e"].Value, CultureInfo.InvariantCulture);
            int? end = null;
            foreach (Match n in Number().Matches(se.Groups["more"].Value))
                end = int.Parse(n.Value, CultureInfo.InvariantCulture);
            return new EpisodeMatch(season, number, end, false, se.Index, se.Index + se.Length);
        }

        var cross = CrossFormat().Match(stem);
        if (cross.Success)
        {
            int? end = cross.Groups["e2"].Success ? int.Parse(cross.Groups["e2"].Value, CultureInfo.InvariantCulture) : null;
            return new EpisodeMatch(int.Parse(cross.Groups["s"].Value, CultureInfo.InvariantCulture),
                int.Parse(cross.Groups["e"].Value, CultureInfo.InvariantCulture), end, false, cross.Index, cross.Index + cross.Length);
        }

        if (folderSeason is { } season2)
        {
            var only = EpisodeOnly().Match(stem);
            if (only.Success)
                return new EpisodeMatch(season2, int.Parse(only.Groups["e"].Value, CultureInfo.InvariantCulture), null, false, only.Index, only.Index + only.Length);
        }

        // Anime ohne Staffel: „Serie - 012 - Titel“ bzw. „[Gruppe] Serie - 12 [1080p]“, Staffel aus dem Ordner, sonst 1.
        var withoutGroups = Brackets().Replace(stem, m => new string(' ', m.Length));
        var absolute = AbsoluteDash().Match(withoutGroups);
        if (absolute.Success)
        {
            var group = absolute.Groups["e"];
            return new EpisodeMatch(folderSeason ?? 1, int.Parse(group.Value, CultureInfo.InvariantCulture), null, folderSeason is null,
                absolute.Index, group.Index + group.Length);
        }
        return null;
    }

    /// <summary>Serientitel vor der Folgenangabe (Dateien ohne Serienordner).</summary>
    private static NamePart? TitleBefore(string stem, int start)
    {
        if (start <= 0)
            return null;
        var head = stem[..start];
        var name = VideoNames.ParseName(head.TrimEnd(' ', '-', '.', '_'), stripLeadingGroup: true, splitVersion: false);
        return name.Title.Length > 0 ? name : null;
    }

    /// <summary>Folgentitel nach der Folgenangabe: bis zu technischen Angaben oder Klammern.</summary>
    private static string? EpisodeTitle(string tail)
    {
        var text = tail;
        if (VideoNames.IsDotted(text.Trim('.', '_', '-', ' ')) || text.StartsWith('.'))
            text = VideoNames.Undot(text);
        var bracket = text.IndexOfAny(['[', '{']);
        if (bracket >= 0)
            text = text[..bracket];
        var cut = VideoNames.QualityStart(text);
        if (cut >= 0)
            text = text[..cut];
        var title = VideoNames.CleanTitle(text, dotted: false);
        // Sonarr-Anime-Format „S01E12 - 012 - Titel“: die Absolutnummer gehört nicht zum Titel.
        title = LeadingAbsolute().Replace(title, string.Empty);
        return title.Length == 0 ? null : title;
    }
}
