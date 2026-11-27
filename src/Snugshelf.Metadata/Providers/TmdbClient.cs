using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;

namespace Snugshelf.Metadata.Providers;

/// <summary>TMDB ist nicht erreichbar (nach den Wiederholungen). Der Refresh behält dann die lokalen Daten.</summary>
public sealed class TmdbUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Eine Folge einer TMDB-Staffel in der Ordnung <c>tmdb.aired</c>.</summary>
/// <summary>Ein Treffer der TMDB-Suche für den Fix-Match (D64).</summary>
public sealed record TmdbCandidate(string Id, string Title, string? OriginalTitle, int? Year, string? Overview);

public sealed record TmdbEpisode(int Season, int Episode, string Id, MetadataRecord Record);

/// <summary>
/// TMDB-API v3 (optional, ARCHITECTURE §5): Suche, Details mit Credits, Freigaben, Keywords und externen IDs, Staffeln.
/// Schlüssel aus <c>Metadata:TmdbApiKey</c>: ein v3-Key als <c>api_key</c>, ein v4-Lesetoken (JWT) als Bearer.
/// Wiederholt bei 429, 5xx und Netzfehlern mit Backoff (1 s, 2 s, <c>Retry-After</c> bis 10 s), danach
/// <see cref="TmdbUnavailableException"/>.
/// </summary>
public sealed class TmdbClient
{
    public static readonly Uri DefaultBaseUri = new("https://api.themoviedb.org/3/");
    public static readonly Uri ImageBaseUri = new("https://image.tmdb.org/t/p/original");

    private const int Attempts = 3;
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly TimeProvider _time;

    public TmdbClient(HttpClient http, string apiKey, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _http = http;
        _http.BaseAddress ??= DefaultBaseUri;
        _apiKey = apiKey.Trim();
        _time = time;
    }

    private bool IsBearer => _apiKey.StartsWith("eyJ", StringComparison.Ordinal);

    /// <summary>
    /// TMDB-ID des wahrscheinlichsten Treffers (D117): nur Titel, die (normalisiert) gleich sind oder den gesuchten enthalten,
    /// davon zuerst die im Jahr ±1, darin der gleiche Titel vor dem längeren, dann die Reihenfolge von TMDB. Ein Fehlgriff
    /// wird per Fix-Match korrigiert.
    /// </summary>
    public async Task<string?> SearchAsync(bool isShow, string title, int? year, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(title);
        var wanted = Normalize(title);
        if (wanted.Length == 0)
            return null;
        var json = await GetAsync(SearchPath(isShow, title, year, language), cancellationToken).ConfigureAwait(false);
        return (json?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(r => (Result: r, Title: TitleMatch(wanted, Normalize(Str(r, isShow ? "name" : "title")), Normalize(Str(r, isShow ? "original_name" : "original_title"))),
                InYear: year is { } y && DateYear(Str(r, isShow ? "first_air_date" : "release_date")) is { } found && Math.Abs(found - y) <= 1))
            .Where(c => c.Title != TitleRelation.None)
            .OrderByDescending(c => c.InYear).ThenBy(c => c.Title)
            .Select(c => c.Result["id"]?.ToString())
            .FirstOrDefault();
    }

    private enum TitleRelation
    {
        Same,
        Contains,
        None,
    }

    private static TitleRelation TitleMatch(string wanted, params string[] titles) =>
        titles.Where(t => t.Length > 0)
            .Select(t => t == wanted ? TitleRelation.Same : t.Contains(wanted, StringComparison.Ordinal) ? TitleRelation.Contains : TitleRelation.None)
            .DefaultIfEmpty(TitleRelation.None).Min();

    /// <summary>
    /// Kandidaten für den Fix-Match (D64): die ersten <paramref name="limit"/> Treffer der TMDB-Suche in deren Reihenfolge,
    /// ohne Bild-URLs (der Browser lädt keine fremden Bilder, CSP).
    /// </summary>
    public async Task<IReadOnlyList<TmdbCandidate>> SearchCandidatesAsync(bool isShow, string query, int? year, string language, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var json = await GetAsync(SearchPath(isShow, query, year, language), cancellationToken).ConfigureAwait(false);
        return [.. (json?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(r => r["id"] is JsonValue && Str(r, isShow ? "name" : "title") is not null)
            .Take(limit)
            .Select(r => new TmdbCandidate(
                r["id"]!.ToString(),
                Str(r, isShow ? "name" : "title")!,
                Str(r, isShow ? "original_name" : "original_title"),
                DateYear(Str(r, isShow ? "first_air_date" : "release_date")),
                Str(r, "overview")))];
    }

    private static string SearchPath(bool isShow, string text, int? year, string language)
    {
        var path = $"search/{(isShow ? "tv" : "movie")}?query={Uri.EscapeDataString(text)}&language={language}&include_adult=false";
        if (year is { } y)
            path += isShow ? $"&first_air_date_year={y}" : $"&year={y}";
        return path;
    }

    /// <summary>TMDB-ID über eine IMDb- oder TVDB-ID (<c>/find</c>).</summary>
    public async Task<string?> FindAsync(bool isShow, string provider, string value, CancellationToken cancellationToken)
    {
        var source = provider switch { "imdb" => "imdb_id", "tvdb" => "tvdb_id", _ => null };
        if (source is null)
            return null;
        var json = await GetAsync($"find/{Uri.EscapeDataString(value)}?external_source={source}", cancellationToken).ConfigureAwait(false);
        var results = json?[isShow ? "tv_results" : "movie_results"] as JsonArray;
        return results?.OfType<JsonObject>().FirstOrDefault()?["id"]?.ToString();
    }

    /// <summary>Details eines Films oder einer Serie, <c>null</c> bei 404.</summary>
    public async Task<MetadataRecord?> GetAsync(bool isShow, string tmdbId, string language, string ratingCountry, CancellationToken cancellationToken)
    {
        var append = isShow ? "credits,content_ratings,external_ids,keywords" : "credits,release_dates,external_ids,keywords";
        var json = await GetAsync($"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}&append_to_response={append}", cancellationToken)
            .ConfigureAwait(false);
        if (json is null)
            return null;

        var record = new MetadataRecord
        {
            Title = Str(json, isShow ? "name" : "title"),
            OriginalTitle = Str(json, isShow ? "original_name" : "original_title"),
            Summary = Str(json, "overview"),
            ReleaseDate = DateOf(Str(json, isShow ? "first_air_date" : "release_date")),
            Rating = Rating(json),
        };
        record.Year = record.ReleaseDate?.Year;
        if (isShow)
            record.SeriesStatus = SeriesStatusOf(Str(json, "status"));
        if (!isShow && json["runtime"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number && json["runtime"]!.GetValue<int>() > 0)
            record.Runtime = TimeSpan.FromMinutes(json["runtime"]!.GetValue<int>());
        record.Genres.AddRange((json["genres"] as JsonArray ?? []).OfType<JsonObject>().Select(g => Str(g, "name")).OfType<string>());
        var keywords = json["keywords"]?[isShow ? "results" : "keywords"] as JsonArray ?? [];
        record.Tags.AddRange(keywords.OfType<JsonObject>().Select(k => Str(k, "name")).OfType<string>());
        record.ExternalIds["tmdb"] = tmdbId;
        var external = json["external_ids"] as JsonObject;
        if ((Str(external, "imdb_id") ?? Str(json, "imdb_id")) is { } imdb)
            record.ExternalIds["imdb"] = imdb;
        if (external?["tvdb_id"] is { } tvdb && tvdb.GetValueKind() == System.Text.Json.JsonValueKind.Number)
            record.ExternalIds["tvdb"] = tvdb.ToString();
        if (json["belongs_to_collection"] is JsonObject collection)
        {
            record.CollectionName = Str(collection, "name");
            record.CollectionTmdbId = collection["id"]?.ToString();
        }
        // Mit Länderpräfix (D66 Punkt 11): Nach einem Wechsel von RatingCountry ohne Freigabe des neuen Landes bleibt der
        // alte Rohwert stehen und wird weiter über die Tabelle seines Landes bewertet.
        record.ContentRating = (isShow ? ShowCertification(json, ratingCountry) : MovieCertification(json, ratingCountry)) is { } certification
            ? $"{ratingCountry}:{certification}"
            : null;
        AddCredits(json["credits"] as JsonObject, record);
        AddImage(record, ImageKind.Poster, Str(json, "poster_path"));
        AddImage(record, ImageKind.Backdrop, Str(json, "backdrop_path"));
        return record;
    }

    /// <summary>
    /// TMDB <c>status</c> einer Serie (M4 Welle 0b, M-4): <c>Returning Series</c>/<c>In Production</c> → laufend,
    /// <c>Ended</c>/<c>Canceled</c> → beendet, alles andere (<c>Planned</c>, <c>Pilot</c>, leer) unbekannt.
    /// </summary>
    public static SeriesStatus? SeriesStatusOf(string? status) => status switch
    {
        "Returning Series" or "In Production" => Core.Entities.SeriesStatus.Continuing,
        "Ended" or "Canceled" or "Cancelled" => Core.Entities.SeriesStatus.Ended,
        _ => null,
    };

    /// <summary>Folgen einer Staffel (Ordnung <c>tmdb.aired</c>), dazu das Staffelposter. <c>null</c> bei 404.</summary>
    public async Task<(MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)?> GetSeasonAsync(string tmdbId, int season, string language, CancellationToken cancellationToken)
    {
        var json = await GetAsync($"tv/{Uri.EscapeDataString(tmdbId)}/season/{season}?language={language}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var seasonRecord = new MetadataRecord { Title = Str(json, "name"), Summary = Str(json, "overview"), ReleaseDate = DateOf(Str(json, "air_date")) };
        seasonRecord.Year = seasonRecord.ReleaseDate?.Year;
        AddImage(seasonRecord, ImageKind.Poster, Str(json, "poster_path"));
        var episodes = new List<TmdbEpisode>();
        foreach (var e in (json["episodes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (e["episode_number"]?.GetValue<int>() is not { } number || e["id"]?.ToString() is not { } id)
                continue;
            var record = new MetadataRecord
            {
                Title = Str(e, "name"),
                Summary = Str(e, "overview"),
                ReleaseDate = DateOf(Str(e, "air_date")),
                Rating = Rating(e),
                Season = season,
                Episode = number,
            };
            record.Year = record.ReleaseDate?.Year;
            if (e["runtime"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number && e["runtime"]!.GetValue<int>() > 0)
                record.Runtime = TimeSpan.FromMinutes(e["runtime"]!.GetValue<int>());
            record.ExternalIds["tmdb"] = id;
            AddImage(record, ImageKind.Thumb, Str(e, "still_path"));
            episodes.Add(new TmdbEpisode(season, number, id, record));
        }
        return (seasonRecord, episodes);
    }

    private async Task<JsonObject?> GetAsync(string relative, CancellationToken cancellationToken)
    {
        if (!IsBearer)
            relative += (relative.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_apiKey);
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan delay;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(relative, UriKind.Relative));
                if (IsBearer)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;
                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    return JsonNode.Parse(body) as JsonObject;
                }
                if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                    throw new TmdbUnavailableException($"TMDB answered {(int)response.StatusCode}.");
                if (attempt >= Attempts)
                    throw new TmdbUnavailableException($"TMDB answered {(int)response.StatusCode}.");
                delay = Backoff(attempt, response.Headers.RetryAfter?.Delta);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= Attempts)
                    throw new TmdbUnavailableException("TMDB is not reachable.", e);
                delay = Backoff(attempt, null);
            }
            await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TimeSpan Backoff(int attempt, TimeSpan? retryAfter) =>
        retryAfter is { } wait && wait > TimeSpan.Zero
            ? (wait > MaxRetryAfter ? MaxRetryAfter : wait)
            : TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));

    private static void AddImage(MetadataRecord record, ImageKind kind, string? path)
    {
        if (path is { Length: > 1 } && path[0] == '/')
            record.Images.Add(new ImageCandidate(kind, new Uri(ImageBaseUri + path)));
    }

    private static void AddCredits(JsonObject? credits, MetadataRecord record)
    {
        if (credits is null)
            return;
        var order = 0;
        foreach (var cast in (credits["cast"] as JsonArray ?? []).OfType<JsonObject>().Take(50))
        {
            if (Str(cast, "name") is { } name)
                record.Credits.Add(new CreditRecord(name, CreditKind.Actor, Str(cast, "character"), order++, cast["id"]?.ToString()));
        }
        foreach (var crew in (credits["crew"] as JsonArray ?? []).OfType<JsonObject>())
        {
            CreditKind? kind = Str(crew, "job") switch
            {
                "Director" => CreditKind.Director,
                "Screenplay" or "Writer" => CreditKind.Writer,
                "Producer" => CreditKind.Producer,
                _ => null,
            };
            if (kind is { } k && Str(crew, "name") is { } name)
                record.Credits.Add(new CreditRecord(name, k, Str(crew, "job"), order++, crew["id"]?.ToString()));
        }
    }

    private static string? MovieCertification(JsonObject json, string country) =>
        (json["release_dates"]?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(r => Str(r, "iso_3166_1") == country)
            .SelectMany(r => (r["release_dates"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(d => Str(d, "certification")).FirstOrDefault(c => c is not null);

    private static string? ShowCertification(JsonObject json, string country) =>
        (json["content_ratings"]?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(r => Str(r, "iso_3166_1") == country).Select(r => Str(r, "rating")).FirstOrDefault(c => c is not null);

    private static int? Rating(JsonObject json) =>
        json["vote_count"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number && json["vote_count"]!.GetValue<int>() > 0
        && json["vote_average"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? (int)Math.Round(json["vote_average"]!.GetValue<double>() * 10)
            : null;

    private static string? Str(JsonObject? json, string name) =>
        json?[name] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
        && value.GetValue<string>() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static DateOnly? DateOf(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static int? DateYear(string? text) => DateOf(text)?.Year;

    /// <summary>Kleinbuchstaben, nur Buchstaben und Ziffern, ohne Akzente.</summary>
    public static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;
        var decomposed = title.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }
}
