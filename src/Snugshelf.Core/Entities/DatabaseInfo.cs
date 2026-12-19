namespace Snugshelf.Core.Entities;

/// <summary>
/// Meta-Tabelle mit genau einer Zeile (DATABASE.md „Provider-Wechsel“): Provider, für den die DB angelegt wurde,
/// und Zeitpunkt der Anlage. Gegenstück zu <c>/config/database.lock</c>.
/// </summary>
public sealed class DatabaseInfo : Entity, IVersioned
{
    public required string Provider { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}
