namespace Snugshelf.Core.Entities;

/// <summary>
/// Einladung (ARCHITECTURE §7 „User-Lebenszyklus“, D42) mit den Voreinstellungen des neuen Users. Der Code steht nur
/// als Hash in der DB. Anlegen und Einlösen kommen mit M0 T11.
/// </summary>
public sealed class Invitation : Entity, IVersioned
{
    public required string CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>Einladender Admin, <c>null</c> nach dessen Löschung (die Einladung bleibt gültig).</summary>
    public Guid? CreatedBy { get; set; }

    public UserRole Role { get; set; }

    public bool IsGuest { get; set; }

    public int? MaxAge { get; set; }

    /// <summary>JSON-Liste der Bibliotheks-IDs. Eine inzwischen gelöschte Bibliothek übergeht die Annahme.</summary>
    public string LibraryIds { get; set; } = "[]";

    public long Version { get; set; }
}
