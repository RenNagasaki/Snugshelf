using Snugshelf.Core.Themes;

namespace Snugshelf.Scanning.Discovery;

/// <summary>A theme file as the scan sees it.</summary>
internal sealed record ThemeFileEntry(string Path, long Size);

/// <summary>A movie with the folder of its first file and the local theme the last refresh stored (<c>null</c> = none).</summary>
internal sealed record MovieThemeState(Guid ItemId, string FirstFile, string? StoredPath, long? StoredSize);

/// <summary>
/// Which movies' theme files changed since their last refresh (D155 (c)): the theme the refresh would pick now differs in
/// path or size from the stored one. Comparing with the stored state instead of the previous scan needs no extra
/// bookkeeping and also catches a change the server missed while it was down.
/// </summary>
internal static class ThemeFileDetection
{
    public static bool IsThemeFile(string name) => ThemeFileRule.IsThemeFile(name);

    public static IReadOnlyList<string> MovieFolders(string firstFile, IReadOnlyCollection<string> libraryFolders) =>
        ThemeFileRule.MovieFolders(firstFile, libraryFolders);

    /// <summary>First theme by folder order, then mp3, m4a, ogg. <c>null</c> in <paramref name="themesIn"/> = folder unknown.</summary>
    public static (bool Known, ThemeFileEntry? Theme) Pick(IReadOnlyList<string> folders, Func<string, IReadOnlyList<ThemeFileEntry>?> themesIn)
    {
        foreach (var folder in folders)
        {
            if (themesIn(folder) is not { } themes)
                return (false, null);
            if (ThemeFileRule.Pick(themes, t => Path.GetFileName(t.Path)) is { } found)
                return (true, found);
        }
        return (true, null);
    }

    /// <summary>
    /// Movies in <paramref name="inScope"/> (a folder of theirs was read by this scan) whose picked theme differs from the
    /// stored one. A movie with an unreadable folder is left alone.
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
            var (known, theme) = Pick(folders, themesIn);
            if (!known)
                continue;
            if (theme?.Path != movie.StoredPath || (theme is not null && theme.Size != movie.StoredSize))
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
