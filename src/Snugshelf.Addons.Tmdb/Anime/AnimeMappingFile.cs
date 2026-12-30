using System.Globalization;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The TMDB title of an AniList id; <see cref="ContentKind"/> is one of <see cref="CatalogueContentKinds"/>, <c>null</c> when the
/// mapping gave only a number.
/// </summary>
internal sealed record AnimeTmdbId(string? ContentKind, string TmdbId);

/// <summary>
/// The Fribb/anime-lists mapping <c>anime-list-full.json</c> (D155 (j)): <c>themoviedb_id</c> is <c>{ "tv": n }</c> or
/// <c>{ "movie": [n, ...] }</c> (first id); a plain number is kept without a kind. The first entry of an AniList id counts.
/// </summary>
internal static class AnimeMappingFile
{
    /// <summary>Reads entry by entry, so only the pairs stay in memory.</summary>
    /// <exception cref="JsonException">The content is no complete JSON array.</exception>
    public static async Task<IReadOnlyDictionary<int, AnimeTmdbId>> ParseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var map = new Dictionary<int, AnimeTmdbId>();
        await foreach (var entry in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("anilist_id", out var anilist) || anilist.ValueKind != JsonValueKind.Number || !anilist.TryGetInt32(out var anilistId)
                || !entry.TryGetProperty("themoviedb_id", out var tmdb) || TmdbOf(tmdb) is not { } id)
                continue;
            map.TryAdd(anilistId, id);
        }
        return map;
    }

    private static AnimeTmdbId? TmdbOf(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return Positive(value) is { } plain ? new AnimeTmdbId(null, plain) : null;
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        if (value.TryGetProperty("tv", out var tv) && Positive(tv) is { } show)
            return new AnimeTmdbId(CatalogueContentKinds.Series, show);
        if (value.TryGetProperty("movie", out var movie))
        {
            var first = movie.ValueKind == JsonValueKind.Array ? movie.EnumerateArray().Select(Positive).FirstOrDefault(m => m is not null) : Positive(movie);
            if (first is not null)
                return new AnimeTmdbId(CatalogueContentKinds.Movie, first);
        }
        return null;
    }

    private static string? Positive(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture)
            : null;
}
