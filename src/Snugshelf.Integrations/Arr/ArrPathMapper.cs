using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// <see cref="IPathMapper"/> für *arr, Import und <c>DeleteViaArr</c> (D20, D40). Präfixe passen nur an Pfadgrenzen, das
/// längste gewinnt. Fremde Pfade dürfen Windows-Pfade sein (<c>D:\Media</c>): Dort gilt der Vergleich ohne Groß- und
/// Kleinschreibung, und Trenner werden in beide Richtungen umgesetzt.
/// <para>
/// Passt kein Mapping, kommt ein absoluter Unix-Pfad unverändert zurück (Snugshelf und *arr sehen dieselben Mounts, Review
/// GAP-6). Ob ein Pfad unter einem Bibliotheksordner liegt, prüft der Aufrufer über <see cref="LocalPaths.IsUnder"/>.
/// <c>null</c> nur, wenn der Pfad nicht absolut ist oder <c>..</c>-Segmente enthält.
/// </para>
/// </summary>
public sealed class ArrPathMapper : IPathMapper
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
