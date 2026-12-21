using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Anime;

/// <summary>
/// The Discover list "Aktuelle Season" of anime libraries (D155 (j)): the AniList current season by popularity, each entry
/// matched to TMDB through the Fribb mapping (<see cref="AnimeMappingStore"/>), else by a TMDB search for its English or
/// romaji title with the exact start year (format <c>MOVIE</c> as a movie; <c>TV</c>, <c>TV_SHORT</c> and <c>ONA</c> as a
/// show; other formats only through the mapping). Unmatched entries are dropped, duplicates merged by (kind, TMDB id) in
/// AniList order. One result per season and language for <see cref="CacheFor"/>; a failure is not cached.
/// </summary>
public sealed class AnimeSeasonService(AniListClient anilist, AnimeMappingStore mapping, TimeProvider time)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);

    private const int Parallel = 4;

    private sealed record CacheKey(AnimeSeason Season, string Language);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<CacheKey, (IReadOnlyList<TmdbDiscoverItem> Items, DateTimeOffset ExpiresAt)> _cache = [];

    /// <summary>The titles of <paramref name="kind"/> of the current season in AniList order.</summary>
    /// <exception cref="AniListUnavailableException">AniList refused or is unreachable.</exception>
    /// <exception cref="TmdbUnavailableException">TMDB is unreachable.</exception>
    public async Task<IReadOnlyList<TmdbDiscoverItem>> CurrentAsync(TmdbClient client, DiscoverKind kind, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        var now = time.GetUtcNow();
        var key = new CacheKey(AnimeSeasons.Current(DateOnly.FromDateTime(now.UtcDateTime)), language);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_cache.TryGetValue(key, out var cached) || cached.ExpiresAt <= now)
            {
                var entries = await anilist.SeasonAsync(key.Season, cancellationToken).ConfigureAwait(false);
                var map = await mapping.MapAsync(cancellationToken).ConfigureAwait(false);
                var items = await ResolveAsync(client, entries, map, language, cancellationToken).ConfigureAwait(false);
                foreach (var stale in _cache.Where(c => c.Value.ExpiresAt <= now).Select(c => c.Key).ToList())
                    _cache.Remove(stale);
                cached = (items, now + CacheFor);
                _cache[key] = cached;
            }
            return [.. cached.Items.Where(i => i.Kind == kind)];
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static async Task<IReadOnlyList<TmdbDiscoverItem>> ResolveAsync(
        TmdbClient client, IReadOnlyList<AniListEntry> entries, IReadOnlyDictionary<int, AnimeTmdbId> map, string language, CancellationToken cancellationToken)
    {
        var resolved = new TmdbDiscoverItem?[entries.Count];
        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, entries.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = cancellationToken },
            async (index, ct) => resolved[index] = await ResolveAsync(client, entries[index], map, language, ct).ConfigureAwait(false)).ConfigureAwait(false);
        var seen = new HashSet<(DiscoverKind, string)>();
        return [.. resolved.OfType<TmdbDiscoverItem>().Where(i => seen.Add((i.Kind, i.TmdbId)))];
    }

    private static async Task<TmdbDiscoverItem?> ResolveAsync(
        TmdbClient client, AniListEntry entry, IReadOnlyDictionary<int, AnimeTmdbId> map, string language, CancellationToken cancellationToken)
    {
        if (map.TryGetValue(entry.Id, out var mapped))
        {
            var kind = mapped.Kind ?? KindOf(entry.Format) ?? DiscoverKind.Show;
            return await client.GetDiscoverItemAsync(kind, mapped.TmdbId, language, cancellationToken).ConfigureAwait(false);
        }
        if (KindOf(entry.Format) is not { } searchKind || entry.Year is not { } year)
            return null;
        foreach (var title in new[] { entry.English, entry.Romaji }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (await client.SearchExactAsync(searchKind, title, year, language, cancellationToken).ConfigureAwait(false) is { } hit)
                return hit;
        }
        return null;
    }

    internal static DiscoverKind? KindOf(string? format) => format switch
    {
        "MOVIE" => DiscoverKind.Movie,
        "TV" or "TV_SHORT" or "ONA" => DiscoverKind.Show,
        _ => null,
    };
}
