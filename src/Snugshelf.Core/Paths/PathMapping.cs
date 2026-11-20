namespace Snugshelf.Core.Paths;

/// <summary>Abbildung eines fremden Pfadpräfixes (*arr, Import-Quelle) auf ein Snugshelf-Präfix (ARCHITECTURE §3).</summary>
public sealed record PathMapping(string From, string To);

/// <summary>
/// Bildet fremde Pfade auf Snugshelf-Pfade ab und für den Neuabgleich des Imports auch zurück (D40). Import, Webhook und
/// <c>DeleteViaArr</c> nutzen dieselbe Implementierung (M1 Welle 1, Plan <c>arr</c>).
/// </summary>
public interface IPathMapper
{
    /// <summary>
    /// Fremder Pfad → Snugshelf-Pfad. Passt kein Mapping, kommt der Pfad unverändert zurück (Snugshelf und Fremdsystem
    /// sehen dieselben Mounts). <c>null</c> nur bei einem unbrauchbaren Pfad (leer, nicht absolut, <c>..</c>-Segmente).
    /// Ob das Ergebnis unter einem Bibliotheksordner liegt, prüft der Aufrufer, die Methode kennt die Ordner nicht
    /// (Review Welle 1 GAP-6).
    /// </summary>
    string? ToLocal(string foreignPath, IReadOnlyList<PathMapping> mappings);

    /// <summary>Snugshelf-Pfad → fremder Pfad, <c>null</c> ohne passendes Mapping.</summary>
    string? ToForeign(string localPath, IReadOnlyList<PathMapping> mappings);
}
