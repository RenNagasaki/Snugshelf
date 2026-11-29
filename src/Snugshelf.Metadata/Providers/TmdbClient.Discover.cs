using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata.Providers;

/// <summary>Angaben einer Person von TMDB (D127). <see cref="Biography"/> in der Zielsprache, sonst Englisch.</summary>
public sealed record TmdbPerson(string? Biography, DateOnly? BirthDate, DateOnly? DeathDate, string? BirthPlace, string? KnownFor);

/// <summary>Ein Titel einer Discover-Liste (D127). <see cref="Rating"/> wie <c>Item.Rating</c> (0 bis 100).</summary>
public sealed record TmdbDiscoverItem(DiscoverKind Kind, string TmdbId, string Title, int? Year, string? Overview, string? PosterPath, int? Rating);

public sealed record TmdbDiscoverPage(IReadOnlyList<TmdbDiscoverItem> Items, int Page, int TotalPages);

/// <summary>Bereiche von Discover (D127).</summary>
public enum DiscoverCategory
{
    Movies,
    Shows,
    Anime,
}

/// <summary>Listen je Bereich (D127). <see cref="Upcoming"/> und <see cref="NowPlaying"/> heißen bei Serien „läuft bald“ bzw. „läuft gerade“.</summary>
public enum DiscoverList
{
    Trending,
    Popular,
    NowPlaying,
    Upcoming,
    TopRated,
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
        DiscoverCategory category, DiscoverList list, DiscoverKind animeKind, int page, string language, string region, CancellationToken cancellationToken)
    {
        var kind = category switch
        {
            DiscoverCategory.Movies => DiscoverKind.Movie,
            DiscoverCategory.Shows => DiscoverKind.Show,
            _ => animeKind,
        };
        var path = DiscoverPath(category, list, kind, region, DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime));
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

    internal static string? DiscoverPath(DiscoverCategory category, DiscoverList list, DiscoverKind kind, string region, DateOnly today)
    {
        var day = Day(today);
        var media = kind == DiscoverKind.Show ? "tv" : "movie";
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
        var regionPart = $"region={Uri.EscapeDataString(region)}";
        return (kind, list) switch
        {
            (_, DiscoverList.Trending) => $"trending/{media}/week",
            (_, DiscoverList.Popular) => $"{media}/popular",
            (_, DiscoverList.TopRated) => $"{media}/top_rated",
            // movie/now_playing filtert nur auf den Kinostart in der Region und nimmt so Wiederaufführungen alter Filme mit.
            // Die Grenze auf die Erstaufführung lässt Festival-Premieren mit späterem Kinostart drin.
            (DiscoverKind.Movie, DiscoverList.NowPlaying) =>
                $"discover/movie?sort_by=popularity.desc&release_date.gte={Day(today.AddDays(-60))}&release_date.lte={day}"
                + $"&primary_release_date.gte={Day(today.AddYears(-1))}&with_release_type=2%7C3&{regionPart}",
            // movie/upcoming listet auch Wiederaufführungen alter Filme, deshalb nur Erstaufführungen mit Kinostart in der Region.
            (DiscoverKind.Movie, DiscoverList.Upcoming) =>
                $"discover/movie?sort_by=popularity.desc&primary_release_date.gte={day}&with_release_type=2%7C3&{regionPart}",
            (DiscoverKind.Show, DiscoverList.NowPlaying) => "tv/on_the_air",
            (DiscoverKind.Show, DiscoverList.Upcoming) => $"discover/tv?sort_by=popularity.desc&first_air_date.gte={day}",
            _ => null,
        };
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
