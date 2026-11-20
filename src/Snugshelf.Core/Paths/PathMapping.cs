namespace Snugshelf.Core.Paths;

/// <summary>Abbildung eines fremden Pfadpräfixes (*arr, Import-Quelle) auf ein Snugshelf-Präfix (ARCHITECTURE §3).</summary>
public sealed record PathMapping(string From, string To);

/// <summary>
/// Bildet fremde Pfade auf Snugshelf-Pfade ab und für den Neuabgleich des Imports auch zurück (D40). Import, Webhook und
/// <c>DeleteViaArr</c> nutzen dieselbe Implementierung (M1 Welle 1, Plan <c>arr</c>).
/// </summary>
public interface IPathMapper
{
    /// <summary>Fremder Pfad → Snugshelf-Pfad, <c>null</c>, wenn kein Mapping passt und der Pfad auch so unter keinem Bibliotheksordner liegt.</summary>
    string? ToLocal(string foreignPath, IReadOnlyList<PathMapping> mappings);

    /// <summary>Snugshelf-Pfad → fremder Pfad, <c>null</c> ohne passendes Mapping.</summary>
    string? ToForeign(string localPath, IReadOnlyList<PathMapping> mappings);
}
