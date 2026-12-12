namespace Snugshelf.Core.Themes;

/// <summary>
/// Local theme music rule (D125, D155 (c)): file names <c>theme.mp3</c>, <c>theme.m4a</c>, <c>theme.ogg</c> in this order
/// (case ignored); a movie looks in the folder of its first file, then in the collection folder above it.
/// </summary>
public static class ThemeFileRule
{
    public static IReadOnlyList<string> Extensions { get; } = [".mp3", ".m4a", ".ogg"];

    public static bool IsThemeFile(string name) =>
        Extensions.Any(extension => string.Equals(name, "theme" + extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first of <paramref name="files"/> by extension order, <c>null</c> without a theme file.</summary>
    public static T? Pick<T>(IEnumerable<T> files, Func<T, string> name) where T : class
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(name);
        var list = files as IReadOnlyCollection<T> ?? [.. files];
        foreach (var extension in Extensions)
        {
            if (list.FirstOrDefault(f => string.Equals(name(f), "theme" + extension, StringComparison.OrdinalIgnoreCase)) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>
    /// Folders searched for a movie's theme, in order: the folder of its first file, then that folder's parent (the
    /// collection folder) unless the folder or the parent is one of the library's root folders.
    /// </summary>
    public static IReadOnlyList<string> MovieFolders(string firstFile, IReadOnlyCollection<string> libraryFolders)
    {
        ArgumentNullException.ThrowIfNull(firstFile);
        ArgumentNullException.ThrowIfNull(libraryFolders);
        if (Path.GetDirectoryName(firstFile) is not { Length: > 0 } folder)
            return [];
        // A loose file in a root folder: the parent of the root is outside the library.
        if (libraryFolders.Contains(folder, StringComparer.Ordinal) || Path.GetDirectoryName(folder) is not { Length: > 0 } parent
            || libraryFolders.Contains(parent, StringComparer.Ordinal))
            return [folder];
        return [folder, parent];
    }
}
