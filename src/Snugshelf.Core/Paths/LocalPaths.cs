

namespace Snugshelf.Core.Paths;

/// <summary>Pfad-Hilfen für fremde (*arr) und lokale Pfade. Lokal = absoluter Unix-Pfad im Container, ohne abschließenden Trenner.</summary>
public static class LocalPaths
{
    /// <summary>Laufwerksbuchstabe oder UNC: ein Windows-Pfad der *arr-Seite.</summary>
    public static bool IsWindows(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.StartsWith(@"\\", StringComparison.Ordinal)
            || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':');
    }

    public static string TrimEnd(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.Trim();
        var minimum = trimmed.StartsWith('/') ? 1 : 0;
        while (trimmed.Length > minimum && (trimmed[^1] == '/' || trimmed[^1] == '\\'))
            trimmed = trimmed[..^1];
        return trimmed;
    }

    /// <summary>Rest nach <paramref name="prefix"/> (leer, wenn gleich), <c>null</c>, wenn der Pfad nicht an einer Pfadgrenze darunter liegt.</summary>
    public static string? StripPrefix(string path, string prefix)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(prefix);
        var root = TrimEnd(prefix);
        var comparison = IsWindows(root) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (root.Length == 0 || !path.StartsWith(root, comparison))
            return null;
        if (path.Length == root.Length)
            return string.Empty;
        if (root is "/")
            return path[1..];
        var next = path[root.Length];
        return next is '/' or '\\' ? path[(root.Length + 1)..] : null;
    }

    public static string Join(string root, string rest, char separator) =>
        rest.Length == 0 ? root : root.EndsWith(separator) ? root + rest : root + separator + rest;

    /// <summary>Absoluter Unix-Pfad ohne doppelte und abschließende Trenner, <c>null</c> bei relativen Pfaden und <c>.</c>/<c>..</c>-Segmenten.</summary>
    public static string? NormalizeLocal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
            return null;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is "." or ".." || s.Contains('\0', StringComparison.Ordinal)))
            return null;
        return "/" + string.Join('/', segments);
    }

    /// <summary>Elternordner eines lokalen Pfads, <c>null</c> für die Wurzel.</summary>
    public static string? Parent(string localPath)
    {
        ArgumentNullException.ThrowIfNull(localPath);
        var index = localPath.LastIndexOf('/');
        return index switch
        {
            <= 0 when localPath.Length > 1 => "/",
            <= 0 => null,
            _ => localPath[..index],
        };
    }

    /// <summary>Liegt <paramref name="path"/> in <paramref name="folder"/> oder ist er es (beide normalisiert)?</summary>
    public static bool IsUnder(string path, string folder)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(folder);
        return StripPrefix(path, folder) is not null;
    }
}
