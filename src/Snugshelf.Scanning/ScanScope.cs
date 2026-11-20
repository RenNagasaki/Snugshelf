using Snugshelf.Core.Entities;

namespace Snugshelf.Scanning;

/// <summary>Ein zu lesender Ordner: ein Bibliotheksordner (Voll-Scan) oder ein Teil-Scan-Ordner darin.</summary>
internal sealed record ScanRoot(LibraryFolder Folder, string Path)
{
    public bool IsWholeFolder => Path == Folder.Path;
}

/// <summary>Pfade wie die Bibliotheksordner: absolut, normalisiert, ohne abschließenden Trenner, Vergleich ordinal.</summary>
internal static class ScanScope
{
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !System.IO.Path.IsPathFullyQualified(raw.Trim()))
            return null;
        var full = System.IO.Path.GetFullPath(raw.Trim());
        var root = System.IO.Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length ? full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) : full;
    }

    /// <summary>Liegt <paramref name="path"/> in <paramref name="folder"/> (oder ist er es)?</summary>
    public static bool Contains(string folder, string path)
    {
        if (path == folder)
            return true;
        var prefix = folder.EndsWith(System.IO.Path.DirectorySeparatorChar) ? folder : folder + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// Die zu lesenden Ordner. Voll-Scan: alle Bibliotheksordner. Teil-Scan: jeder genannte Pfad, der in einem
    /// Bibliotheksordner liegt (ein Dateipfad aus einem Webhook wird zu seinem Ordner), verschachtelte nur einmal.
    /// Pfade außerhalb aller Bibliotheksordner fallen weg (ARCHITECTURE §5 „Auslöser“).
    /// </summary>
    public static IReadOnlyList<ScanRoot> Resolve(IReadOnlyList<LibraryFolder> folders, IReadOnlyList<string>? requested)
    {
        if (requested is null)
            return [.. folders.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => new ScanRoot(f, f.Path))];
        var roots = new List<ScanRoot>();
        foreach (var raw in requested)
        {
            if (Normalize(raw) is not { } path)
                continue;
            if (File.Exists(path))
                path = System.IO.Path.GetDirectoryName(path) ?? path;
            if (folders.FirstOrDefault(f => Contains(f.Path, path)) is { } folder)
                roots.Add(new ScanRoot(folder, path));
        }
        return [.. roots
            .Where(r => !roots.Any(o => o.Path != r.Path && Contains(o.Path, r.Path)))
            .DistinctBy(r => r.Path, StringComparer.Ordinal)
            .OrderBy(r => r.Path, StringComparer.Ordinal)];
    }
}
