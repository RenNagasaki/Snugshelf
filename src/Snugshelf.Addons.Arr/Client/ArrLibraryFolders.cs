namespace Snugshelf.Addons.Arr;

/// <summary>A library that is not being deleted, with the *arr kind of its type (<c>null</c> for one *arr does not fill) and its folders.</summary>
internal sealed record ArrKindLibrary(Guid LibraryId, ArrKind? Kind, IReadOnlyList<string> Folders)
{
    /// <summary>The library with the *arr kind of <paramref name="contentKind"/>, folders in ordinal order.</summary>
    public static ArrKindLibrary Of(Guid libraryId, string? contentKind, IEnumerable<string> folders) =>
        new(libraryId, ArrKinds.ForContent(contentKind), [.. folders.Order(StringComparer.Ordinal)]);
}

/// <summary>The folder rules of ownership, coverage, dates, webhook and warnings (D145), over folders the caller loaded.</summary>
internal static class ArrLibraryFolders
{
    /// <summary>The folders of all libraries of <paramref name="kind"/>, libraries in id order.</summary>
    public static IReadOnlyList<string> FoldersOf(IEnumerable<ArrKindLibrary> libraries, ArrKind kind)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        return [.. libraries.Where(l => l.Kind == kind).OrderBy(l => l.LibraryId).SelectMany(l => l.Folders)];
    }

    /// <summary>Whether <paramref name="localPath"/> lies in one of <paramref name="folders"/> or is one.</summary>
    public static bool IsUnderAny(string localPath, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return folders.Any(folder => LocalPaths.IsUnder(localPath, folder));
    }
}
