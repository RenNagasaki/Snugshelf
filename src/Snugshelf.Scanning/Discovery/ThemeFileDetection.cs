using Snugshelf.Core.Themes;

namespace Snugshelf.Scanning.Discovery;

/// <summary>A theme file as the scan sees it.</summary>
internal sealed record ThemeFileEntry(string Path, long Size);

/// <summary>A local theme row the last refresh stored: language (<c>null</c> = unknown), path and size.</summary>
internal sealed record StoredLocalTheme(string? Language, string Path, long? Size);

/// <summary>A movie with the folder of its first file and the local theme rows the last refresh stored.</summary>
internal sealed record MovieThemeState(Guid ItemId, string FirstFile, IReadOnlyList<StoredLocalTheme> Stored);

/// <summary>
/// Which movies' theme files changed since their last refresh (D155 (c), D162): the set of (language, path, size) the
/// refresh would pick now differs from the stored local rows. Comparing with the stored state instead of the previous scan
/// needs no extra bookkeeping and also catches a change the server missed while it was down.
/// </summary>
internal static class ThemeFileDetection
{
    public static bool IsThemeFile(string name) => ThemeFileRule.IsThemeFile(name);

    public static IReadOnlyList<string> MovieFolders(string firstFile, IReadOnlyCollection<string> libraryFolders) =>
        ThemeFileRule.MovieFolders(firstFile, libraryFolders);

    /// <summary>
    /// The theme files of the first folder that has any, one per language (<see cref="ThemeFileRule.PickPerLanguage"/>).
    /// <c>null</c> in <paramref name="themesIn"/> = folder unknown.
    /// </summary>
    public static (bool Known, IReadOnlyList<(string? Language, ThemeFileEntry File)> Themes) Pick(
        IReadOnlyList<string> folders, Func<string, IReadOnlyList<ThemeFileEntry>?> themesIn)
    {
        foreach (var folder in folders)
        {
            if (themesIn(folder) is not { } themes)
                return (false, []);
            var picked = ThemeFileRule.PickPerLanguage(themes, t => Path.GetFileName(t.Path));
            if (picked.Count > 0)
                return (true, picked);
        }
        return (true, []);
    }

    /// <summary>
    /// Movies in <paramref name="inScope"/> (a folder of theirs was read by this scan) whose picked theme set differs from
    /// the stored one. A movie with an unreadable folder is left alone.
    /// </summary>
    public static List<Guid> Changed(
        IEnumerable<MovieThemeState> movies, IReadOnlyCollection<string> libraryFolders, Func<string, bool> inScope,
        Func<string, IReadOnlyList<ThemeFileEntry>?> themesIn)
    {
        var changed = new List<Guid>();
        foreach (var movie in movies)
        {
            var folders = MovieFolders(movie.FirstFile, libraryFolders);
            if (!folders.Any(inScope))
                continue;
            var (known, themes) = Pick(folders, themesIn);
            if (!known)
                continue;
            var now = themes.Select(t => new StoredLocalTheme(t.Language, t.File.Path, t.File.Size)).ToHashSet();
            if (!now.SetEquals(movie.Stored) || now.Count != movie.Stored.Count)
                changed.Add(movie.ItemId);
        }
        return changed;
    }

    /// <summary>Theme files of a folder that the scan did not read itself, <c>null</c> when it cannot be read.</summary>
    public static IReadOnlyList<ThemeFileEntry>? ReadFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return [];
            return [.. new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => IsThemeFile(f.Name))
                .Select(f => new ThemeFileEntry(f.FullName, f.Length))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
