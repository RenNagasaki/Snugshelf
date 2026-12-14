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

    /// <summary>Client id of the optional Google OAuth client for the YouTube subscription import (D155).</summary>
    public string? YouTubeOAuthClientId { get; set; }

    /// <summary>Client secret, encrypted with Data Protection (purpose <c>youtube-oauth</c>), never returned by the API.</summary>
    public string? YouTubeOAuthClientSecretEncrypted { get; set; }

    /// <summary>Optional YouTube Data API key, encrypted with Data Protection (purpose <c>youtube-api-key</c>).</summary>
    public string? YouTubeApiKeyEncrypted { get; set; }

    /// <summary>Plex client identifier of this server (D155), set once on first use with a conditional update.</summary>
    public string? PlexClientIdentifier { get; set; }

    /// <summary>Last date (in <c>Server:TimeZone</c>) the episode air check covered, <c>null</c> = never ran.</summary>
    public DateOnly? EpisodeAirCheckedThrough { get; set; }

    public const int MaxYouTubeClientIdLength = 300;

    public const int MaxEncryptedSecretLength = 2000;

    public const int MaxPlexClientIdentifierLength = 100;

    public const int MaxAdminContactLength = 500;

    /// <summary>Contact line shown in the settings of every client (VIEWS.md 8.2), <c>null</c> = none.</summary>
    public string? AdminContact { get; set; }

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
