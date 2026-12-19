using System.Collections.Concurrent;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// TMDB title details shared by the Discover detail page and the extras of library items (D149, D155 (3), (11)): kept for
/// <see cref="DiscoverService.CacheFor"/>, at most 300 titles, keyed by kind, TMDB id, text language and the sorted set of
/// video languages, so viewers with the same languages share an entry. The ranking per viewer happens after the cache.
/// </summary>
public interface ITitleDetailsCache
{
    /// <summary><c>null</c> when TMDB does not know the title; <see cref="TmdbUnavailableException"/> when TMDB is down.</summary>
    Task<TmdbTitleDetails?> GetAsync(
        TmdbClient client, DiscoverKind kind, string tmdbId, string language, string ratingCountry, IReadOnlyList<string> videoLanguages,
        CancellationToken cancellationToken);
}

public sealed class TitleDetailsCache(TimeProvider time) : ITitleDetailsCache
{
    private const int MaxCached = 300;

    private sealed record Key(DiscoverKind Kind, string TmdbId, string Language, string RatingCountry, string VideoLanguages);

    private readonly ConcurrentDictionary<Key, (TmdbTitleDetails Details, DateTimeOffset ExpiresAt)> _details = new();

    public async Task<TmdbTitleDetails?> GetAsync(
        TmdbClient client, DiscoverKind kind, string tmdbId, string language, string ratingCountry, IReadOnlyList<string> videoLanguages,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(videoLanguages);
        var set = TmdbClient.VideoLanguageSet(videoLanguages);
        var key = new Key(kind, tmdbId, language, ratingCountry, string.Join(',', set));
        var now = time.GetUtcNow();
        if (_details.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Details;
        var details = await client.GetTitleDetailsAsync(kind, tmdbId, language, ratingCountry, set, cancellationToken).ConfigureAwait(false);
        if (details is not null)
        {
            if (_details.Count >= MaxCached)
                _details.Clear();
            _details[key] = (details, now + DiscoverService.CacheFor);
        }
        return details;
    }
}
