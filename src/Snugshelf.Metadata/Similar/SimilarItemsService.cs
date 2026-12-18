using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Similar;

/// <summary>
/// <c>GET /items/{id}/similar</c> (decision 2026-12-16): the TMDB recommendations of a movie or show mapped through the
/// <c>tmdb</c> external ids to visible, not removed library items of the same kind, without the item and its own TMDB id, one
/// item per TMDB id (the oldest), in TMDB order, at most <see cref="MaxItems"/>. The TMDB answer is cached per kind, TMDB id
/// and server language for <see cref="DiscoverService.CacheFor"/>; the mapping runs per viewer.
/// </summary>
public sealed class SimilarItemsService(
    IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, ITmdbClientProvider tmdb, IItemKinds kinds, TimeProvider time)
{
    public const int MaxItems = 20;

    private const int MaxCached = 1000;

    private sealed record Key(DiscoverKind Kind, string TmdbId, string Language);

    private readonly ConcurrentDictionary<Key, (IReadOnlyList<string> TmdbIds, DateTimeOffset ExpiresAt)> _recommendations = new();

    /// <summary>
    /// 404 <c>item.not_found</c> for an unknown or invisible item; empty for seasons, episodes, clips and items without a TMDB
    /// id; 503 <c>metadata.provider_unavailable</c> without a TMDB client or when TMDB fails.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<ItemCard>>> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        DiscoverKind titleKind;
        string tmdbId;
        string language;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == id)
                .Select(i => new { i.Kind, TmdbId = db.ExternalIds.Where(e => e.ItemId == i.Id && e.Provider == "tmdb").Select(e => e.Value).FirstOrDefault() })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (item is null)
                return ItemResult<IReadOnlyList<ItemCard>>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
            if (kinds.DiscoverKindOf(item.Kind) is not { } found || !DiscoverService.IsTmdbNumber(item.TmdbId))
                return Empty();
            titleKind = found;
            tmdbId = item.TmdbId!.Trim();
            language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        }

        if (tmdb.Client is not { } client)
            return Unavailable();
        var key = new Key(titleKind, tmdbId, language);
        var now = time.GetUtcNow();
        IReadOnlyList<string> recommended;
        if (_recommendations.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            recommended = cached.TmdbIds;
        }
        else
        {
            try
            {
                recommended = await client.GetRecommendationsAsync(key.Kind, tmdbId, language, cancellationToken).ConfigureAwait(false) ?? [];
            }
            catch (TmdbUnavailableException)
            {
                return Unavailable();
            }
            if (_recommendations.Count >= MaxCached)
                _recommendations.Clear();
            _recommendations[key] = (recommended, now + DiscoverService.CacheFor);
        }

        var wanted = recommended.Where(r => r != tmdbId).ToList();
        if (wanted.Count == 0)
            return Empty();
        var ids = await ItemIdsAsync(viewer, titleKind, id, wanted, cancellationToken).ConfigureAwait(false);
        return new ItemResult<IReadOnlyList<ItemCard>>(await items.CardsAsync(viewer, ids, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    /// <summary>
    /// The visible titles of the content kind of <paramref name="kind"/> for <paramref name="tmdbIds"/>, in that order, the oldest
    /// per TMDB id, at most <see cref="MaxItems"/>.
    /// </summary>
    private async Task<List<Guid>> ItemIdsAsync(ItemViewer viewer, DiscoverKind kind, Guid self, List<string> tmdbIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var titleKinds = kinds.TitlesOf(kind);
        var rows = await (from e in db.ExternalIds
                          where e.Provider == "tmdb" && tmdbIds.Contains(e.Value)
                          join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                          where i.RemovedAt == null && titleKinds.Contains(i.Kind) && i.Id != self
                          select new { e.Value, i.Id, i.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byTmdbId = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
            byTmdbId.TryAdd(row.Value, row.Id);
        return [.. tmdbIds.Where(byTmdbId.ContainsKey).Select(t => byTmdbId[t]).Take(MaxItems)];
    }

    private static ItemResult<IReadOnlyList<ItemCard>> Empty() => new([], StatusCodes.Status200OK);

    private static ItemResult<IReadOnlyList<ItemCard>> Unavailable() => ItemResult<IReadOnlyList<ItemCard>>.Fail(
        StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB is not configured or not reachable.");
}
