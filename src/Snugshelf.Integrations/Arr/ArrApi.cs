using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// Zugriff auf die API v3 von Sonarr/Radarr. Felder und Endpunkte geprüft gegen
/// <c>src/Sonarr.Api.V3/openapi.json</c> und <c>src/Radarr.Api.V3/openapi.json</c> (Branch <c>develop</c>, Stand 2026-11-20, D34):
/// <c>GET /api/v3/system/status</c>, <c>GET /api/v3/rootfolder</c>, Sonarr <c>GET /api/v3/series</c> und
/// <c>GET /api/v3/episodefile?seriesId=</c> (ohne <c>seriesId</c> 400), Radarr <c>GET /api/v3/movie</c> (enthält <c>movieFile</c>).
/// Anmeldung per Header <c>X-Api-Key</c>. Für <c>IArrClient</c> (M4 Welle 0b, geprüft 2026-11-25 gegen dieselben Dateien):
/// Radarr <c>GET /api/v3/movie/{id}</c>, <c>GET /api/v3/movie?tmdbId=</c>, <c>GET /api/v3/moviefile?movieId=</c>,
/// Sonarr <c>GET /api/v3/series/{id}</c>, <c>GET /api/v3/series?tvdbId=</c>, <c>GET /api/v3/episode?seriesId=</c>.
/// Schreibend seit <c>m4-arr-delete</c> (Abschnitt unten): nur Dateiebene und Monitored-Flags, nie <c>deleteFiles=true</c> auf <c>/movie</c> oder <c>/series</c> (D20).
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

    /// <summary>
    /// <c>GET /api/v3/qualityprofile</c> and <c>GET /api/v3/tag</c> (request targets, D145), checked 2026-12-07 against
    /// <c>openapi.json</c>, branch <c>develop</c> (Sonarr a9236f8c82, Radarr 9deb1d9d5e): <c>QualityProfileResource</c>
    /// <c>id</c>/<c>name</c>, <c>TagResource</c> <c>id</c>/<c>label</c>, the same in both.
    /// </summary>
    public Task<List<ArrQualityProfile>> GetQualityProfilesAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<List<ArrQualityProfile>>(connection, "api/v3/qualityprofile", cancellationToken);

    public Task<List<ArrTag>> GetTagsAsync(ArrConnection connection, CancellationToken cancellationToken) =>
        GetAsync<List<ArrTag>>(connection, "api/v3/tag", cancellationToken);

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

    // Schreibend (m4-arr-delete, geprüft 2026-11-25 gegen openapi.json, Branch develop, Radarr 131bf15254, Sonarr 03f822c782, D34).
    // Nur Dateiebene und Monitored-Flags; deleteFiles steht fest im Pfad, nie als Parameter (D20).

    /// <summary>Radarr <c>DELETE /api/v3/moviefile/{id}</c> (200, unbekannt 404).</summary>
    public Task DeleteMovieFileAsync(ArrConnection connection, int movieFileId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/moviefile/{movieFileId}"), null, cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/episodefile/{id}</c> (200; die Spec nennt kein 404, der Controller antwortet es trotzdem).</summary>
    public Task DeleteEpisodeFileAsync(ArrConnection connection, int episodeFileId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/episodefile/{episodeFileId}"), null, cancellationToken);

    /// <summary>Radarr <c>GET /api/v3/movie/{id}</c> als rohes Objekt (für den PUT mit allen Feldern).</summary>
    public Task<JsonObject> GetMovieResourceAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        GetAsync<JsonObject>(connection, FormattableString.Invariant($"api/v3/movie/{movieId}"), cancellationToken);

    /// <summary>Radarr <c>PUT /api/v3/movie/{id}?moveFiles=false</c> mit der ganzen Ressource (202).</summary>
    public Task PutMovieResourceAsync(ArrConnection connection, int movieId, JsonObject resource, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, FormattableString.Invariant($"api/v3/movie/{movieId}?moveFiles=false"), resource, cancellationToken);

    /// <summary>Sonarr <c>GET /api/v3/series/{id}</c> als rohes Objekt (für den PUT mit vollständigem <c>seasons</c>-Array).</summary>
    public Task<JsonObject> GetSeriesResourceAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        GetAsync<JsonObject>(connection, FormattableString.Invariant($"api/v3/series/{seriesId}"), cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/series/{id}?moveFiles=false</c> mit der ganzen Ressource (200).</summary>
    public Task PutSeriesResourceAsync(ArrConnection connection, int seriesId, JsonObject resource, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, FormattableString.Invariant($"api/v3/series/{seriesId}?moveFiles=false"), resource, cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/episode/monitor</c> mit <c>EpisodesMonitoredResource</c> (<c>episodeIds</c>, <c>monitored</c>), 200 ohne Inhalt.</summary>
    public Task PutEpisodesMonitoredAsync(ArrConnection connection, IReadOnlyList<int> episodeIds, bool monitored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);
        var body = new JsonObject { ["episodeIds"] = new JsonArray([.. episodeIds.Select(id => (JsonNode)id)]), ["monitored"] = monitored };
        return SendOnlyAsync(connection, HttpMethod.Put, "api/v3/episode/monitor", body, cancellationToken);
    }

    /// <summary>Radarr <c>DELETE /api/v3/movie/{id}?deleteFiles=false&amp;addImportExclusion=true</c>, fest (D20).</summary>
    public Task RemoveMovieAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/movie/{movieId}?deleteFiles=false&addImportExclusion=true"), null,
            cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/series/{id}?deleteFiles=false&amp;addImportListExclusion=true</c>, fest (D20).</summary>
    public Task RemoveSeriesAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/series/{seriesId}?deleteFiles=false&addImportListExclusion=true"),
            null, cancellationToken);

    // Requests (D146), checked 2026-12-07 against openapi.json and the controllers, branch develop (Radarr 68dd818a7a,
    // Sonarr 5c6c271fda); routes, fields and behaviour in src/Snugshelf.Integrations/Requests/CLAUDE.md "Spec state".

    /// <summary>Radarr <c>GET /api/v3/movie/lookup/tmdb?tmdbId=</c>: one <c>MovieResource</c>.</summary>
    public Task<JsonObject> LookupMovieAsync(ArrConnection connection, int tmdbId, CancellationToken cancellationToken) =>
        GetAsync<JsonObject>(connection, FormattableString.Invariant($"api/v3/movie/lookup/tmdb?tmdbId={tmdbId}"), cancellationToken);

    /// <summary>Sonarr <c>GET /api/v3/series/lookup?term=tvdb:{id}</c>: a list of <c>SeriesResource</c>.</summary>
    public Task<List<JsonObject>> LookupSeriesAsync(ArrConnection connection, int tvdbId, CancellationToken cancellationToken) =>
        GetAsync<List<JsonObject>>(connection, FormattableString.Invariant($"api/v3/series/lookup?term=tvdb:{tvdbId}"), cancellationToken);

    /// <summary>Radarr <c>POST /api/v3/movie</c> (201 with the resource).</summary>
    public Task<JsonObject> AddMovieAsync(ArrConnection connection, JsonObject movie, CancellationToken cancellationToken) =>
        SendJsonAsync(connection, HttpMethod.Post, "api/v3/movie", movie, cancellationToken);

    /// <summary>Sonarr <c>POST /api/v3/series</c> (201 with the resource).</summary>
    public Task<JsonObject> AddSeriesAsync(ArrConnection connection, JsonObject series, CancellationToken cancellationToken) =>
        SendJsonAsync(connection, HttpMethod.Post, "api/v3/series", series, cancellationToken);

    /// <summary>Radarr <c>PUT /api/v3/movie/editor</c> (<c>MovieEditorResource</c>): only the fields present are applied.</summary>
    public Task EditMoviesAsync(ArrConnection connection, JsonObject editor, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, "api/v3/movie/editor", editor, cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/series/editor</c> (<c>SeriesEditorResource</c>): only the fields present are applied.</summary>
    public Task EditSeriesAsync(ArrConnection connection, JsonObject editor, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, "api/v3/series/editor", editor, cancellationToken);

    /// <summary>Sonarr <c>POST /api/v3/seasonpass</c> (<c>SeasonPassResource</c>); without <c>monitoringOptions</c> no episode changes.</summary>
    public Task SeasonPassAsync(ArrConnection connection, JsonObject pass, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Post, "api/v3/seasonpass", pass, cancellationToken);

    /// <summary><c>POST /api/v3/command</c> (<c>MoviesSearch</c> with <c>movieIds</c>, <c>SeasonSearch</c> with <c>seriesId</c>/<c>seasonNumber</c>).</summary>
    public Task CommandAsync(ArrConnection connection, JsonObject command, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Post, "api/v3/command", command, cancellationToken);

    /// <summary><c>POST /api/v3/tag</c> with <c>TagResource.label</c>.</summary>
    public Task<JsonObject> AddTagAsync(ArrConnection connection, string label, CancellationToken cancellationToken) =>
        SendJsonAsync(connection, HttpMethod.Post, "api/v3/tag", new JsonObject { ["label"] = label }, cancellationToken);

    /// <summary>
    /// One page of <c>GET /api/v3/queue</c> (<c>QueueResourcePagingResource</c>). <paramref name="entryIds"/> become the
    /// repeated <c>movieIds</c> (Radarr) or <c>seriesIds</c> (Sonarr) filter; empty = no filter.
    /// </summary>
    public Task<ArrQueuePage> GetQueuePageAsync(
        ArrConnection connection, int page, int pageSize, IReadOnlyCollection<int> entryIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entryIds);
        var filter = connection.Kind == ArrKind.Radarr ? "movieIds" : "seriesIds";
        var query = new StringBuilder(FormattableString.Invariant($"api/v3/queue?page={page}&pageSize={pageSize}"));
        foreach (var id in entryIds.Order())
            query.Append(CultureInfo.InvariantCulture, $"&{filter}={id}");
        return GetAsync<ArrQueuePage>(connection, query.ToString(), cancellationToken);
    }

    private async Task<T> GetAsync<T>(ArrConnection connection, string relative, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connection, HttpMethod.Get, relative, null, cancellationToken).ConfigureAwait(false);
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

    private async Task SendOnlyAsync(ArrConnection connection, HttpMethod method, string relative, JsonNode? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connection, method, relative, body, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonObject> SendJsonAsync(ArrConnection connection, HttpMethod method, string relative, JsonNode body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connection, method, relative, body, cancellationToken).ConfigureAwait(false);
        try
        {
            return await response.Content.ReadFromJsonAsync<JsonObject>(Json, cancellationToken).ConfigureAwait(false)
                ?? throw new ArrApiException(ArrErrors.BadResponse, "The instance sent an empty answer.");
        }
        catch (JsonException e)
        {
            throw new ArrApiException(ArrErrors.BadResponse, "The instance sent an answer that is not *arr API v3 JSON.", e);
        }
    }

    /// <summary>The validation message of a 400 (FluentValidation errors as a list of <c>errorMessage</c>), shortened.</summary>
    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var messages = JsonNode.Parse(text) is JsonArray errors
                ? errors.Select(e => (e as JsonObject)?["errorMessage"]?.GetValue<string>()).OfType<string>().ToList()
                : [];
            var detail = messages.Count > 0 ? string.Join("; ", messages) : text;
            return string.IsNullOrWhiteSpace(detail) ? null : " " + (detail.Length > 300 ? detail[..300] : detail);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>Eine Anfrage samt Fehlerabbildung; die Antwort ist 2xx, der Aufrufer entsorgt sie.</summary>
    private async Task<HttpResponseMessage> SendAsync(ArrConnection connection, HttpMethod method, string relative, JsonNode? body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var client = clients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, new Uri(connection.BaseUri, relative));
        request.Headers.Add("X-Api-Key", connection.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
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

        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ArrApiException(ArrErrors.Unauthorized, "The instance rejected the API key.");
            var detail = response.StatusCode == HttpStatusCode.BadRequest ? await ReadDetailAsync(response, cancellationToken).ConfigureAwait(false) : null;
            throw new ArrApiException(ArrErrors.BadResponse, $"The instance answered {(int)response.StatusCode} for {method} {relative.Split('?')[0]}.{detail}")
            {
                HttpStatus = (int)response.StatusCode,
            };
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

public sealed record ArrQualityProfile(int Id, string? Name);

public sealed record ArrTag(int Id, string? Label);

public sealed record ArrSeries(int Id, string? Title, string? Path, ArrSeriesStatistics? Statistics)
{
    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public bool Monitored { get; init; }

    public List<ArrSeason>? Seasons { get; init; }

    public int QualityProfileId { get; init; }
}

/// <summary><c>SeasonResource</c> (Sonarr).</summary>
public sealed record ArrSeason(int SeasonNumber, bool Monitored)
{
    public ArrSeasonStatistics? Statistics { get; init; }
}

/// <summary>
/// <c>SeasonStatisticsResource</c> (Sonarr): <c>episodeCount</c> counts episodes that are monitored and aired, or have a
/// file; <c>episodeFileCount</c> those with a file; <c>totalEpisodeCount</c> every episode of the season
/// (<c>SeriesStatisticsRepository</c>, develop 5c6c271fda).
/// </summary>
public sealed record ArrSeasonStatistics(int EpisodeCount, int EpisodeFileCount)
{
    public int TotalEpisodeCount { get; init; }
}

/// <summary><c>QueueResourcePagingResource</c>.</summary>
public sealed record ArrQueuePage(int Page, int PageSize, int TotalRecords, List<ArrQueueRecord>? Records);

/// <summary>
/// <c>QueueResource</c>, only the read fields: Radarr <c>movieId</c>, Sonarr <c>seriesId</c>/<c>seasonNumber</c>, <c>size</c>
/// and <c>sizeleft</c> in bytes, <c>estimatedCompletionTime</c>.
/// </summary>
public sealed record ArrQueueRecord(double Size, double Sizeleft, DateTimeOffset? EstimatedCompletionTime)
{
    public int? MovieId { get; init; }

    public int? SeriesId { get; init; }

    public int? SeasonNumber { get; init; }
}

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

    public int QualityProfileId { get; init; }
}
