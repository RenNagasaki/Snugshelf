using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb;

/// <summary>A person of TMDB (D127). <see cref="Biography"/> in the target language, else English.</summary>
internal sealed record TmdbPerson(string? Biography, DateOnly? BirthDate, DateOnly? DeathDate, string? BirthPlace, string? KnownFor);

/// <summary>
/// A title of a TMDB list (D127). <see cref="ContentKind"/> is one of <see cref="CatalogueContentKinds"/>,
/// <see cref="Rating"/> 0 to 100, <see cref="PosterPath"/> a checked TMDB path (<c>/abc.jpg</c>).
/// </summary>
internal sealed record TmdbDiscoverItem(string ContentKind, string TmdbId, string Title, int? Year, string? Overview, string? PosterPath, int? Rating);

internal sealed record TmdbDiscoverPage(IReadOnlyList<TmdbDiscoverItem> Items, int Page, int TotalPages);

/// <summary>A season of a TMDB show as the request dialog lists it (D146).</summary>
internal sealed record TmdbSeason(int Number, string? Name, int EpisodeCount, DateOnly? AirDate);

/// <summary>
/// A TMDB title for requests (D146): <see cref="TvdbId"/> from <c>external_ids</c> (shows), <see cref="IsAnime"/> by the
/// anime rule of the lists (genre 16 with Japanese original language), seasons ascending (shows).
/// </summary>
internal sealed record TmdbTitle(
    string ContentKind, string TmdbId, string Title, int? Year, string? Overview, string? PosterPath, string? TvdbId, bool IsAnime,
    IReadOnlyList<TmdbSeason> Seasons);

/// <summary>Areas of the lists (D127).</summary>
internal enum DiscoverCategory
{
    Movies,
    Shows,
    Anime,
}

/// <summary>
/// Lists per area (D127). <see cref="NowPlaying"/> of shows asks <c>tv/on_the_air</c> like <see cref="OnTheAir"/>. For the library
/// (D155): <see cref="OnTheAir"/> and <see cref="AiringToday"/> for shows and anime shows, <see cref="CurrentSeason"/> only for
/// anime (AniList, not TMDB).
/// </summary>
internal enum DiscoverList
{
    Trending,
    Popular,
    NowPlaying,
    Upcoming,
    TopRated,
    OnTheAir,
    AiringToday,
    CurrentSeason,
}

internal sealed partial class TmdbClient
{
    /// <summary>TMDB limits <c>page</c> to 500.</summary>
    public const int MaxDiscoverPage = 500;

    private const int AnimationGenre = 16;

    /// <summary>Animation with Japanese original language, the usual definition of anime.</summary>
    private const string AnimeFilter = "with_genres=16&with_original_language=ja";

    private static bool IsShow(string contentKind) => contentKind == CatalogueContentKinds.Series;

    private static string MediaOf(string contentKind) => IsShow(contentKind) ? "tv" : "movie";

    /// <summary><c>/person/{id}</c>, <c>null</c> on 404. Without a biography in the target language a second call asks for the English one.</summary>
    public async Task<TmdbPerson?> GetPersonAsync(string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var json = await GetAsync($"person/{Uri.EscapeDataString(tmdbId)}?language={language}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var biography = Str(json, "biography");
        if (biography is null && !TmdbLanguages.IsEnglish(language))
        {
            var english = await GetAsync($"person/{Uri.EscapeDataString(tmdbId)}?language={TmdbLanguages.English}", cancellationToken).ConfigureAwait(false);
            biography = Str(english, "biography");
        }
        return new TmdbPerson(biography, DateOf(Str(json, "birthday")), DateOf(Str(json, "deathday")), Str(json, "place_of_birth"), Str(json, "known_for_department"));
    }

    /// <summary>
    /// A page of a list (D127). Movies and shows come from the lists of TMDB, anime from <c>/discover</c>, there shows and movies
    /// apart by <paramref name="animeKind"/>. Titles without a translation stay as delivered. Empty for a list the kind has not.
    /// </summary>
    public async Task<TmdbDiscoverPage> DiscoverAsync(
        DiscoverCategory category, DiscoverList list, string animeKind, int page, string language, string region, string timeZone,
        CancellationToken cancellationToken)
    {
        var contentKind = category switch
        {
            DiscoverCategory.Movies => CatalogueContentKinds.Movie,
            DiscoverCategory.Shows => CatalogueContentKinds.Series,
            _ => animeKind,
        };
        var today = list == DiscoverList.AiringToday ? TodayIn(timeZone, _time.GetUtcNow()) : DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        var path = DiscoverPath(category, list, contentKind, region, today, timeZone);
        if (path is null)
            return new TmdbDiscoverPage([], 1, 0);
        path += (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + $"language={language}&page={page.ToString(CultureInfo.InvariantCulture)}";
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        var items = Objects(json, "results")
            .Select(r => IdOf(r) is { } id && !IsTrue(r["adult"]) ? DiscoverItem(contentKind, id, r) : null)
            .OfType<TmdbDiscoverItem>().ToList();
        return new TmdbDiscoverPage(items, page, Math.Min(IntOf(json?["total_pages"]) ?? 0, MaxDiscoverPage));
    }

    private static TmdbDiscoverItem? DiscoverItem(string contentKind, string id, JsonObject json) =>
        Str(json, IsShow(contentKind) ? "name" : "title") is { } title
            ? new TmdbDiscoverItem(contentKind, id, title, YearOf(contentKind, json), Str(json, "overview"), ImagePath(json, "poster_path"), Rating(json))
            : null;

    private static int? YearOf(string contentKind, JsonObject json) => DateYear(Str(json, IsShow(contentKind) ? "first_air_date" : "release_date"));

    /// <summary>Title, year and poster of one movie or show, <c>null</c> on 404. Without a translation the title of TMDB.</summary>
    public async Task<TmdbDiscoverItem?> GetDiscoverItemAsync(string contentKind, string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var json = await GetAsync($"{MediaOf(contentKind)}/{Uri.EscapeDataString(tmdbId)}?language={language}", cancellationToken).ConfigureAwait(false);
        return json is null ? null : DiscoverItem(contentKind, tmdbId, json);
    }

    /// <summary>
    /// A movie or show with genres, original language and, for shows, <c>external_ids</c> and the season list. <c>null</c>
    /// on 404. The title stays as TMDB delivers it without a translation.
    /// </summary>
    public async Task<TmdbTitle?> GetTitleAsync(string contentKind, string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var isShow = IsShow(contentKind);
        var path = $"{MediaOf(contentKind)}/{Uri.EscapeDataString(tmdbId)}?language={language}" + (isShow ? "&append_to_response=external_ids" : "");
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (json is null || Str(json, isShow ? "name" : "title") is not { } title)
            return null;
        var isAnime = Str(json, "original_language") == "ja" && Objects(json, "genres").Any(g => IntOf(g["id"]) == AnimationGenre);
        string? tvdbId = null;
        var seasons = new List<TmdbSeason>();
        if (isShow)
        {
            tvdbId = Child(json, "external_ids") is { } external ? NumericId(external, "tvdb_id") : null;
            foreach (var season in Objects(json, "seasons"))
            {
                if (IntOf(season["season_number"]) is not { } number || number < 0)
                    continue;
                seasons.Add(new TmdbSeason(number, Str(season, "name"), Math.Max(0, IntOf(season["episode_count"]) ?? 0), DateOf(Str(season, "air_date"))));
            }
        }
        return new TmdbTitle(contentKind, tmdbId, title, YearOf(contentKind, json), Str(json, "overview"), ImagePath(json, "poster_path"), tvdbId, isAnime,
            [.. seasons.DistinctBy(s => s.Number).OrderBy(s => s.Number)]);
    }

    /// <summary>The episodes of a season that have an air date, with it; <c>null</c> on 404.</summary>
    public async Task<IReadOnlyList<(int Episode, DateOnly AirDate)>?> GetEpisodeAirDatesAsync(string tmdbId, int season, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var json = await GetAsync($"tv/{Uri.EscapeDataString(tmdbId)}/season/{season.ToString(CultureInfo.InvariantCulture)}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var episodes = new List<(int, DateOnly)>();
        foreach (var e in Objects(json, "episodes"))
        {
            if (DateOf(Str(e, "air_date")) is { } aired && IntOf(e["episode_number"]) is { } number)
                episodes.Add((number, aired));
        }
        return episodes;
    }

    /// <summary>
    /// The first TMDB search hit whose title (target language, English or original, normalized) equals
    /// <paramref name="title"/> and whose first air or release year is exactly <paramref name="year"/>, as a list
    /// entry; <c>null</c> when none matches (anime season fallback, D155).
    /// </summary>
    public async Task<TmdbDiscoverItem?> SearchExactAsync(string contentKind, string title, int year, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(title);
        var wanted = Normalize(title);
        if (wanted.Length == 0)
            return null;
        var results = await SearchResultsAsync(IsShow(contentKind), title, year, language, cancellationToken).ConfigureAwait(false);
        return results.FirstOrDefault(r => r.Titles.Any(t => Normalize(t) == wanted) && YearOf(contentKind, r.Result) == year) is { } hit
            ? new TmdbDiscoverItem(contentKind, hit.Id, hit.Title, year, hit.Overview, ImagePath(hit.Result, "poster_path"), Rating(hit.Result))
            : null;
    }

    /// <summary>The calendar day at <paramref name="now"/> in the IANA zone <paramref name="timeZone"/> (UTC when unknown).</summary>
    public static DateOnly TodayIn(string timeZone, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }

    /// <summary>
    /// The TMDB path of a list; <c>null</c> when the list does not exist for the kind (on-the-air and airing-today for
    /// movies, the current season everywhere: it comes from AniList). <paramref name="timeZone"/> (IANA) decides what
    /// "today" means for <c>tv/airing_today</c>; for anime <paramref name="today"/> must already be that zone's day.
    /// </summary>
    internal static string? DiscoverPath(DiscoverCategory category, DiscoverList list, string contentKind, string region, DateOnly today, string timeZone = "UTC")
    {
        var day = Day(today);
        var isShow = IsShow(contentKind);
        var media = MediaOf(contentKind);
        if (list is DiscoverList.CurrentSeason)
            return null;
        if (list is DiscoverList.OnTheAir or DiscoverList.AiringToday)
        {
            if (!isShow)
                return null;
            // TMDB has no anime filter on its tv lists, so the anime lists rebuild them on discover/tv: on_the_air means
            // an episode within the next 7 days, airing_today an episode on the zone's day.
            if (category == DiscoverCategory.Anime)
                return list == DiscoverList.OnTheAir
                    ? $"discover/tv?{AnimeFilter}&sort_by=popularity.desc&air_date.gte={day}&air_date.lte={Day(today.AddDays(7))}"
                    : $"discover/tv?{AnimeFilter}&sort_by=popularity.desc&air_date.gte={day}&air_date.lte={day}&timezone={Uri.EscapeDataString(timeZone)}";
            return list == DiscoverList.OnTheAir ? "tv/on_the_air" : $"tv/airing_today?timezone={Uri.EscapeDataString(timeZone)}";
        }
        if (category == DiscoverCategory.Anime)
        {
            var dateField = isShow ? "first_air_date" : "primary_release_date";
            return list switch
            {
                DiscoverList.Trending or DiscoverList.Popular => $"discover/{media}?{AnimeFilter}&sort_by=popularity.desc",
                DiscoverList.TopRated => $"discover/{media}?{AnimeFilter}&sort_by=vote_average.desc&vote_count.gte=200",
                DiscoverList.Upcoming => $"discover/{media}?{AnimeFilter}&sort_by=popularity.desc&{dateField}.gte={day}",
                _ => isShow
                    ? $"discover/tv?{AnimeFilter}&sort_by=popularity.desc&air_date.lte={day}&air_date.gte={Day(today.AddDays(-14))}"
                    : $"discover/movie?{AnimeFilter}&sort_by=popularity.desc&{dateField}.lte={day}&{dateField}.gte={Day(today.AddDays(-60))}",
            };
        }
        var cinemaFirstRun = $"&primary_release_date.gte={Day(today.AddYears(-1))}&with_release_type=2%7C3&region={Uri.EscapeDataString(region)}";
        return (isShow, list) switch
        {
            (_, DiscoverList.Trending) => $"trending/{media}/week",
            (_, DiscoverList.Popular) => $"{media}/popular",
            (_, DiscoverList.TopRated) => $"{media}/top_rated",
            // movie/now_playing and movie/upcoming filter only by the regional cinema start and so list re-releases of old movies.
            // The limit on the first release keeps festival premieres with a later cinema start.
            (false, DiscoverList.NowPlaying) =>
                $"discover/movie?sort_by=popularity.desc&release_date.gte={Day(today.AddDays(-60))}&release_date.lte={day}{cinemaFirstRun}",
            (false, DiscoverList.Upcoming) =>
                $"discover/movie?sort_by=popularity.desc&release_date.gte={day}{cinemaFirstRun}",
            (true, DiscoverList.NowPlaying) => "tv/on_the_air",
            (true, DiscoverList.Upcoming) => $"discover/tv?sort_by=popularity.desc&first_air_date.gte={day}",
            _ => null,
        };
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
