using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>TMDB ist nicht erreichbar (nach den Wiederholungen). Der Refresh behält dann die lokalen Daten.</summary>
public sealed class TmdbUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Eine Folge einer TMDB-Staffel in der Ordnung <c>tmdb.aired</c>.</summary>
/// <summary>Ein Treffer der TMDB-Suche für den Fix-Match (D64).</summary>
public sealed record TmdbCandidate(string Id, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterPath = null);

public sealed record TmdbEpisode(int Season, int Episode, string Id, MetadataRecord Record);

/// <summary>
/// TMDB-API v3 (optional, ARCHITECTURE §5): Suche, Details mit Credits, Freigaben, Keywords und externen IDs, Staffeln.
/// Schlüssel aus <c>Metadata:TmdbApiKey</c>: ein v3-Key als <c>api_key</c>, ein v4-Lesetoken (JWT) als Bearer.
/// Wiederholt bei 429, 5xx und Netzfehlern mit Backoff (1 s, 2 s, <c>Retry-After</c> bis 10 s), danach
/// <see cref="TmdbUnavailableException"/>.
/// </summary>
public sealed partial class TmdbClient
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
        var results = await SearchResultsAsync(isShow, title, year, language, cancellationToken).ConfigureAwait(false);
        return results
            .Select(r => (r.Result, Title: TitleMatch(wanted, [.. r.Titles.Select(Normalize)]),
                InYear: year is { } y && DateYear(Str(r.Result, isShow ? "first_air_date" : "release_date")) is { } found && Math.Abs(found - y) <= 1))
            .Where(c => c.Title != TitleRelation.None)
            .OrderByDescending(c => c.InYear).ThenBy(c => c.Title)
            .Select(c => c.Result["id"]?.ToString())
            .FirstOrDefault();
    }

    /// <summary>Ein Suchtreffer mit allen Titeln, unter denen er passt (Zielsprache, Englisch, Original), und der Anzeige.</summary>
    private sealed record SearchResult(JsonObject Result, string Id, string Title, string? Overview, IReadOnlyList<string> Titles);

    /// <summary>
    /// Treffer in der Zielsprache, bei einer anderen als Englisch zusätzlich die englische Suche, zusammengeführt per ID
    /// (D120): Ohne Übersetzung nennt TMDB den Originaltitel, Ordner tragen aber oft den englischen. Reihenfolge von TMDB,
    /// erst die Treffer der Zielsprache. Angezeigt werden Titel und Overview der Zielsprache, ohne Übersetzung die englischen.
    /// </summary>
    private async Task<IReadOnlyList<SearchResult>> SearchResultsAsync(bool isShow, string text, int? year, string language, CancellationToken cancellationToken)
    {
        var (nameField, originalField) = isShow ? ("name", "original_name") : ("title", "original_title");
        var target = Results(await GetAsync(SearchPath(isShow, text, year, language), cancellationToken).ConfigureAwait(false));
        var english = MetadataLanguages.IsEnglish(language)
            ? []
            : Results(await GetAsync(SearchPath(isShow, text, year, MetadataLanguages.Default), cancellationToken).ConfigureAwait(false));
        var englishById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var r in english)
        {
            if (IdOf(r) is { } id)
                englishById.TryAdd(id, r);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<SearchResult>();
        foreach (var r in target.Concat(english))
        {
            if (IdOf(r) is not { } id || Str(r, nameField) is not { } name || !seen.Add(id))
                continue;
            var en = englishById.GetValueOrDefault(id);
            var original = Str(r, originalField);
            var translated = name != original || Str(r, "original_language") == MetadataLanguages.Base(language);
            var shown = translated ? name : Str(en, nameField) ?? name;
            merged.Add(new SearchResult(r, id, shown, Str(r, "overview") ?? Str(en, "overview"),
                [.. new[] { name, Str(en, nameField), original }.OfType<string>().Distinct(StringComparer.Ordinal)]));
        }
        return merged;

        static List<JsonObject> Results(JsonObject? json) => [.. (json?["results"] as JsonArray ?? []).OfType<JsonObject>()];

        static string? IdOf(JsonObject r) => r["id"] is JsonValue value ? value.ToString() : null;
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
    /// Titel in der Zielsprache, sonst Englisch (D120). <see cref="TmdbCandidate.PosterPath"/> ist der TMDB-Pfad, den
    /// Snugshelf selbst ausliefert (der Browser lädt keine fremden Bilder, CSP).
    /// </summary>
    public async Task<IReadOnlyList<TmdbCandidate>> SearchCandidatesAsync(bool isShow, string query, int? year, string language, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var results = await SearchResultsAsync(isShow, query, year, language, cancellationToken).ConfigureAwait(false);
        return [.. results.Take(limit).Select(r => new TmdbCandidate(
            r.Id,
            r.Title,
            Str(r.Result, isShow ? "original_name" : "original_title"),
            DateYear(Str(r.Result, isShow ? "first_air_date" : "release_date")),
            r.Overview,
            Str(r.Result, "poster_path") is { } poster && IsImagePath(poster) ? poster : null))];
    }

    /// <summary>Pfad eines TMDB-Bildes, wie Snugshelf ihn durchreicht (SSRF): nur ein Dateiname, kein Verzeichnis.</summary>
    public static bool IsImagePath(string? path) => path is not null && ImagePathPattern().IsMatch(path);

    [GeneratedRegex("^/[A-Za-z0-9_-]+\\.(jpg|png)$")]
    private static partial Regex ImagePathPattern();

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

    /// <summary>
    /// Details eines Films oder einer Serie, <c>null</c> bei 404. Bei einer anderen Sprache als Englisch (D120) kommen Titel und
    /// Overview ohne Übersetzung aus der englischen (nicht dem Original, außer das Original ist die Zielsprache), das Poster
    /// bevorzugt die Zielsprache, dann Englisch, dann ohne Text.
    /// </summary>
    public async Task<MetadataRecord?> GetAsync(bool isShow, string tmdbId, string language, string ratingCountry, CancellationToken cancellationToken)
    {
        var english = MetadataLanguages.IsEnglish(language);
        var append = (isShow ? "credits,content_ratings,external_ids,keywords" : "credits,release_dates,external_ids,keywords")
            + (english ? "" : ",translations,images");
        var path = $"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}&append_to_response={append}";
        if (!english)
            path += $"&include_image_language={MetadataLanguages.Base(language)},en,null";
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;

        var nameField = isShow ? "name" : "title";
        var original = Str(json, isShow ? "original_name" : "original_title");
        var text = LocalizedText.Of(json, language);
        var record = new MetadataRecord
        {
            Title = text.Get(nameField, original),
            OriginalTitle = original,
            Summary = text.Get("overview", Str(json, "overview")),
            ReleaseDate = DateOf(Str(json, isShow ? "first_air_date" : "release_date")),
            Rating = Rating(json),
            OriginalLanguage = UiLanguages.ToIso6391(Str(json, "original_language")),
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
            record.CollectionKey = collection["id"]?.ToString();
            record.CollectionProvider = record.CollectionKey is null ? null : TmdbIds.ProviderId;
        }
        // Mit Länderpräfix (D66 Punkt 11): Nach einem Wechsel von RatingCountry ohne Freigabe des neuen Landes bleibt der
        // alte Rohwert stehen und wird weiter über die Tabelle seines Landes bewertet.
        record.ContentRating = (isShow ? ShowCertification(json, ratingCountry) : MovieCertification(json, ratingCountry)) is { } certification
            ? $"{ratingCountry}:{certification}"
            : null;
        AddCredits(json["credits"] as JsonObject, record);
        AddImage(record, ImageKind.Poster, english ? Str(json, "poster_path") : PosterFor(json, language) ?? Str(json, "poster_path"));
        AddImage(record, ImageKind.Backdrop, Str(json, "backdrop_path"));
        return record;
    }

    /// <summary>
    /// Text fields of a details response in the target language with the English fallback (D120): the translation of the target
    /// language, in the original language the response itself, then the English translation, then the response as delivered.
    /// </summary>
    private sealed record LocalizedText(JsonObject Json, bool English, JsonObject? Target, JsonObject? Fallback, bool InOriginal)
    {
        public static LocalizedText Of(JsonObject json, string language)
        {
            if (MetadataLanguages.IsEnglish(language))
                return new LocalizedText(json, true, null, null, false);
            var (target, fallback) = Translations(json, language);
            // In der Originalsprache ist die Antwort selbst schon „übersetzt“, auch ohne Eintrag in translations.
            return new LocalizedText(json, false, target, fallback, Str(json, "original_language") == MetadataLanguages.Base(language));
        }

        /// <summary><paramref name="original"/> is the value that counts when the target language is the original language.</summary>
        public string? Get(string field, string? original) => English
            ? Str(Json, field)
            : Str(Target, field) ?? (InOriginal ? original : null) ?? Str(Fallback, field) ?? Str(Json, field);
    }

    /// <summary>
    /// Daten der Übersetzung in die Zielsprache (gleiche Region zuerst) und der englischen (<c>US</c> zuerst) aus
    /// <c>append_to_response=translations</c>. Fehlt eine, ist sie <c>null</c>.
    /// </summary>
    private static (JsonObject? Target, JsonObject? English) Translations(JsonObject json, string language)
    {
        var all = (json["translations"]?["translations"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var region = language.Length > 3 ? language[3..] : null;
        return (Pick(MetadataLanguages.Base(language), region), Pick("en", "US"));

        JsonObject? Pick(string lang, string? preferred) => all
            .Where(t => Str(t, "iso_639_1") == lang)
            .OrderByDescending(t => Str(t, "iso_3166_1") == preferred)
            .Select(t => t["data"] as JsonObject).FirstOrDefault(d => d is not null);
    }

    /// <summary>Erstes Poster aus <c>images</c> in der Zielsprache, dann Englisch, dann ohne Sprache (Reihenfolge von TMDB).</summary>
    private static string? PosterFor(JsonObject json, string language)
    {
        var posters = (json["images"]?["posters"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        foreach (var lang in new[] { MetadataLanguages.Base(language), "en", null })
        {
            if (posters.FirstOrDefault(p => Str(p, "iso_639_1") == lang) is { } poster && Str(poster, "file_path") is { } file)
                return file;
        }
        return null;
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

    /// <summary>
    /// Folgen einer Staffel (Ordnung <c>tmdb.aired</c>), dazu das Staffelposter. <c>null</c> bei 404. Bei einer anderen Sprache
    /// als Englisch (D120) füllt die englische Staffel, was fehlt: leere oder nur nummerierte Folgentitel
    /// (<c>Folge 3</c>), leere Overviews.
    /// </summary>
    public async Task<(MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)?> GetSeasonAsync(string tmdbId, int season, string language, CancellationToken cancellationToken)
    {
        var result = await GetSeasonInAsync(tmdbId, season, language, cancellationToken).ConfigureAwait(false);
        if (result is not { } target || MetadataLanguages.IsEnglish(language))
            return result;
        if (target.Episodes.All(e => !IsPlaceholder(e.Record.Title) && e.Record.Summary is not null) && target.Season.Summary is not null)
            return target;
        if (await GetSeasonInAsync(tmdbId, season, MetadataLanguages.Default, cancellationToken).ConfigureAwait(false) is not { } english)
            return target;
        target.Season.Summary ??= english.Season.Summary;
        var byNumber = new Dictionary<int, TmdbEpisode>();
        foreach (var e in english.Episodes)
            byNumber.TryAdd(e.Episode, e);
        foreach (var episode in target.Episodes)
        {
            if (!byNumber.TryGetValue(episode.Episode, out var en))
                continue;
            if (IsPlaceholder(episode.Record.Title) && !IsPlaceholder(en.Record.Title))
                episode.Record.Title = en.Record.Title;
            episode.Record.Summary ??= en.Record.Summary;
        }
        return target;
    }

    /// <summary>Folgentitel, den TMDB ohne Übersetzung setzt: leer oder nur Wort plus Nummer (<c>Episode 3</c>, <c>Folge 3</c>).</summary>
    public static bool IsPlaceholder(string? title) => title is null || PlaceholderTitle().IsMatch(title);

    [GeneratedRegex(@"^\p{L}+\.?\s*\d+$")]
    private static partial Regex PlaceholderTitle();

    private async Task<(MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)?> GetSeasonInAsync(string tmdbId, int season, string language, CancellationToken cancellationToken)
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
            // Gastrollen und Stab der Folge (D124), die Hauptrollen trägt die Serie.
            AddCredits(e["guest_stars"] as JsonArray, e["crew"] as JsonArray, record);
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
        if (credits is not null)
            AddCredits(credits["cast"] as JsonArray, credits["crew"] as JsonArray, record);
    }

    /// <summary>Darsteller in der Reihenfolge von TMDB (<c>order</c>, sonst wie geliefert), danach Regie, Buch, Produktion.</summary>
    private static void AddCredits(JsonArray? castList, JsonArray? crewList, MetadataRecord record)
    {
        var order = 0;
        var cast = (castList ?? []).OfType<JsonObject>().Select((c, i) => (Json: c, Index: i))
            .OrderBy(c => c.Json["order"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? c.Json["order"]!.GetValue<int>() : int.MaxValue)
            .ThenBy(c => c.Index).Select(c => c.Json).Take(50);
        foreach (var actor in cast)
        {
            if (Str(actor, "name") is { } name)
                record.Credits.Add(new CreditRecord(name, CreditKind.Actor, Str(actor, "character"), order++, actor["id"]?.ToString(), ProfileOf(actor), TmdbIds.ProviderId));
        }
        foreach (var crew in (crewList ?? []).OfType<JsonObject>())
        {
            CreditKind? kind = Str(crew, "job") switch
            {
                "Director" => CreditKind.Director,
                "Screenplay" or "Writer" => CreditKind.Writer,
                "Producer" => CreditKind.Producer,
                _ => null,
            };
            if (kind is { } k && Str(crew, "name") is { } name)
                record.Credits.Add(new CreditRecord(name, k, Str(crew, "job"), order++, crew["id"]?.ToString(), ProfileOf(crew), TmdbIds.ProviderId));
        }
    }

    private static string? ProfileOf(JsonObject person) => Str(person, "profile_path") is { } path && IsImagePath(path) ? path : null;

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
