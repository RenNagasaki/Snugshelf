using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb;

internal sealed partial class TmdbClient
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
        var crew = Objects(json, "crew").Where(c => Str(c, "department") is "Directing" or "Writing");
        return [.. Objects(json, "cast").Concat(crew)
            .Select(PersonTitle)
            .OfType<TmdbDiscoverItem>()
            .DistinctBy(t => (t.ContentKind, t.TmdbId))
            .OrderBy(t => t.Year is null).ThenByDescending(t => t.Year).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.TmdbId, StringComparer.Ordinal)
            .Take(MaxPersonTitles)];
    }

    private static TmdbDiscoverItem? PersonTitle(JsonObject credit)
    {
        var contentKind = Str(credit, "media_type") switch
        {
            "movie" => CatalogueContentKinds.Movie,
            "tv" => CatalogueContentKinds.Series,
            _ => null,
        };
        if (contentKind is null || NumericId(credit) is not { } id || IsTrue(credit["adult"]))
            return null;
        if (IsShow(contentKind) && Array(credit, "genre_ids").Any(g => IntOf(g) is TalkGenre or NewsGenre))
            return null;
        return DiscoverItem(contentKind, id, credit);
    }
}
