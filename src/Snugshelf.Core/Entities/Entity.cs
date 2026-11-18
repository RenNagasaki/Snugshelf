namespace Snugshelf.Core.Entities;

/// <summary>
/// Basis aller Entities (DATABASE.md „Modell-Regeln“): GUIDv7 als Schlüssel, zeitlich sortierbar, im Code erzeugt.
/// Zeitpunkte nur als <see cref="DateTimeOffset"/>, gespeichert in UTC.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>
/// Optimistische Nebenläufigkeit über <see cref="Version"/> (Concurrency Token, nicht Postgres-<c>xmin</c>).
/// Der DbContext erhöht den Wert bei jedem Speichern einer geänderten Zeile.
/// </summary>
public interface IVersioned
{
    long Version { get; set; }
}
