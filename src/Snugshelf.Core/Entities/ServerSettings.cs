namespace Snugshelf.Core.Entities;

/// <summary>
/// Serverweite Einstellungen, die der Admin in der WebUI ändert (D120), genau eine Zeile mit fester ID
/// (<see cref="SingletonId"/>, per Migration angelegt). Was beim Start feststehen muss, bleibt in <c>settings.json</c>
/// bzw. <c>SNUGSHELF__</c>-Env. Neue Einstellung = neue Spalte mit Standard.
/// </summary>
public sealed class ServerSettings : Entity, IVersioned
{
    public static readonly Guid SingletonId = new("00000000-0000-7000-8000-000000000002");

    /// <summary>Sprache der Metadaten (TMDB <c>language</c>), wenn die Bibliothek keine eigene hat (<see cref="Metadata.MetadataLanguages"/>).</summary>
    public required string MetadataLanguage { get; set; }

    /// <summary><c>null</c>, solange nie geändert.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public long Version { get; set; }
}
