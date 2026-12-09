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

    /// <summary>Hintergrundbild auf Detailseiten (D125), Standard an.</summary>
    public bool BackdropEnabled { get; set; } = true;

    /// <summary>
    /// App-wide backdrop following the home carousel (D151), default on. Only effective with <see cref="BackdropEnabled"/>.
    /// </summary>
    public bool AmbientBackdropEnabled { get; set; } = true;

    /// <summary>Titelmusik auf Detailseiten (D125), Standard an. Aus = <c>themeUrl</c> immer leer.</summary>
    public bool ThemeMusicEnabled { get; set; } = true;

    public const int MaxThemeVolume = 100;

    /// <summary>Lautstärke der Titelmusik 0 bis 100 (D125), Standard 50.</summary>
    public int ThemeVolume { get; set; } = 50;

    /// <summary>Titelmusik von Serien ohne lokale Datei herunterladen (D125), Standard aus.</summary>
    public bool ThemeDownload { get; set; }

    /// <summary>Bibliotheken des Hubs <c>featured</c> (D125), leer = alle sichtbaren.</summary>
    public List<Guid> FeaturedLibraryIds { get; set; } = [];

    /// <summary>Embedded YouTube trailers on Discover detail pages, default on. Off = no <c>frame-src</c> in the CSP.</summary>
    public bool TrailerEmbedEnabled { get; set; } = true;

    /// <summary>Who may create Live TV channels besides admins (LIVE_TV "Settings").</summary>
    public LiveTvCreators LiveTvCreators { get; set; } = LiveTvCreators.Admins;

    /// <summary>Playback of channels with <see cref="ChannelPlayback.Default"/>.</summary>
    public LiveTvPlayback LiveTvDefaultPlayback { get; set; } = LiveTvPlayback.ClientStitching;

    /// <summary>
    /// Set by the one-time upgrade step of D145 after it put rules depending on *arr ownership into DryRun;
    /// <c>null</c> until then.
    /// </summary>
    public DateTimeOffset? ArrOwnershipCheckedAt { get; set; }

    /// <summary><c>null</c>, solange nie geändert.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public long Version { get; set; }
}
