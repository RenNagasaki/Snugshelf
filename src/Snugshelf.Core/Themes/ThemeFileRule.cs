using Snugshelf.Core.Metadata;

namespace Snugshelf.Core.Themes;

/// <summary>
/// Local theme music rule (D125, D155 (c), D162): file names <c>theme.&lt;ext&gt;</c> (language <c>null</c>) and
/// <c>theme.&lt;ll&gt;.&lt;ext&gt;</c> with <c>ll</c> an ISO 639-1 code, case ignored, <c>ext</c> mp3 before m4a before
/// ogg per language, ordinal name order on ties. A movie looks in the folder of its first file, then in the collection
/// folder above it; the first folder with any theme file gives all languages.
/// </summary>
public static class ThemeFileRule
{
    public static IReadOnlyList<string> Extensions { get; } = [".mp3", ".m4a", ".ogg"];

    public static bool IsThemeFile(string name) => TryParse(name, out _, out _);

    /// <summary>
    /// <c>true</c> for a theme file name; <paramref name="language"/> is the lower-case ISO 639-1 code or <c>null</c>,
    /// <paramref name="rank"/> the position of the extension in <see cref="Extensions"/>.
    /// </summary>
    public static bool TryParse(string? name, out string? language, out int rank)
    {
        language = null;
        rank = -1;
        if (name is null)
            return false;
        var dot = name.LastIndexOf('.');
        if (dot < 0)
            return false;
        var extension = IndexOf(name[dot..]);
        if (extension < 0)
            return false;
        var stem = name[..dot];
        if (string.Equals(stem, "theme", StringComparison.OrdinalIgnoreCase))
        {
            rank = extension;
            return true;
        }
        if (stem.Length == 8 && stem.StartsWith("theme.", StringComparison.OrdinalIgnoreCase)
            && UiLanguages.ToIso6391(stem[6..]) is { } code)
        {
            language = code;
            rank = extension;
            return true;
        }
        return false;
    }

    /// <summary>
    /// One file per language of <paramref name="files"/> (by extension order, then ordinal name), languages in ordinal
    /// order with <c>null</c> first.
    /// </summary>
    public static IReadOnlyList<(string? Language, T File)> PickPerLanguage<T>(IEnumerable<T> files, Func<T, string> name) where T : class
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(name);
        var parsed = new List<(string? Language, int Rank, string Name, T File)>();
        foreach (var file in files)
        {
            var fileName = name(file);
            if (TryParse(fileName, out var language, out var rank))
                parsed.Add((language, rank, fileName, file));
        }
        return [.. parsed.GroupBy(p => p.Language)
            .OrderBy(g => g.Key is not null).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, g.OrderBy(p => p.Rank).ThenBy(p => p.Name, StringComparer.Ordinal).First().File))];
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

    private static int IndexOf(string extension)
    {
        for (var i = 0; i < Extensions.Count; i++)
        {
            if (string.Equals(extension, Extensions[i], StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}
