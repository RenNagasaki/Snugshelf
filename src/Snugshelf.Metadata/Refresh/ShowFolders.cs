using System.Text.RegularExpressions;

namespace Snugshelf.Metadata.Refresh;

/// <summary>The folder of a show, derived from the files of its episodes: what file-reading providers and theme files get.</summary>
public static partial class ShowFolders
{
    /// <summary>The most frequent folder of the episodes; a season folder counts as its parent.</summary>
    public static string? ShowFolder(IEnumerable<string> episodeFiles) =>
        episodeFiles.Select(f => Path.GetDirectoryName(f)).OfType<string>()
            .Select(d => IsSeasonFolder(d) ? Path.GetDirectoryName(d) ?? d : d)
            .GroupBy(d => d, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();

    public static bool IsSeasonFolder(string folder) => SeasonFolder().IsMatch(Path.GetFileName(folder));

    [GeneratedRegex(@"^(season|staffel|series)[\s._-]*\d+$|^specials$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolder();
}
