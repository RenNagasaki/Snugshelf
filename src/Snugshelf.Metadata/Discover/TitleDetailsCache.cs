using System.Collections.Concurrent;
using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Catalogue title details shared by the Discover detail page and the extras of library items (D149, D155 (3), (11)): kept
/// for <see cref="DiscoverService.CacheFor"/>, at most 300 titles, keyed by provider, content kind, key, text language,
/// rating country and the sorted set of video languages, so viewers with the same languages share an entry. The ranking
/// per viewer happens after the cache.
/// </summary>
public interface ITitleDetailsCache
{
    /// <summary><c>null</c> when the provider does not know the title; its <c>ProviderUnavailableException</c> passes through.</summary>
    Task<CatalogueTitleDetails?> GetAsync(string providerId, ICatalogueProvider provider, CatalogueDetailsQuery query, CancellationToken cancellationToken);
}

public sealed class TitleDetailsCache(TimeProvider time) : ITitleDetailsCache
{
    private const int MaxCached = 300;

    private sealed record Key(string Provider, string ContentKind, string TitleKey, string Language, string RatingCountry, string VideoLanguages);

    private readonly ConcurrentDictionary<Key, (CatalogueTitleDetails Details, DateTimeOffset ExpiresAt)> _details = new();

    public async Task<CatalogueTitleDetails?> GetAsync(string providerId, ICatalogueProvider provider, CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<string> set = [.. query.VideoLanguages.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var key = new Key(providerId, query.ContentKind, query.Key, query.Language, query.RatingCountry, string.Join(',', set));
        var now = time.GetUtcNow();
        if (_details.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Details;
        var details = await provider.GetTitleDetailsAsync(query with { VideoLanguages = set }, cancellationToken).ConfigureAwait(false);
        if (details is not null)
        {
            if (_details.Count >= MaxCached)
                _details.Clear();
            _details[key] = (details, now + DiscoverService.CacheFor);
        }
        return details;
    }
}
