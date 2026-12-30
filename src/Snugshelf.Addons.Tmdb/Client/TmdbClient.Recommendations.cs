using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Tmdb;

internal sealed partial class TmdbClient
{
    /// <summary>
    /// The TMDB ids of the first page of <c>/movie/{id}/recommendations</c> or <c>/tv/{id}/recommendations</c> in TMDB order:
    /// without adult titles and entries of another media type, each id once. <c>null</c> on 404.
    /// </summary>
    public async Task<IReadOnlyList<string>?> GetRecommendationsAsync(string contentKind, string tmdbId, string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        ArgumentNullException.ThrowIfNull(language);
        var media = MediaOf(contentKind);
        var json = await GetAsync($"{media}/{Uri.EscapeDataString(tmdbId)}/recommendations?language={language}&page=1", cancellationToken).ConfigureAwait(false);
        return json is null ? null : ParseRecommendations(json, media);
    }

    internal static List<string> ParseRecommendations(JsonObject json, string media) =>
        [.. Objects(json, "results")
            .Where(r => Str(r, "media_type") is null || Str(r, "media_type") == media)
            .Where(r => !IsTrue(r["adult"]))
            .Select(r => NumericId(r))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)];
}
