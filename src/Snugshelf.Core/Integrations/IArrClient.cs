namespace Snugshelf.Core.Integrations;

/// <summary>
/// Zugriff der Lösch-Regeln auf eine *arr-Instanz (M4 Welle 0b, Review H-3; Umsetzung <c>Integrations/Arr/ArrClient</c> über
/// <c>ArrApi</c>). Lesend und schreibend (schreibend seit <c>m4-arr-delete</c>).
/// Kein Aufruf wirft bei Fehlern der Instanz, das Ergebnis trägt den Status (<see cref="ArrCallResult{T}"/>).
/// <para>
/// D20: Gelöscht wird nur auf Dateiebene (<c>DELETE /moviefile/{id}</c>, <c>/episodefile/{id}</c>) nach Pfad- und
/// Größenabgleich. <see cref="RemoveMovieAsync"/>/<see cref="RemoveSeriesAsync"/> haben bewusst keinen Parameter für
/// Dateien: gesendet wird fest <c>deleteFiles=false</c> samt Ausschlussliste.
/// </para>
/// </summary>
public interface IArrClient
{
    /// <summary>Dateien eines Films (Radarr <c>GET /api/v3/moviefile?movieId=</c>).</summary>
    Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetMovieFilesAsync(Guid instanceId, int movieId, CancellationToken cancellationToken);

    /// <summary>Dateien einer Serie (Sonarr <c>GET /api/v3/episodefile?seriesId=</c>), mit Staffel.</summary>
    Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetEpisodeFilesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken);

    /// <summary>
    /// Monitored-Stand je Eintrag (Radarr <c>GET /movie/{id}</c>, Sonarr <c>GET /series/{id}</c> und
    /// <c>GET /episode?seriesId=</c>, je Serie höchstens einmal). Ein Eintrag, den die Instanz nicht kennt, hat
    /// <see cref="ArrMonitorState.Monitored"/> <c>null</c>.
    /// </summary>
    Task<ArrCallResult<IReadOnlyList<ArrMonitorState>>> GetMonitoredAsync(
        Guid instanceId, IReadOnlyList<ArrEntryRef> entries, CancellationToken cancellationToken);

    /// <summary>
    /// Film bzw. Serie zu externen IDs (Anbieter wie <c>ExternalId.Provider</c>: <c>tmdb</c>, <c>tvdb</c>, <c>imdb</c>).
    /// Radarr: <c>GET /movie?tmdbId=</c>, sonst <c>GET /movie</c> nach <c>imdbId</c>. Sonarr: <c>GET /series?tvdbId=</c>,
    /// sonst <c>GET /series</c> nach <c>tmdbId</c>/<c>imdbId</c>. Kein Treffer → <see cref="ArrCallStatus.NotFound"/>.
    /// </summary>
    Task<ArrCallResult<ArrEntry>> FindAsync(
        Guid instanceId, IReadOnlyDictionary<string, string> externalIds, CancellationToken cancellationToken);

    /// <summary>
    /// Episoden einer Serie (Sonarr <c>GET /api/v3/episode?seriesId=</c>, Review B-3): *arr-Episoden-IDs für
    /// <see cref="GetMonitoredAsync"/> und <see cref="SetEpisodesMonitoredAsync"/>, zugeordnet über
    /// <see cref="ArrEpisodeInfo.EpisodeFileId"/> zu den Dateien aus <see cref="GetEpisodeFilesAsync"/>.
    /// </summary>
    Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken);

    /// <summary>
    /// Alle Filme bzw. Serien der Instanz mit Monitored-Stand und externen IDs in einem Aufruf (Radarr <c>GET /api/v3/movie</c>,
    /// Sonarr <c>GET /api/v3/series</c>, Review B-3): für die Bedingung <c>inArrMonitored</c> gebündelt je Instanz statt
    /// <see cref="FindAsync"/> je Item.
    /// </summary>
    Task<ArrCallResult<IReadOnlyList<ArrEntryIds>>> ListEntriesAsync(Guid instanceId, CancellationToken cancellationToken);

    /// <summary>Radarr <c>DELETE /api/v3/moviefile/{id}</c> (<c>m4-arr-delete</c>).</summary>
    Task<ArrCallResult<bool>> DeleteMovieFileAsync(Guid instanceId, int movieFileId, CancellationToken cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/episodefile/{id}</c> (<c>m4-arr-delete</c>).</summary>
    Task<ArrCallResult<bool>> DeleteEpisodeFileAsync(Guid instanceId, int episodeFileId, CancellationToken cancellationToken);

    /// <summary>Radarr <c>PUT /api/v3/movie/{id}</c> mit gelesener Ressource und geändertem <c>monitored</c>.</summary>
    Task<ArrCallResult<bool>> SetMovieMonitoredAsync(Guid instanceId, int movieId, bool monitored, CancellationToken cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/episode/monitor</c> (<c>EpisodesMonitoredResource</c>).</summary>
    Task<ArrCallResult<bool>> SetEpisodesMonitoredAsync(
        Guid instanceId, IReadOnlyList<int> episodeIds, bool monitored, CancellationToken cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/series/{id}</c> mit dem vollständigen <c>seasons</c>-Array, nur eine Staffel geändert.</summary>
    Task<ArrCallResult<bool>> SetSeasonMonitoredAsync(
        Guid instanceId, int seriesId, int seasonNumber, bool monitored, CancellationToken cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/series/{id}</c> mit geändertem <c>monitored</c>.</summary>
    Task<ArrCallResult<bool>> SetSeriesMonitoredAsync(Guid instanceId, int seriesId, bool monitored, CancellationToken cancellationToken);

    /// <summary>Radarr <c>DELETE /api/v3/movie/{id}?deleteFiles=false&amp;addImportExclusion=true</c> (fest, D20).</summary>
    Task<ArrCallResult<bool>> RemoveMovieAsync(Guid instanceId, int movieId, CancellationToken cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/series/{id}?deleteFiles=false&amp;addImportListExclusion=true</c> (fest, D20).</summary>
    Task<ArrCallResult<bool>> RemoveSeriesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken);
}

/// <summary>Ausgang eines Aufrufs. <see cref="KeyUnreadable"/>: gespeicherter API-Key nicht entschlüsselbar.</summary>
public enum ArrCallStatus
{
    Ok,
    NotFound,
    Unreachable,
    Unauthorized,
    BadResponse,
    KeyUnreadable,
}

/// <summary>Ergebnis eines <see cref="IArrClient"/>-Aufrufs; <see cref="Code"/> ist der Fehlercode (<c>arr.*</c>) außer bei <c>Ok</c>.</summary>
public sealed record ArrCallResult<T>(ArrCallStatus Status, T? Value, string? Code = null)
{
    public bool IsOk => Status == ArrCallStatus.Ok;

    /// <summary>Film, Serie, Staffel oder Datei ist der Instanz unbekannt (nicht die Instanz selbst, das ist <c>arr.not_found</c>).</summary>
    public bool IsEntryNotFound => Status == ArrCallStatus.NotFound && Code == ArrCallCodes.EntryNotFound;

    public static ArrCallResult<T> Ok(T value) => new(ArrCallStatus.Ok, value);

    public static ArrCallResult<T> Fail(ArrCallStatus status, string code) => new(status, default, code);
}

/// <summary>Codes in <see cref="ArrCallResult{T}.Code"/>, die Aufrufer außerhalb von Integrations auswerten.</summary>
public static class ArrCallCodes
{
    /// <summary>Film, Serie oder Episode ist der Instanz unbekannt (HTTP 404 bzw. kein Treffer).</summary>
    public const string EntryNotFound = "arr.entry_not_found";
}

/// <summary>Art eines *arr-Eintrags.</summary>
public enum ArrEntryKind
{
    Movie,
    Series,
    Season,
    Episode,
}

/// <summary>
/// Verweis auf einen Eintrag: <c>Movie</c>/<c>Series</c> über <see cref="Id"/>, <c>Season</c> über <see cref="Id"/> (Serie)
/// und <see cref="SeasonNumber"/>, <c>Episode</c> über <see cref="Id"/> (Serie) und <see cref="EpisodeId"/>.
/// </summary>
public sealed record ArrEntryRef(ArrEntryKind Kind, int Id, int? SeasonNumber = null, int? EpisodeId = null);

public sealed record ArrMonitorState(ArrEntryRef Entry, bool? Monitored);

/// <summary>
/// Datei laut *arr: <see cref="Path"/> wie *arr ihn sieht, <see cref="LocalPath"/> über die Pfad-Mappings der Instanz
/// abgebildet (<c>null</c> ohne passendes Mapping). <see cref="OwnerId"/> = Film bzw. Serie.
/// </summary>
public sealed record ArrFile(int Id, int OwnerId, string? Path, string? LocalPath, long Size, int? SeasonNumber);

/// <summary>Episode laut Sonarr; <see cref="EpisodeFileId"/> <c>null</c> ohne Datei (Sonarr sendet dann <c>0</c>).</summary>
public sealed record ArrEpisodeInfo(int Id, int SeasonNumber, int EpisodeNumber, int? EpisodeFileId, bool Monitored);

/// <summary>Film (<see cref="ArrEntryKind.Movie"/>) bzw. Serie (<see cref="ArrEntryKind.Series"/>) mit externen IDs; fehlende IDs (<c>0</c> oder leer) sind <c>null</c>.</summary>
public sealed record ArrEntryIds(
    ArrEntryKind Kind, int Id, bool Monitored, int? TmdbId, int? TvdbId, string? ImdbId, string? Path = null, string? LocalPath = null);

/// <summary>Gefundener Film bzw. gefundene Serie.</summary>
public sealed record ArrEntry(ArrEntryKind Kind, int Id, string? Title, string? Path, bool Monitored);
