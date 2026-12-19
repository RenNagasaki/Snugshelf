using System.Text.Json.Nodes;

namespace Snugshelf.Data.Export;

/// <summary>Wann ein <see cref="IUserExportPart"/> im Export steht.</summary>
public enum UserExportPartScope
{
    /// <summary>In jedem Export (<c>scope=history</c> und <c>full</c>), der spätere Datei-Import liest ihn.</summary>
    History,

    /// <summary>Nur bei <c>scope=full</c> (Auskunft, DSGVO Art. 15, nie importiert).</summary>
    Full,
}

/// <summary>
/// Erweiterungspunkt des Datenexports (IMPORT „Datei-Format“, Review M3.5 N-5, D101): Ein Modul trägt einen eigenen Schlüssel
/// auf oberster Ebene bei, ohne <c>Import/Export/</c> zu ändern, z. B. <c>keeps</c> mit M4 (<c>KeepMark</c>) und
/// <c>apiKeys</c> mit M5. Registrierung per DI im Modul. <see cref="Key"/> ist camelCase und eindeutig; die festen Schlüssel
/// des Formats (<c>formatVersion</c>, <c>exportedAt</c>, <c>user</c>, <c>items</c>, <c>devices</c>, <c>sessions</c>,
/// <c>securityAudit</c>) sind belegt, sonst bricht der Export mit einem Fehler ab. Ohne Teil <c>keeps</c> schreibt der
/// Export <c>keeps: []</c> (<c>formatVersion</c> 1). Ein Teil liest nur Daten dieses Users, nie Pfade, nie andere User,
/// und hält sich bei Items an die Regeln aus D96 (was der User nicht sieht, nur mit externen IDs).
/// </summary>
public interface IUserExportPart
{
    string Key { get; }

    UserExportPartScope Scope { get; }

    /// <summary>Inhalt unter <see cref="Key"/>, meist ein <see cref="JsonArray"/>. Eigener Kontext, nur lesend.</summary>
    Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken);
}
