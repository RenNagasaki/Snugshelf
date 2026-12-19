using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Integrations;

/// <summary>
/// <c>dateAdded</c> der Dateien einer *arr-Instanz für <c>AddedAt</c> (D19), per Massenabruf je Scan, nie je Datei
/// (Roadmap M1). Schlüssel sind schon abgebildete Snugshelf-Pfade. Nutzer: Scanner, Implementierung: <c>Integrations</c>.
/// </summary>
public interface IArrDateAdded
{
    /// <summary>
    /// Every instance that fills <paramref name="content"/>, restricted to files under <paramref name="libraryFolders"/>:
    /// the earliest date any instance reports per mapped path (D19 minimum, D145). Empty without such an instance, with no
    /// *arr call.
    /// </summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(
        ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken);
}
