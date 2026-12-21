using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Providers.Tmdb;

public sealed partial class TmdbClient
{
    public const int MaxPersonTitles = 200;

    private const int TalkGenre = 10767;
    private const int NewsGenre = 10763;

    /// <summary>
    /// The movies and shows of a TMDB person (D149) from <c>/person/{id}/combined_credits</c>: cast plus crew in the departments
    /// Directing and Writing, without adult titles and talk or news shows, one entry per kind and id, newest year first (no year
    /// last), then title, at most <see cref="MaxPersonTitles"/>. <c>null</c> on 404.
    /// </summary>
    public async Task<IReadOnlyList<TmdbDiscoverItem>?> GetPersonTitlesAsync(string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        ArgumentNullException.ThrowIfNull(language);
        var json = await GetAsync($"person/{Uri.EscapeDataString(tmdbId)}/combined_credits?language={language}", cancellationToken).ConfigureAwait(false);
        return json is null ? null : ParsePersonTitles(json);
    }

    internal static List<TmdbDiscoverItem> ParsePersonTitles(JsonObject json)
    {
        var crew = (json["crew"] as JsonArray ?? []).OfType<JsonObject>().Where(c => Str(c, "department") is "Directing" or "Writing");
        return [.. (json["cast"] as JsonArray ?? []).OfType<JsonObject>().Concat(crew)
            .Select(PersonTitle)
            .OfType<TmdbDiscoverItem>()
            .DistinctBy(t => (t.Kind, t.TmdbId))
            .OrderBy(t => t.Year is null).ThenByDescending(t => t.Year).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.TmdbId, StringComparer.Ordinal)
            .Take(MaxPersonTitles)];
    }

    private static TmdbDiscoverItem? PersonTitle(JsonObject credit)
    {
        var kind = Str(credit, "media_type") switch
        {
            "movie" => DiscoverKind.Movie,
            "tv" => DiscoverKind.Show,
            _ => (DiscoverKind?)null,
        };
        if (kind is not { } k || PersonId(credit) is not { } id)
            return null;
        if (credit["adult"] is JsonValue adult && adult.GetValueKind() == JsonValueKind.True)
            return null;
        var isShow = k == DiscoverKind.Show;
        if (isShow && (credit["genre_ids"] as JsonArray ?? []).Any(g => IntOf(g) is TalkGenre or NewsGenre))
            return null;
        if (Str(credit, isShow ? "name" : "title") is not { } title)
            return null;
        return new TmdbDiscoverItem(k, id, title, DateYear(Str(credit, isShow ? "first_air_date" : "release_date")), Str(credit, "overview"),
            ImagePath(Str(credit, "poster_path")), Rating(credit));
    }
}
