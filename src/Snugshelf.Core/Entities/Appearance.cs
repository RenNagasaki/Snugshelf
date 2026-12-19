namespace Snugshelf.Core.Entities;

/// <summary>
/// Erscheinungsbild des Servers (D116), genau eine Zeile mit fester ID (<see cref="SingletonId"/>, per Migration angelegt).
/// Die Werte sind Schlüssel aus <see cref="Snugshelf.Core.Appearance.AppearanceValues"/>, die Clients auf eigene Farben und
/// Formen abbilden. Ein Client, der einen Schlüssel nicht kennt, nimmt seinen Standard.
/// </summary>
public sealed class Appearance : Entity, IVersioned
{
    public static readonly Guid SingletonId = new("00000000-0000-7000-8000-000000000001");

    public required string Accent { get; set; }

    public required string Mode { get; set; }

    public required string Corners { get; set; }

    public required string Headings { get; set; }

    /// <summary>Anzeigename des Servers, <c>null</c> = Produktname.</summary>
    public string? ServerName { get; set; }

    /// <summary>Startseite mit großer Bühne (Empfehlung) oben.</summary>
    public bool HomeHero { get; set; } = true;

    /// <summary>File name of the server logo below <c>{Paths:Config}/avatars</c> (D155, amends D116 (5)), <c>null</c> = the product mark.</summary>
    public string? LogoFile { get; set; }

    /// <summary>Width divided by height of <see cref="LogoFile"/>, 1 to 4.</summary>
    public double? LogoAspect { get; set; }

    /// <summary><c>null</c>, solange nie geändert.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public long Version { get; set; }
}
