using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Catalogue;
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

namespace Snugshelf.Metadata.Similar;

/// <summary>
/// <c>GET /items/{id}/similar</c> (decision 2026-12-16, D169): the similar titles the catalogue provider of the item's
/// catalogue id (<see cref="Snugshelf.Core.Catalogue.Providers.ICatalogueProviderRegistry.CatalogueIdOf"/>) answers, mapped
/// through the external ids of that provider to visible, not removed library items of the same kind, without the item and its
/// own key, one item per key (the oldest), in the provider's order, at most <see cref="MaxItems"/>. The provider answer is
/// cached per provider, kind, key and server language for <see cref="DiscoverService.CacheFor"/>, and requests for the same
/// title share a running provider call (<see cref="SharedProviderCalls"/>); the mapping runs per viewer.
/// </summary>
public sealed class SimilarItemsService(
    IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, CatalogueAccess catalogue, IItemKinds kinds, TimeProvider time,
    SharedProviderCalls calls)
{
    public const int MaxItems = 20;

    private const int MaxCached = 1000;

    private sealed record Key(DiscoverKind Kind, CatalogueId Id, string Language);

    private readonly ConcurrentDictionary<Key, (IReadOnlyList<string> Keys, DateTimeOffset ExpiresAt)> _similar = new();

    /// <summary>
    /// 404 <c>item.not_found</c> for an unknown or invisible item; 409 <c>feature.unavailable</c> without any active catalogue
    /// provider; empty for seasons, episodes, clips, items without a catalogue id or whose provider is not active; 503
    /// <c>metadata.provider_unavailable</c> when the provider fails.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<ItemCard>>> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        DiscoverKind titleKind;
        CatalogueId? catalogueId;
        string language;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == id).Select(i => new { i.Kind }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (item is null)
                return ItemResult<IReadOnlyList<ItemCard>>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
            var externalIds = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == id).OrderBy(e => e.Provider).Select(e => new { e.Provider, e.Value })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (await catalogue.FeatureAsync(cancellationToken).ConfigureAwait(false) is { } off)
                return ItemResult<IReadOnlyList<ItemCard>>.Fail(off.Status, off.Code, off.Message, off.Text);
            if (kinds.DiscoverKindOf(item.Kind) is not { } found)
                return Empty();
            titleKind = found;
            catalogueId = catalogue.Registry.CatalogueIdOf(externalIds.Select(e => KeyValuePair.Create(e.Provider, e.Value.Trim())));
            language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        }
        if (catalogueId is not { } titleId)
            return Empty();
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (catalogue.ActiveProvider(snapshot, titleId.Provider) is not { } provider)
            return Empty();

        var key = new Key(titleKind, titleId, language);
        IReadOnlyList<string> similar;
        try
        {
            similar = Cached(key) ?? await calls.RunAsync(key, token => LoadAsync(key, provider, token), cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException)
        {
            return ItemResult<IReadOnlyList<ItemCard>>.Fail(CatalogueAccess.Unavailable.Status, CatalogueAccess.Unavailable.Code, CatalogueAccess.Unavailable.Message,
                CatalogueAccess.Unavailable.Text);
        }

        var wanted = similar.Where(r => r != titleId.Key).ToList();
        if (wanted.Count == 0)
            return Empty();
        var ids = await ItemIdsAsync(viewer, titleKind, id, titleId.Provider, wanted, cancellationToken).ConfigureAwait(false);
        return new ItemResult<IReadOnlyList<ItemCard>>(await items.CardsAsync(viewer, ids, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    private IReadOnlyList<string>? Cached(Key key) =>
        _similar.TryGetValue(key, out var cached) && cached.ExpiresAt > time.GetUtcNow() ? cached.Keys : null;

    private async Task<IReadOnlyList<string>> LoadAsync(Key key, ICatalogueProvider provider, CancellationToken cancellationToken)
    {
        // A call that ended between the caller's look and this start has already cached its answer.
        if (Cached(key) is { } cached)
            return cached;
        var similar = await provider.GetSimilarAsync(
            new CatalogueTitleQuery { Key = key.Id.Key, ContentKind = CatalogueContent.Of(key.Kind), Language = key.Language }, cancellationToken)
            .ConfigureAwait(false) ?? [];
        if (_similar.Count >= MaxCached)
            _similar.Clear();
        _similar[key] = (similar, time.GetUtcNow() + DiscoverService.CacheFor);
        return similar;
    }

    /// <summary>
    /// The visible titles of the content kind of <paramref name="kind"/> for the keys of provider <paramref name="providerId"/>, in
    /// that order, the oldest per key, at most <see cref="MaxItems"/>.
    /// </summary>
    private async Task<List<Guid>> ItemIdsAsync(
        ItemViewer viewer, DiscoverKind kind, Guid self, string providerId, List<string> keys, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var titleKinds = kinds.TitlesOf(kind);
        var rows = await (from e in db.ExternalIds
                          where e.Provider == providerId && keys.Contains(e.Value)
                          join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                          where i.RemovedAt == null && titleKinds.Contains(i.Kind) && i.Id != self
                          select new { e.Value, i.Id, i.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byKey = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
            byKey.TryAdd(row.Value, row.Id);
        return [.. keys.Where(byKey.ContainsKey).Select(t => byKey[t]).Take(MaxItems)];
    }

    private static ItemResult<IReadOnlyList<ItemCard>> Empty() => new([], StatusCodes.Status200OK);

}
