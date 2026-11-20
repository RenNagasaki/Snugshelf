namespace Snugshelf.Core.Integrations;

/// <summary>
/// <c>dateAdded</c> der Dateien einer *arr-Instanz für <c>AddedAt</c> (D19), per Massenabruf je Scan, nie je Datei
/// (Roadmap M1). Schlüssel sind schon abgebildete Snugshelf-Pfade. Nutzer: Scanner, Implementierung: <c>Integrations</c>.
/// </summary>
public interface IArrDateAdded
{
    Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(Guid arrInstanceId, CancellationToken cancellationToken);
}
