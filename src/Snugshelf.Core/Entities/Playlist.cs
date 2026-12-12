namespace Snugshelf.Core.Entities;

/// <summary>
/// Eigene Playlist eines Users (D123), nur für ihn sichtbar. <see cref="UpdatedAt"/> steigt bei jeder Änderung an Name
/// oder Einträgen, damit <see cref="Version"/> gleichzeitige Änderungen an derselben Playlist erkennt.
/// </summary>
public sealed class Playlist : Entity, IVersioned
{
    public const int MaxNameLength = 100;

    public const int MaxEntries = 1000;

    public Guid UserId { get; set; }

    public string Name { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Key of an imported playlist (<c>plex:&lt;machineId&gt;:&lt;ratingKey&gt;</c>, D155), unique per user when set.</summary>
    public string? ImportKey { get; set; }

    public const int MaxImportKeyLength = 300;

    public long Version { get; set; }
}

/// <summary>Ein Film oder eine Episode in einer <see cref="Playlist"/>, je Playlist höchstens einmal (D123).</summary>
public sealed class PlaylistEntry : Entity
{
    public Guid PlaylistId { get; set; }

    public Guid ItemId { get; set; }

    /// <summary>Reihenfolge in der Playlist, aufsteigend, mit Lücken nach Entfernen und Zusammenführen.</summary>
    public int Position { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}
