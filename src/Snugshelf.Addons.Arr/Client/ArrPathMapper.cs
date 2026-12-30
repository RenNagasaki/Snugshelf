namespace Snugshelf.Addons.Arr;

/// <summary>Maps a foreign path prefix (<see cref="From"/>, as *arr sees it) to a Snugshelf prefix (<see cref="To"/>).</summary>
internal sealed record PathMapping(string From, string To);

/// <summary>
/// Foreign *arr paths as Snugshelf paths (D20). Prefixes match only at path boundaries, the longest wins. Foreign paths may be
/// Windows paths (<c>D:\Media</c>): they compare case-insensitively and their separators become <c>/</c>.
/// </summary>
internal static class ArrPathMapper
{
    /// <summary>
    /// Without a fitting mapping an absolute Unix path stays as it is (both sides see the same mounts); <c>null</c> only for a
    /// path that is not absolute or has <c>.</c>/<c>..</c> segments. Whether it lies in a library folder is the caller's check.
    /// </summary>
    public static string? ToLocal(string foreignPath, IReadOnlyList<PathMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        if (string.IsNullOrWhiteSpace(foreignPath))
            return null;
        var best = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.From) && !string.IsNullOrWhiteSpace(m.To))
            .Select(m => (Mapping: m, Tail: LocalPaths.StripPrefix(foreignPath, m.From)))
            .Where(x => x.Tail is not null)
            .OrderByDescending(x => LocalPaths.TrimEnd(x.Mapping.From).Length)
            .FirstOrDefault();
        var local = best.Tail is { } rest
            ? LocalPaths.Join(LocalPaths.TrimEnd(best.Mapping.To), rest.Replace('\\', '/'), '/')
            : foreignPath;
        return LocalPaths.NormalizeLocal(local);
    }
}
