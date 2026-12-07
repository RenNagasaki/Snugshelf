using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Integrations;

/// <summary>
/// <c>dateAdded</c> der Dateien einer *arr-Instanz für <c>AddedAt</c> (D19), per Massenabruf je Scan, nie je Datei
/// (Roadmap M1). Schlüssel sind schon abgebildete Snugshelf-Pfade. Nutzer: Scanner, Implementierung: <c>Integrations</c>.
/// </summary>
public interface IArrDateAdded
{
    /// <summary>
    /// Every instance of <paramref name="kind"/>, restricted to files under <paramref name="libraryFolders"/>: the earliest
    /// date any instance reports per mapped path (D19 minimum, D145).
    /// </summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(
        ArrKind kind, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken);
}
