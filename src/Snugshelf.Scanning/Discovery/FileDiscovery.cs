namespace Snugshelf.Scanning.Discovery;

/// <summary>Eine Datei auf der Platte, wie Discover sie sieht (ARCHITECTURE §5: Pfad, Größe, MTime).</summary>
internal sealed record DiscoveredFile(string Path, long Size, DateTimeOffset MTime);

/// <summary>Inhalt eines Ordners: alle Dateinamen, damit Untertitel und NFO neben der Videodatei ohne weiteren Plattenzugriff gefunden werden.</summary>
internal sealed class FolderListing
{
    private readonly Dictionary<string, List<string>> _namesByDirectory = new(StringComparer.Ordinal);

    public List<DiscoveredFile> Files { get; } = [];

    /// <summary>Verzeichnisse, die nicht gelesen werden konnten. Ihre bekannten Dateien gelten nicht als fehlend.</summary>
    public List<string> Unreadable { get; } = [];

    public void Add(string directory, DiscoveredFile file)
    {
        Files.Add(file);
        if (!_namesByDirectory.TryGetValue(directory, out var names))
            _namesByDirectory[directory] = names = [];
        names.Add(Path.GetFileName(file.Path));
    }

    public IReadOnlyList<string> NamesIn(string directory) =>
        _namesByDirectory.TryGetValue(directory, out var names) ? names : [];
}

/// <summary>
/// Discover (ARCHITECTURE §5 Schritt 1): Ordner rekursiv lesen. Punkt-Ordner und Punkt-Dateien (darunter
/// <c>.snugshelf-trash</c>) werden fest ignoriert. Verlinkte Ordner werden gelesen, jeder echte Ordner aber nur einmal.
/// </summary>
internal static class FileDiscovery
{
    public const string TrashFolderName = ".snugshelf-trash";

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Liest <paramref name="root"/>. Wirft <see cref="DirectoryNotFoundException"/>, wenn es den Ordner nicht gibt.</summary>
    public static void Walk(string root, FolderListing listing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Folder '{root}' does not exist or is not mounted.");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            if (!visited.Add(RealPath(directory)))
                continue;
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", Options))
                {
                    if (entry.Name.StartsWith('.'))
                        continue;
                    if (entry is DirectoryInfo)
                    {
                        pending.Push(entry.FullName);
                        continue;
                    }
                    var file = (FileInfo)entry;
                    if (file.LinkTarget is not null)
                    {
                        // Symlink auf eine Datei: Größe und MTime des Ziels.
                        if (file.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo { Exists: true } target)
                            continue;
                        file = target;
                    }
                    listing.Add(directory, new DiscoveredFile(entry.FullName, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                listing.Unreadable.Add(directory);
            }
        }
    }

    private static string RealPath(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            return info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target ? target.FullName : info.FullName;
        }
        catch (IOException)
        {
            return directory;
        }
    }
}
