using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>Angaben einer Person von TMDB (D127). <see cref="Biography"/> in der Zielsprache, sonst Englisch.</summary>
public sealed record TmdbPerson(string? Biography, DateOnly? BirthDate, DateOnly? DeathDate, string? BirthPlace, string? KnownFor);

/// <summary>Ein Titel einer Discover-Liste (D127). <see cref="Rating"/> wie <c>Item.Rating</c> (0 bis 100).</summary>
public sealed record TmdbDiscoverItem(DiscoverKind Kind, string TmdbId, string Title, int? Year, string? Overview, string? PosterPath, int? Rating);

public sealed record TmdbDiscoverPage(IReadOnlyList<TmdbDiscoverItem> Items, int Page, int TotalPages);

/// <summary>A season of a TMDB show as the request dialog lists it (D146).</summary>
public sealed record TmdbSeason(int Number, string? Name, int EpisodeCount, DateOnly? AirDate);

/// <summary>
/// A TMDB title for requests (D146): <see cref="TvdbId"/> from <c>external_ids</c> (shows), <see cref="IsAnime"/> by the
/// Discover anime rule (genre 16 with Japanese original language), seasons ascending (shows).
/// </summary>
public sealed record TmdbTitle(
    DiscoverKind Kind, string TmdbId, string Title, int? Year, string? Overview, string? PosterPath, string? TvdbId, bool IsAnime,
    IReadOnlyList<TmdbSeason> Seasons);

/// <summary>Bereiche von Discover (D127).</summary>
public enum DiscoverCategory
{
    Movies,
    Shows,
    Anime,
}

/// <summary>
/// Listen je Bereich (D127). <see cref="Upcoming"/> und <see cref="NowPlaying"/> heißen bei Serien „läuft bald“ bzw. „läuft
/// gerade“ (shows: <c>tv/on_the_air</c> like <see cref="OnTheAir"/>). Library Stoebern tab (D155): <see cref="OnTheAir"/>
/// and <see cref="AiringToday"/> for shows and anime shows, <see cref="CurrentSeason"/> only for anime (AniList, not TMDB).
/// </summary>
public enum DiscoverList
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

public sealed partial class TmdbClient
{
    /// <summary>TMDB begrenzt <c>page</c> auf 500.</summary>
    public const int MaxDiscoverPage = 500;

    /// <summary>Animation (TMDB-Genre 16) mit japanischer Originalsprache, die übliche Abgrenzung von Anime.</summary>
    private const string AnimeFilter = "with_genres=16&with_original_language=ja";

    /// <summary><c>/person/{id}</c>, <c>null</c> bei 404. Ohne Biografie in der Zielsprache ein zweiter Abruf in Englisch.</summary>
    public async Task<TmdbPerson?> GetPersonAsync(string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var json = await GetAsync($"person/{Uri.EscapeDataString(tmdbId)}?language={language}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var biography = Str(json, "biography");
        if (biography is null && !MetadataLanguages.IsEnglish(language))
        {
            var english = await GetAsync($"person/{Uri.EscapeDataString(tmdbId)}?language={MetadataLanguages.Default}", cancellationToken).ConfigureAwait(false);
            biography = Str(english, "biography");
        }
        return new TmdbPerson(biography, DateOf(Str(json, "birthday")), DateOf(Str(json, "deathday")), Str(json, "place_of_birth"), Str(json, "known_for_department"));
    }

    /// <summary>
    /// Eine Seite einer Discover-Liste (D127). Anime über <c>/discover</c> (Serien und Filme getrennt, <paramref name="animeKind"/>),
    /// Filme und Serien über die Listen von TMDB. Titel ohne Übersetzung bleiben wie geliefert (meist Englisch oder Original).
    /// </summary>
    public async Task<TmdbDiscoverPage> DiscoverAsync(
        DiscoverCategory category, DiscoverList list, DiscoverKind animeKind, int page, string language, string region, string timeZone,
        CancellationToken cancellationToken)
    {
        var kind = category switch
        {
            DiscoverCategory.Movies => DiscoverKind.Movie,
            DiscoverCategory.Shows => DiscoverKind.Show,
            _ => animeKind,
        };
        var today = list == DiscoverList.AiringToday ? TodayIn(timeZone, _time.GetUtcNow()) : DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        var path = DiscoverPath(category, list, kind, region, today, timeZone);
        if (path is null)
            return new TmdbDiscoverPage([], 1, 0);
        path += (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + $"language={language}&page={page.ToString(CultureInfo.InvariantCulture)}";
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        var isShow = kind == DiscoverKind.Show;
        var items = new List<TmdbDiscoverItem>();
        foreach (var r in (json?["results"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (r["id"] is not JsonValue id || Str(r, isShow ? "name" : "title") is not { } title)
                continue;
            if (r["adult"] is JsonValue adult && adult.GetValueKind() == System.Text.Json.JsonValueKind.True)
                continue;
            items.Add(new TmdbDiscoverItem(kind, id.ToString(), title, DateYear(Str(r, isShow ? "first_air_date" : "release_date")), Str(r, "overview"),
                Str(r, "poster_path") is { } poster && IsImagePath(poster) ? poster : null, Rating(r)));
        }
        var total = json?["total_pages"] is JsonValue t && t.GetValueKind() == System.Text.Json.JsonValueKind.Number ? t.GetValue<int>() : 0;
        return new TmdbDiscoverPage(items, page, Math.Min(total, MaxDiscoverPage));
    }

    /// <summary>
    /// Titel, Jahr und Poster eines Films oder einer Serie für einen Merklisten-Eintrag, <c>null</c> bei 404. Ohne Übersetzung
    /// der Titel von TMDB.
    /// </summary>
    public async Task<TmdbDiscoverItem?> GetDiscoverItemAsync(DiscoverKind kind, string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var isShow = kind == DiscoverKind.Show;
        var json = await GetAsync($"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}", cancellationToken).ConfigureAwait(false);
        if (json is null || Str(json, isShow ? "name" : "title") is not { } title)
            return null;
        return new TmdbDiscoverItem(kind, tmdbId, title, DateYear(Str(json, isShow ? "first_air_date" : "release_date")), Str(json, "overview"),
            Str(json, "poster_path") is { } poster && IsImagePath(poster) ? poster : null, Rating(json));
    }

    /// <summary>
    /// A movie or show with genres, original language and, for shows, <c>external_ids</c> and the season list. <c>null</c>
    /// on 404. The title stays as TMDB delivers it without a translation.
    /// </summary>
    public async Task<TmdbTitle?> GetTitleAsync(DiscoverKind kind, string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var isShow = kind == DiscoverKind.Show;
        var path = $"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}" + (isShow ? "&append_to_response=external_ids" : "");
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (json is null || Str(json, isShow ? "name" : "title") is not { } title)
            return null;
        var isAnime = Str(json, "original_language") == "ja"
            && (json["genres"] as JsonArray ?? []).OfType<JsonObject>().Any(g => g["id"] is JsonValue id && id.GetValueKind() == System.Text.Json.JsonValueKind.Number && id.GetValue<int>() == AnimationGenre);
        string? tvdbId = null;
        var seasons = new List<TmdbSeason>();
        if (isShow)
        {
            if (json["external_ids"]?["tvdb_id"] is JsonValue tvdb && tvdb.GetValueKind() == System.Text.Json.JsonValueKind.Number && tvdb.GetValue<long>() > 0)
                tvdbId = tvdb.GetValue<long>().ToString(CultureInfo.InvariantCulture);
            foreach (var season in (json["seasons"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (IntOf(season["season_number"]) is not { } number || number < 0)
                    continue;
                seasons.Add(new TmdbSeason(number, Str(season, "name"), Math.Max(0, IntOf(season["episode_count"]) ?? 0), DateOf(Str(season, "air_date"))));
            }
        }
        return new TmdbTitle(kind, tmdbId, title, DateYear(Str(json, isShow ? "first_air_date" : "release_date")), Str(json, "overview"),
            Str(json, "poster_path") is { } poster && IsImagePath(poster) ? poster : null, tvdbId, isAnime,
            [.. seasons.DistinctBy(s => s.Number).OrderBy(s => s.Number)]);
    }

    /// <summary>
    /// Episode numbers of a season whose air date is on or before <paramref name="today"/>, ascending. An episode without an
    /// air date has not aired. <c>null</c> on 404.
    /// </summary>
    public async Task<IReadOnlyList<int>?> GetAiredEpisodesAsync(string tmdbId, int season, DateOnly today, CancellationToken cancellationToken)
    {
        var episodes = await GetEpisodeAirDatesAsync(tmdbId, season, cancellationToken).ConfigureAwait(false);
        return episodes is null ? null : [.. episodes.Where(e => e.AirDate <= today).Select(e => e.Episode).Distinct().Order()];
    }

    /// <summary>The episodes of a season that have an air date, with it; <c>null</c> on 404.</summary>
    public async Task<IReadOnlyList<(int Episode, DateOnly AirDate)>?> GetEpisodeAirDatesAsync(string tmdbId, int season, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        var json = await GetAsync($"tv/{Uri.EscapeDataString(tmdbId)}/season/{season.ToString(CultureInfo.InvariantCulture)}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var episodes = new List<(int, DateOnly)>();
        foreach (var e in (json["episodes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (DateOf(Str(e, "air_date")) is { } aired && IntOf(e["episode_number"]) is { } number)
                episodes.Add((number, aired));
        }
        return episodes;
    }

    /// <summary>
    /// The first TMDB search hit whose title (target language, English or original, normalized) equals
    /// <paramref name="title"/> and whose first air or release year is exactly <paramref name="year"/>, as a Discover
    /// entry; <c>null</c> when none matches (anime season fallback, D155).
    /// </summary>
    public async Task<TmdbDiscoverItem?> SearchExactAsync(DiscoverKind kind, string title, int year, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(title);
        var wanted = Normalize(title);
        if (wanted.Length == 0)
            return null;
        var isShow = kind == DiscoverKind.Show;
        var results = await SearchResultsAsync(isShow, title, year, language, cancellationToken).ConfigureAwait(false);
        var hit = results.FirstOrDefault(r => r.Titles.Any(t => Normalize(t) == wanted)
            && DateYear(Str(r.Result, isShow ? "first_air_date" : "release_date")) == year);
        if (hit is null)
            return null;
        return new TmdbDiscoverItem(kind, hit.Id, hit.Title, year, hit.Overview,
            Str(hit.Result, "poster_path") is { } poster && IsImagePath(poster) ? poster : null, Rating(hit.Result));
    }

    private const int AnimationGenre = 16;

    private static int? IntOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number && value.TryGetValue<int>(out var number) ? number : null;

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
    internal static string? DiscoverPath(DiscoverCategory category, DiscoverList list, DiscoverKind kind, string region, DateOnly today, string timeZone = "UTC")
    {
        var day = Day(today);
        var media = kind == DiscoverKind.Show ? "tv" : "movie";
        if (list is DiscoverList.CurrentSeason)
            return null;
        if (list is DiscoverList.OnTheAir or DiscoverList.AiringToday)
        {
            if (kind != DiscoverKind.Show)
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
            var dateField = kind == DiscoverKind.Show ? "first_air_date" : "primary_release_date";
            return list switch
            {
                DiscoverList.Trending or DiscoverList.Popular => $"discover/{media}?{AnimeFilter}&sort_by=popularity.desc",
                DiscoverList.TopRated => $"discover/{media}?{AnimeFilter}&sort_by=vote_average.desc&vote_count.gte=200",
                DiscoverList.Upcoming => $"discover/{media}?{AnimeFilter}&sort_by=popularity.desc&{dateField}.gte={day}",
                _ => kind == DiscoverKind.Show
                    ? $"discover/tv?{AnimeFilter}&sort_by=popularity.desc&air_date.lte={day}&air_date.gte={Day(today.AddDays(-14))}"
                    : $"discover/movie?{AnimeFilter}&sort_by=popularity.desc&{dateField}.lte={day}&{dateField}.gte={Day(today.AddDays(-60))}",
            };
        }
        var cinemaFirstRun = $"&primary_release_date.gte={Day(today.AddYears(-1))}&with_release_type=2%7C3&region={Uri.EscapeDataString(region)}";
        return (kind, list) switch
        {
            (_, DiscoverList.Trending) => $"trending/{media}/week",
            (_, DiscoverList.Popular) => $"{media}/popular",
            (_, DiscoverList.TopRated) => $"{media}/top_rated",
            // movie/now_playing filtert nur auf den Kinostart in der Region und nimmt so Wiederaufführungen alter Filme mit.
            // Die Grenze auf die Erstaufführung lässt Festival-Premieren mit späterem Kinostart drin.
            (DiscoverKind.Movie, DiscoverList.NowPlaying) =>
                $"discover/movie?sort_by=popularity.desc&release_date.gte={Day(today.AddDays(-60))}&release_date.lte={day}{cinemaFirstRun}",
            // Wie NowPlaying: movie/upcoming listet auch Wiederaufführungen alter Filme.
            (DiscoverKind.Movie, DiscoverList.Upcoming) =>
                $"discover/movie?sort_by=popularity.desc&release_date.gte={day}{cinemaFirstRun}",
            (DiscoverKind.Show, DiscoverList.NowPlaying) => "tv/on_the_air",
            (DiscoverKind.Show, DiscoverList.Upcoming) => $"discover/tv?sort_by=popularity.desc&first_air_date.gte={day}",
            _ => null,
        };
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
