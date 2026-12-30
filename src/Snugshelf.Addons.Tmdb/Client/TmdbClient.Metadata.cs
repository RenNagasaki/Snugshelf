using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Tmdb;

internal sealed partial class TmdbClient
{
    private const string OriginalImageAddress = TmdbImages.BaseAddress + "original";

    private const int MaxCast = 50;

    /// <summary>
    /// The TMDB id of the most likely hit (D117): only titles that (normalized) equal or contain the wanted one, of these first
    /// the ones within a year of <paramref name="year"/>, there the equal title before the longer one, then the order of TMDB.
    /// </summary>
    public async Task<string?> SearchAsync(bool isShow, string title, int? year, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(title);
        var wanted = Normalize(title);
        if (wanted.Length == 0)
            return null;
        var results = await SearchResultsAsync(isShow, title, year, language, cancellationToken).ConfigureAwait(false);
        return results
            .Select(r => (r.Id, Title: TitleMatch(wanted, r.Titles.Select(Normalize)),
                InYear: year is { } y && DateYear(Str(r.Result, isShow ? "first_air_date" : "release_date")) is { } found && Math.Abs(found - y) <= 1))
            .Where(c => c.Title != TitleRelation.None)
            .OrderByDescending(c => c.InYear).ThenBy(c => c.Title)
            .Select(c => c.Id)
            .FirstOrDefault();
    }

    /// <summary>A search hit with every title it matches by (target language, English, original) and what is shown.</summary>
    private sealed record SearchResult(JsonObject Result, string Id, string Title, string? Overview, IReadOnlyList<string> Titles);

    /// <summary>
    /// Hits in the target language and, unless that is English, also of the English search, merged by id (D120): without a
    /// translation TMDB names the original title, folders often carry the English one. Hits of the target language come first.
    /// </summary>
    private async Task<IReadOnlyList<SearchResult>> SearchResultsAsync(bool isShow, string text, int? year, string language, CancellationToken cancellationToken)
    {
        var (nameField, originalField) = isShow ? ("name", "original_name") : ("title", "original_title");
        var target = Objects(await GetAsync(SearchPath(isShow, text, year, language), cancellationToken).ConfigureAwait(false), "results").ToList();
        var english = TmdbLanguages.IsEnglish(language)
            ? []
            : Objects(await GetAsync(SearchPath(isShow, text, year, TmdbLanguages.English), cancellationToken).ConfigureAwait(false), "results").ToList();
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
            var translated = name != original || Str(r, "original_language") == TmdbLanguages.Base(language);
            var shown = translated ? name : Str(en, nameField) ?? name;
            merged.Add(new SearchResult(r, id, shown, Str(r, "overview") ?? Str(en, "overview"),
                [.. new[] { name, Str(en, nameField), original }.OfType<string>().Distinct(StringComparer.Ordinal)]));
        }
        return merged;
    }

    private enum TitleRelation
    {
        Same,
        Contains,
        None,
    }

    private static TitleRelation TitleMatch(string wanted, IEnumerable<string> titles) =>
        titles.Where(t => t.Length > 0)
            .Select(t => t == wanted ? TitleRelation.Same : t.Contains(wanted, StringComparison.Ordinal) ? TitleRelation.Contains : TitleRelation.None)
            .DefaultIfEmpty(TitleRelation.None).Min();

    /// <summary>The first <paramref name="limit"/> hits in the order of TMDB for a manual match, titles in the target language, else English.</summary>
    public async Task<IReadOnlyList<MetadataCandidate>> SearchCandidatesAsync(
        bool isShow, string query, int? year, string language, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var results = await SearchResultsAsync(isShow, query, year, language, cancellationToken).ConfigureAwait(false);
        return [.. results.Take(limit).Select(r => new MetadataCandidate(
            r.Id,
            r.Title,
            Str(r.Result, isShow ? "original_name" : "original_title"),
            DateYear(Str(r.Result, isShow ? "first_air_date" : "release_date")),
            r.Overview,
            TmdbImages.KeyOf(Str(r.Result, "poster_path"))))];
    }

    private static string SearchPath(bool isShow, string text, int? year, string language)
    {
        var path = $"search/{(isShow ? "tv" : "movie")}?query={Uri.EscapeDataString(text)}&language={language}&include_adult=false";
        if (year is { } y)
            path += isShow ? $"&first_air_date_year={y}" : $"&year={y}";
        return path;
    }

    /// <summary>The TMDB id for an IMDb or TVDB id (<c>/find</c>).</summary>
    public async Task<string?> FindAsync(bool isShow, string provider, string value, CancellationToken cancellationToken)
    {
        var source = provider switch { "imdb" => "imdb_id", "tvdb" => "tvdb_id", _ => null };
        if (source is null)
            return null;
        var json = await GetAsync($"find/{Uri.EscapeDataString(value)}?external_source={source}", cancellationToken).ConfigureAwait(false);
        return IdOf(Objects(json, isShow ? "tv_results" : "movie_results").FirstOrDefault());
    }

    /// <summary>
    /// The data of a movie or show, <c>null</c> on 404. In a language other than English (D120) a missing title or overview comes
    /// from the English translation, and the poster prefers the target language, then English, then one without text.
    /// </summary>
    public async Task<MetadataResult?> GetAsync(bool isShow, string tmdbId, string language, string ratingCountry, CancellationToken cancellationToken)
    {
        var english = TmdbLanguages.IsEnglish(language);
        var append = (isShow ? "credits,content_ratings,external_ids,keywords" : "credits,release_dates,external_ids,keywords")
            + (english ? "" : ",translations,images");
        var path = $"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}&append_to_response={append}";
        if (!english)
            path += $"&include_image_language={TmdbLanguages.Base(language)},en,null";
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;

        var original = Str(json, isShow ? "original_name" : "original_title");
        var text = LocalizedText.Of(json, language);
        var releaseDate = DateOf(Str(json, isShow ? "first_air_date" : "release_date"));
        var certification = isShow ? ShowCertification(json, ratingCountry) : MovieCertification(json, ratingCountry);
        return new MetadataResult
        {
            Title = text.Get(isShow ? "name" : "title", original),
            OriginalTitle = original,
            Summary = text.Get("overview", Str(json, "overview")),
            ReleaseDate = releaseDate,
            Year = releaseDate?.Year,
            Rating = Rating(json),
            OriginalLanguage = TmdbLanguages.ToIso6391(Str(json, "original_language")),
            SeriesStatus = isShow ? SeriesStatusOf(Str(json, "status")) : null,
            Runtime = !isShow && Positive(json["runtime"]) is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            Genres = [.. Objects(json, "genres").Select(g => Str(g, "name")).OfType<string>()],
            Tags = [.. Objects(Child(json, "keywords"), isShow ? "results" : "keywords").Select(k => Str(k, "name")).OfType<string>()],
            ExternalIds = ExternalIds(json, tmdbId),
            Collection = Child(json, "belongs_to_collection") is { } collection && Str(collection, "name") is { } name
                ? new MetadataCollection(name, IdOf(collection))
                : null,
            // With its country, so a stored rating keeps its table after the library's rating country changes.
            ContentRating = certification is null ? null : $"{ratingCountry}:{certification}",
            Credits = Child(json, "credits") is { } credits ? Credits(Objects(credits, "cast"), Objects(credits, "crew")) : [],
            Images =
            [
                .. Image(MetadataImageKinds.Poster, english ? Str(json, "poster_path") : PosterFor(json, language) ?? Str(json, "poster_path")),
                .. Image(MetadataImageKinds.Backdrop, Str(json, "backdrop_path")),
            ],
        };
    }

    private static Dictionary<string, string> ExternalIds(JsonObject json, string tmdbId)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { [TmdbNames.ProviderId] = tmdbId };
        var external = Child(json, "external_ids");
        if ((Str(external, "imdb_id") ?? Str(json, "imdb_id")) is { } imdb)
            ids["imdb"] = imdb;
        if (external is not null && NumericId(external, "tvdb_id") is { } tvdb)
            ids["tvdb"] = tvdb;
        return ids;
    }

    /// <summary>
    /// Text fields of a details response in the target language with the English fallback (D120): the translation of the target
    /// language, in the original language the response itself, then the English translation, then the response as delivered.
    /// </summary>
    private sealed record LocalizedText(JsonObject Json, bool English, JsonObject? Target, JsonObject? Fallback, bool InOriginal)
    {
        public static LocalizedText Of(JsonObject json, string language)
        {
            if (TmdbLanguages.IsEnglish(language))
                return new LocalizedText(json, true, null, null, false);
            var (target, fallback) = Translations(json, language);
            // In the original language the response itself is the translation, even without an entry in translations.
            return new LocalizedText(json, false, target, fallback, Str(json, "original_language") == TmdbLanguages.Base(language));
        }

        /// <summary><paramref name="original"/> is the value that counts when the target language is the original language.</summary>
        public string? Get(string field, string? original) => English
            ? Str(Json, field)
            : Str(Target, field) ?? (InOriginal ? original : null) ?? Str(Fallback, field) ?? Str(Json, field);
    }

    /// <summary>The translation into the target language (same region first) and the English one (<c>US</c> first), <c>null</c> when missing.</summary>
    private static (JsonObject? Target, JsonObject? English) Translations(JsonObject json, string language)
    {
        var all = Objects(Child(json, "translations"), "translations").ToList();
        var region = language.Length > 3 ? language[3..] : null;
        return (Pick(TmdbLanguages.Base(language), region), Pick("en", "US"));

        JsonObject? Pick(string lang, string? preferred) => all
            .Where(t => Str(t, "iso_639_1") == lang)
            .OrderByDescending(t => Str(t, "iso_3166_1") == preferred)
            .Select(t => Child(t, "data")).FirstOrDefault(d => d is not null);
    }

    /// <summary>The first poster of <c>images</c> in the target language, then English, then without a language.</summary>
    private static string? PosterFor(JsonObject json, string language)
    {
        var posters = Objects(Child(json, "images"), "posters").ToList();
        foreach (var lang in new[] { TmdbLanguages.Base(language), "en", null })
        {
            if (posters.FirstOrDefault(p => Str(p, "iso_639_1") == lang) is { } poster && Str(poster, "file_path") is { } file)
                return file;
        }
        return null;
    }

    /// <summary>The contract status of a TMDB series <c>status</c>; <c>Planned</c>, <c>Pilot</c> and anything else is unknown.</summary>
    public static string? SeriesStatusOf(string? status) => status switch
    {
        "Returning Series" or "In Production" => MetadataSeriesStatuses.Continuing,
        "Ended" or "Canceled" or "Cancelled" => MetadataSeriesStatuses.Ended,
        _ => null,
    };

    /// <summary>
    /// A season with its episodes and poster (ordering <c>aired</c>), <c>null</c> on 404. In a language other than English (D120)
    /// the English season fills what is missing: empty or only numbered episode titles and empty overviews.
    /// </summary>
    public async Task<MetadataSeason?> GetSeasonAsync(string tmdbId, int season, string language, CancellationToken cancellationToken)
    {
        var target = await GetSeasonInAsync(tmdbId, season, language, cancellationToken).ConfigureAwait(false);
        if (target is null || TmdbLanguages.IsEnglish(language))
            return target;
        if (target.Episodes.All(e => !IsPlaceholder(e.Data.Title) && e.Data.Summary is not null) && target.Season.Summary is not null)
            return target;
        if (await GetSeasonInAsync(tmdbId, season, TmdbLanguages.English, cancellationToken).ConfigureAwait(false) is not { } english)
            return target;
        var byNumber = english.Episodes.DistinctBy(e => e.EpisodeNumber).ToDictionary(e => e.EpisodeNumber, e => e.Data);
        return new MetadataSeason(target.Season with { Summary = target.Season.Summary ?? english.Season.Summary },
            [.. target.Episodes.Select(e => byNumber.GetValueOrDefault(e.EpisodeNumber) is { } en ? e with { Data = Fill(e.Data, en) } : e)]);

        static MetadataResult Fill(MetadataResult data, MetadataResult en) => data with
        {
            Title = IsPlaceholder(data.Title) && !IsPlaceholder(en.Title) ? en.Title : data.Title,
            Summary = data.Summary ?? en.Summary,
        };
    }

    /// <summary>An episode title TMDB sets without a translation: empty or only a word and a number (<c>Episode 3</c>, <c>Folge 3</c>).</summary>
    public static bool IsPlaceholder(string? title) => title is null || PlaceholderTitle().IsMatch(title);

    [GeneratedRegex(@"^\p{L}+\.?\s*\d+$")]
    private static partial Regex PlaceholderTitle();

    private async Task<MetadataSeason?> GetSeasonInAsync(string tmdbId, int season, string language, CancellationToken cancellationToken)
    {
        var json = await GetAsync($"tv/{Uri.EscapeDataString(tmdbId)}/season/{season}?language={language}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var airDate = DateOf(Str(json, "air_date"));
        var data = new MetadataResult
        {
            Title = Str(json, "name"),
            Summary = Str(json, "overview"),
            ReleaseDate = airDate,
            Year = airDate?.Year,
            Images = Image(MetadataImageKinds.Poster, Str(json, "poster_path")),
        };
        return new MetadataSeason(data, [.. Objects(json, "episodes").Select(e => EpisodeOf(e, season)).OfType<MetadataEpisode>()]);
    }

    private static MetadataEpisode? EpisodeOf(JsonObject json, int season)
    {
        if (IntOf(json["episode_number"]) is not { } number || IdOf(json) is not { } id)
            return null;
        var airDate = DateOf(Str(json, "air_date"));
        return new MetadataEpisode(season, number, new MetadataResult
        {
            Title = Str(json, "name"),
            Summary = Str(json, "overview"),
            ReleaseDate = airDate,
            Year = airDate?.Year,
            Rating = Rating(json),
            Runtime = Positive(json["runtime"]) is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            SeasonNumber = season,
            EpisodeNumber = number,
            ExternalIds = new Dictionary<string, string>(StringComparer.Ordinal) { [TmdbNames.ProviderId] = id },
            // Guest roles and crew of the episode (D124), the series carries the main cast.
            Credits = Credits(Objects(json, "guest_stars"), Objects(json, "crew")),
            Images = Image(MetadataImageKinds.Thumb, Str(json, "still_path")),
        });
    }

    /// <summary>An original-size address, not a key: the stored source of an item image stays the one of before, so nothing is fetched again.</summary>
    private static IReadOnlyList<MetadataImage> Image(string kind, string? path) =>
        path is { Length: > 1 } && path[0] == '/' ? [new MetadataImage(kind, url: new Uri(OriginalImageAddress + path))] : [];

    /// <summary>The cast by <c>order</c> (else as delivered), then directors, writers and producers.</summary>
    private static List<MetadataCredit> Credits(IEnumerable<JsonObject> cast, IEnumerable<JsonObject> crew)
    {
        var credits = new List<MetadataCredit>();
        foreach (var actor in cast.OrderBy(c => IntOf(c["order"]) ?? int.MaxValue).Take(MaxCast))
        {
            if (Str(actor, "name") is { } name)
                credits.Add(new MetadataCredit(name, MetadataCreditKinds.Actor, Str(actor, "character"), credits.Count, IdOf(actor), PhotoOf(actor)));
        }
        foreach (var member in crew)
        {
            var kind = Str(member, "job") switch
            {
                "Director" => MetadataCreditKinds.Director,
                "Screenplay" or "Writer" => MetadataCreditKinds.Writer,
                "Producer" => MetadataCreditKinds.Producer,
                _ => null,
            };
            if (kind is not null && Str(member, "name") is { } name)
                credits.Add(new MetadataCredit(name, kind, Str(member, "job"), credits.Count, IdOf(member), PhotoOf(member)));
        }
        return credits;

        static string? PhotoOf(JsonObject person) => TmdbImages.KeyOf(Str(person, "profile_path"));
    }

    private static string? MovieCertification(JsonObject json, string country) =>
        Objects(Child(json, "release_dates"), "results")
            .Where(r => Str(r, "iso_3166_1") == country)
            .SelectMany(r => Objects(r, "release_dates"))
            .Select(d => Str(d, "certification")).FirstOrDefault(c => c is not null);

    private static string? ShowCertification(JsonObject json, string country) =>
        Objects(Child(json, "content_ratings"), "results")
            .Where(r => Str(r, "iso_3166_1") == country).Select(r => Str(r, "rating")).FirstOrDefault(c => c is not null);
}
