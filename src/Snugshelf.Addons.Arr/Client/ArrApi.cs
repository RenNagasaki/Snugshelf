using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The only HTTP access to Sonarr and Radarr, API v3, key in the header <c>X-Api-Key</c>. Fields and endpoints checked against
/// <c>src/Sonarr.Api.V3/openapi.json</c> and <c>src/Radarr.Api.V3/openapi.json</c>, branch <c>develop</c> (D34, dates below).
/// <c>GET /api/v3/episodefile</c> without <c>seriesId</c> answers 400; <c>GET /api/v3/movie</c> contains <c>movieFile</c>.
/// Writing touches only files and monitored flags, never <c>deleteFiles=true</c> on <c>/movie</c> or <c>/series</c> (D20).
/// <para>
/// Every failure is an <see cref="ArrApiException"/>; one call takes at most <see cref="CallLimit"/> with its body. A cancelled
/// caller stays a cancellation. No exception carries the API key, also not one an instance or a proxy echoes.
/// </para>
/// </summary>
internal sealed class ArrApi(IAddonHttpClients clients, AddonContext context)
{
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(100);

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

    // Writing, checked 2026-11-25 against openapi.json, branch develop (Radarr 131bf15254, Sonarr 03f822c782, D34).
    // Only files and monitored flags; deleteFiles is fixed in the path, never a parameter (D20).

    /// <summary>Radarr <c>DELETE /api/v3/moviefile/{id}</c> (200, unknown 404).</summary>
    public Task DeleteMovieFileAsync(ArrConnection connection, int movieFileId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/moviefile/{movieFileId}"), null, cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/episodefile/{id}</c> (200; the spec names no 404, the controller answers it anyway).</summary>
    public Task DeleteEpisodeFileAsync(ArrConnection connection, int episodeFileId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/episodefile/{episodeFileId}"), null, cancellationToken);

    /// <summary>Radarr <c>GET /api/v3/movie/{id}</c> as the raw object (for the PUT with all fields).</summary>
    public Task<JsonObject> GetMovieResourceAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        GetAsync<JsonObject>(connection, FormattableString.Invariant($"api/v3/movie/{movieId}"), cancellationToken);

    /// <summary>Radarr <c>PUT /api/v3/movie/{id}?moveFiles=false</c> with the whole resource (202).</summary>
    public Task PutMovieResourceAsync(ArrConnection connection, int movieId, JsonObject resource, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, FormattableString.Invariant($"api/v3/movie/{movieId}?moveFiles=false"), resource, cancellationToken);

    /// <summary>Sonarr <c>GET /api/v3/series/{id}</c> as the raw object (for the PUT with the complete <c>seasons</c> array).</summary>
    public Task<JsonObject> GetSeriesResourceAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        GetAsync<JsonObject>(connection, FormattableString.Invariant($"api/v3/series/{seriesId}"), cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/series/{id}?moveFiles=false</c> with the whole resource (200).</summary>
    public Task PutSeriesResourceAsync(ArrConnection connection, int seriesId, JsonObject resource, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Put, FormattableString.Invariant($"api/v3/series/{seriesId}?moveFiles=false"), resource, cancellationToken);

    /// <summary>Sonarr <c>PUT /api/v3/episode/monitor</c> with <c>EpisodesMonitoredResource</c> (<c>episodeIds</c>, <c>monitored</c>), 200 without a body.</summary>
    public Task PutEpisodesMonitoredAsync(ArrConnection connection, IReadOnlyList<int> episodeIds, bool monitored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);
        var body = new JsonObject { ["episodeIds"] = new JsonArray([.. episodeIds.Select(id => (JsonNode)id)]), ["monitored"] = monitored };
        return SendOnlyAsync(connection, HttpMethod.Put, "api/v3/episode/monitor", body, cancellationToken);
    }

    /// <summary>Radarr <c>DELETE /api/v3/movie/{id}?deleteFiles=false&amp;addImportExclusion=true</c>, fixed (D20).</summary>
    public Task RemoveMovieAsync(ArrConnection connection, int movieId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/movie/{movieId}?deleteFiles=false&addImportExclusion=true"), null,
            cancellationToken);

    /// <summary>Sonarr <c>DELETE /api/v3/series/{id}?deleteFiles=false&amp;addImportListExclusion=true</c>, fixed (D20).</summary>
    public Task RemoveSeriesAsync(ArrConnection connection, int seriesId, CancellationToken cancellationToken) =>
        SendOnlyAsync(connection, HttpMethod.Delete, FormattableString.Invariant($"api/v3/series/{seriesId}?deleteFiles=false&addImportListExclusion=true"),
            null, cancellationToken);

    // Requests (D146), checked 2026-12-07 against openapi.json and the controllers, branch develop (Radarr 68dd818a7a,
    // Sonarr 5c6c271fda); routes, fields and behaviour in src/Snugshelf.Addons.Arr/CLAUDE.md "Spec state".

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

    private Task<T> GetAsync<T>(ArrConnection connection, string relative, CancellationToken cancellationToken) =>
        CallAsync(connection, HttpMethod.Get, relative, null, ReadAsync<T>, cancellationToken);

    private Task<JsonObject> SendJsonAsync(ArrConnection connection, HttpMethod method, string relative, JsonNode body, CancellationToken cancellationToken) =>
        CallAsync(connection, method, relative, body, ReadAsync<JsonObject>, cancellationToken);

    // The status decides, so an answer whose body never ends still counts as done.
    private Task SendOnlyAsync(ArrConnection connection, HttpMethod method, string relative, JsonNode? body, CancellationToken cancellationToken) =>
        CallAsync(connection, method, relative, body, (_, _) => Task.FromResult(true), cancellationToken);

    private async Task<T> CallAsync<T>(ArrConnection connection, HttpMethod method, string relative, JsonNode? body,
        Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var limit = new CancellationTokenSource(CallLimit, context.TimeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var client = clients.Create(ArrNames.HttpClient);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var request = Request(connection, method, relative, body);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw await RefusedAsync(connection, response, method, relative, either.Token, cancellationToken).ConfigureAwait(false);
            return await read(response.Content, either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure(connection, ArrErrors.Unreachable, "The instance did not answer in time.", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Failure(connection, ArrErrors.Unreachable, $"The instance is not reachable: {e.Message}", e);
        }
        catch (JsonException e)
        {
            throw Failure(connection, ArrErrors.BadResponse, "The instance sent an answer that is not *arr API v3 JSON.", e);
        }
    }

    private static HttpRequestMessage Request(ArrConnection connection, HttpMethod method, string relative, JsonNode? body)
    {
        var request = new HttpRequestMessage(method, new Uri(connection.BaseUri, relative));
        try
        {
            request.Headers.Add("X-Api-Key", connection.ApiKey);
        }
        catch (FormatException)
        {
            request.Dispose();
            throw new ArrApiException(ArrErrors.Unauthorized, "The API key cannot be sent as a header.");
        }
        request.Headers.Accept.ParseAdd("application/json");
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    private static async Task<T> ReadAsync<T>(HttpContent content, CancellationToken cancellationToken)
    {
        T? value;
        try
        {
            value = await content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            // An unknown charset, or another JSON type where a JsonObject is expected.
            throw new JsonException(e.Message, e);
        }
        if (value is IEnumerable<object?> list && list.Contains(null))
            throw new JsonException("A list holds null.");
        return value ?? throw new ArrApiException(ArrErrors.BadResponse, "The instance sent an empty answer.");
    }

    private static async Task<ArrApiException> RefusedAsync(ArrConnection connection, HttpResponseMessage response, HttpMethod method, string relative,
        CancellationToken either, CancellationToken caller)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new ArrApiException(ArrErrors.Unauthorized, "The instance rejected the API key.");
        var detail = response.StatusCode == HttpStatusCode.BadRequest ? await ReadDetailAsync(connection, response, either, caller).ConfigureAwait(false) : null;
        return new ArrApiException(ArrErrors.BadResponse, $"The instance answered {(int)response.StatusCode} for {method} {relative.Split('?')[0]}.{detail}")
        {
            HttpStatus = (int)response.StatusCode,
        };
    }

    /// <summary>
    /// The validation message of a 400 (FluentValidation errors as a list of <c>errorMessage</c>), shortened. The status is known
    /// by then, so a body that is cut or stalls only leaves the message out.
    /// </summary>
    private static async Task<string?> ReadDetailAsync(ArrConnection connection, HttpResponseMessage response, CancellationToken either, CancellationToken caller)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(either).ConfigureAwait(false);
            var messages = JsonNode.Parse(text) is JsonArray errors
                ? errors.Select(e => (e as JsonObject)?["errorMessage"]?.GetValue<string>()).OfType<string>().ToList()
                : [];
            var detail = WithoutKey(connection, messages.Count > 0 ? string.Join("; ", messages) : text);
            return string.IsNullOrWhiteSpace(detail) ? null : " " + (detail.Length > 300 ? detail[..300] : detail);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or HttpRequestException or IOException
            || (e is OperationCanceledException && !caller.IsCancellationRequested))
        {
            return null;
        }
    }

    private static ArrApiException Failure(ArrConnection connection, string code, string message, Exception inner) =>
        new(code, WithoutKey(connection, message), MentionsKey(connection, inner.ToString()) ? null : inner);

    private static string WithoutKey(ArrConnection connection, string text) =>
        MentionsKey(connection, text) ? text.Replace(connection.ApiKey, "***", StringComparison.Ordinal) : text;

    private static bool MentionsKey(ArrConnection connection, string text) =>
        connection.ApiKey.Length > 0 && text.Contains(connection.ApiKey, StringComparison.Ordinal);
}

/// <summary>A failed *arr call with a code of <see cref="ArrErrors"/>.</summary>
internal sealed class ArrApiException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;

    /// <summary>The HTTP status of an answer outside 2xx (404 = unknown entry), else <c>null</c>.</summary>
    public int? HttpStatus { get; init; }
}
