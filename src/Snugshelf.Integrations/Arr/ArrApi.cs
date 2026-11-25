using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// Lesender Zugriff auf die API v3 von Sonarr/Radarr. Felder und Endpunkte geprüft gegen
/// <c>src/Sonarr.Api.V3/openapi.json</c> und <c>src/Radarr.Api.V3/openapi.json</c> (Branch <c>develop</c>, Stand 2026-11-20, D34):
/// <c>GET /api/v3/system/status</c>, <c>GET /api/v3/rootfolder</c>, Sonarr <c>GET /api/v3/series</c> und
/// <c>GET /api/v3/episodefile?seriesId=</c> (ohne <c>seriesId</c> 400), Radarr <c>GET /api/v3/movie</c> (enthält <c>movieFile</c>).
/// Anmeldung per Header <c>X-Api-Key</c>. Für <c>IArrClient</c> (M4 Welle 0b, geprüft 2026-11-25 gegen dieselben Dateien):
/// Radarr <c>GET /api/v3/movie/{id}</c>, <c>GET /api/v3/movie?tmdbId=</c>, <c>GET /api/v3/moviefile?movieId=</c>,
/// Sonarr <c>GET /api/v3/series/{id}</c>, <c>GET /api/v3/series?tvdbId=</c>, <c>GET /api/v3/episode?seriesId=</c>.
/// Schreibende Aufrufe (<c>DeleteViaArr</c>) kommen mit <c>m4-arr-delete</c>, nie <c>deleteFiles=true</c> auf <c>/movie</c> oder <c>/series</c> (D20).
/// </summary>
public sealed class ArrApi(IHttpClientFactory clients)
{
    /// <summary>Name des <see cref="HttpClient"/> (Tests ersetzen seinen Handler).</summary>
    public const string HttpClientName = "snugshelf-arr";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<ArrSystemStatus> GetStatusAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<ArrSystemStatus>(connection, "api/v3/system/status", cancellationToken);

    public Task<List<ArrRootFolder>> GetRootFoldersAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<List<ArrRootFolder>>(connection, "api/v3/rootfolder", cancellationToken);

    public Task<List<ArrSeries>> GetSeriesAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<List<ArrSeries>>(connection, "api/v3/series", cancellationToken);

    public Task<List<ArrMediaFile>> GetEpisodeFilesAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        GetAsync<List<ArrMediaFile>>(connection, FormattableString.Invariant($"api/v3/episodefile?seriesId={seriesId}"), cancellationToken);

    public Task<List<ArrMovie>> GetMoviesAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<List<ArrMovie>>(connection, "api/v3/movie", cancellationToken);

    public Task<ArrMovie> GetMovieAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        GetAsync<ArrMovie>(connection, FormattableString.Invariant($"api/v3/movie/{movieId}"), cancellationToken);

    public Task<List<ArrMovie>> GetMoviesByTmdbAsync(ArrConnection connection, int tmdbId, CancellationToken cancellationToken) =>
        GetAsync<List<ArrMovie>>(connection, FormattableString.Invariant($"api/v3/movie?tmdbId={tmdbId}"), cancellationToken);

    public Task<List<ArrMediaFile>> GetMovieFilesAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        GetAsync<List<ArrMediaFile>>(connection, FormattableString.Invariant($"api/v3/moviefile?movieId={movieId}"), cancellationToken);

    public Task<ArrSeries> GetSeriesAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        GetAsync<ArrSeries>(connection, FormattableString.Invariant($"api/v3/series/{seriesId}"), cancellationToken);

    public Task<List<ArrSeries>> GetSeriesByTvdbAsync(ArrConnection connection, int tvdbId, CancellationToken cancellationToken) =>
        GetAsync<List<ArrSeries>>(connection, FormattableString.Invariant($"api/v3/series?tvdbId={tvdbId}"), cancellationToken);

    public Task<List<ArrEpisode>> GetEpisodesAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        GetAsync<List<ArrEpisode>>(connection, FormattableString.Invariant($"api/v3/episode?seriesId={seriesId}"), cancellationToken);

    private async Task<T> GetAsync<T>(ArrConnection connection, string relative, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var client = clients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(connection.BaseUri, relative));
        request.Headers.Add("X-Api-Key", connection.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ArrApiException(ArrErrors.Unreachable, $"The instance is not reachable: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ArrApiException(ArrErrors.Unreachable, "The instance did not answer in time.", e);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ArrApiException(ArrErrors.Unauthorized, "The instance rejected the API key.");
            if (!response.IsSuccessStatusCode)
                throw new ArrApiException(ArrErrors.BadResponse, $"The instance answered {(int)response.StatusCode} for {relative.Split('?')[0]}.")
                {
                    HttpStatus = (int)response.StatusCode,
                };
            try
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
                    ?? throw new ArrApiException(ArrErrors.BadResponse, "The instance sent an empty answer.");
            }
            catch (JsonException e)
            {
                throw new ArrApiException(ArrErrors.BadResponse, "The instance sent an answer that is not *arr API v3 JSON.", e);
            }
        }
    }
}

/// <summary>Ziel eines Aufrufs: Basis-URL (mit abschließendem <c>/</c>, damit ein URL-Präfix erhalten bleibt) und API-Key im Klartext.</summary>
public sealed record ArrConnection(ArrKind Kind, Uri BaseUri, string ApiKey)
{
    public override string ToString() => $"{Kind} {BaseUri}";
}

/// <summary>Fehler eines *arr-Aufrufs mit Code aus <see cref="ArrErrors"/>.</summary>
public sealed class ArrApiException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;

    /// <summary>HTTP-Status einer Antwort außerhalb von 2xx (404 = Eintrag unbekannt), sonst <c>null</c>.</summary>
    public int? HttpStatus { get; init; }
}

public sealed record ArrSystemStatus(string? AppName, string? InstanceName, string? Version);

public sealed record ArrRootFolder(int Id, string? Path, bool Accessible);

public sealed record ArrSeries(int Id, string? Title, string? Path, ArrSeriesStatistics? Statistics)
{
    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public bool Monitored { get; init; }

    public List<ArrSeason>? Seasons { get; init; }
}

/// <summary><c>SeasonResource</c> (Sonarr).</summary>
public sealed record ArrSeason(int SeasonNumber, bool Monitored);

/// <summary><c>EpisodeResource</c> (Sonarr), nur die gelesenen Felder.</summary>
public sealed record ArrEpisode(int Id, int SeriesId, int SeasonNumber, int EpisodeNumber, bool Monitored, int EpisodeFileId);

public sealed record ArrSeriesStatistics(int EpisodeFileCount);

/// <summary><c>EpisodeFileResource</c> (Sonarr) bzw. <c>MovieFileResource</c> (Radarr), nur die gelesenen Felder.</summary>
public sealed record ArrMediaFile(int Id, string? Path, long Size, DateTimeOffset? DateAdded)
{
    /// <summary>Nur Radarr.</summary>
    public int? MovieId { get; init; }

    /// <summary>Nur Sonarr.</summary>
    public int? SeriesId { get; init; }

    /// <summary>Nur Sonarr.</summary>
    public int? SeasonNumber { get; init; }
}

public sealed record ArrMovie(int Id, string? Title, string? Path, bool HasFile, ArrMediaFile? MovieFile)
{
    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public bool Monitored { get; init; }
}
