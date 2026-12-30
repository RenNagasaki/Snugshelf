using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Paths;

/// <summary>
/// <see cref="IPathMapper"/> (D20, D40), used by the watch history import. Prefixes match only at path boundaries, the
/// longest wins. Foreign paths may be Windows paths (<c>D:\Media</c>): they compare case-insensitively, and separators are
/// converted in both directions.
/// <para>
/// Without a matching mapping an absolute Unix path comes back unchanged (both sides see the same mounts, review GAP-6).
/// Whether a path lies under a library folder is checked by the caller through <see cref="LocalPaths.IsUnder"/>.
/// <c>null</c> only when the path is not absolute or has <c>..</c> segments.
/// </para>
/// </summary>
public sealed class PathMapper : IPathMapper
{
    public string? ToLocal(string foreignPath, IReadOnlyList<PathMapping> mappings)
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

    public string? ToForeign(string localPath, IReadOnlyList<PathMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        if (LocalPaths.NormalizeLocal(localPath) is not { } local)
            return null;
        var best = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.From) && !string.IsNullOrWhiteSpace(m.To))
            .Select(m => (Mapping: m, Tail: LocalPaths.StripPrefix(local, m.To)))
            .Where(x => x.Tail is not null)
            .OrderByDescending(x => LocalPaths.TrimEnd(x.Mapping.To).Length)
            .FirstOrDefault();
        if (best.Tail is not { } rest)
            return local;
        var separator = LocalPaths.IsWindows(best.Mapping.From) ? '\\' : '/';
        return LocalPaths.Join(LocalPaths.TrimEnd(best.Mapping.From), rest.Replace('/', separator), separator);
    }
}
