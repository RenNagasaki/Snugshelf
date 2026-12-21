using System.Collections.Concurrent;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Requests;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.AgeRatings;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Ein Titel in Discover oder auf der Merkliste (D127). <see cref="ItemId"/>: sichtbares Item mit dieser Katalog-ID (Film bzw.
/// Serie, über <c>ExternalId</c> desselben Anbieters, D166), dann gilt dessen Merkliste. <see cref="Watchlist"/>: gemerkt, am Item oder als Eintrag ohne Item.
/// </summary>
public sealed record DiscoverEntry(
    DiscoverKind Kind, CatalogueId CatalogueId, string Title, int? Year, string? Overview, string? PosterUrl, int? Rating, Guid? ItemId, bool Watchlist,
    DateTimeOffset? AddedAt = null, Availability? Availability = null);

public sealed record DiscoverView(IReadOnlyList<DiscoverEntry> Items, int Page, int TotalPages);

/// <summary>Body von <c>PUT /discover/watchlist</c>; <see cref="CatalogueId"/> prüft der Dienst (400 <c>discover.id_invalid</c>).</summary>
public sealed record WishRequest(DiscoverKind Kind, string CatalogueId);

/// <summary>A catalogue title to annotate for a viewer; <see cref="PosterStored"/> is the stored poster form of its provider.</summary>
public sealed record DiscoverFound(DiscoverKind Kind, CatalogueId CatalogueId, string Title, int? Year, string? Overview, string? PosterStored, int? Rating)
{
    /// <summary>A title of provider <paramref name="providerId"/>; <c>null</c> when its key cannot be a catalogue id.</summary>
    public static DiscoverFound? Of(string providerId, CatalogueTitle title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return CatalogueId.TryCreate(providerId, title.Key, out var id)
            ? new DiscoverFound(CatalogueContent.KindOf(title.ContentKind), id, title.Title, title.Year, title.Summary,
                ProviderImageKeys.StoredOf(providerId, title.PosterKey), title.Rating)
            : null;
    }
}

/// <summary>
/// A list as the Discover API named it before catalogue lists (D169 (6)): <c>category</c>, <c>list</c> (camelCase
/// <see cref="DiscoverList"/>) and <c>kind</c> (<c>movie</c>/<c>show</c>).
/// </summary>
public sealed record LegacyDiscoverList(DiscoverCategory Category, DiscoverList List, DiscoverKind Kind);

/// <summary>The lists of an active catalogue provider (<c>listDiscoverLists</c>), in the provider's order.</summary>
public sealed record DiscoverProviderLists(string ProviderId, string? AddonId, IReadOnlyList<CatalogueList> Lists);

/// <summary>
/// Discover und die Merkliste für Titel, die noch nicht im Regal stehen (D127). Listen kommen von den aktiven
/// Katalog-Anbietern in der Sprache des Servers, je Anbieter, Liste, Seite und Tag 30 min im Speicher (alle User teilen sie,
/// nur der Abgleich mit Bibliothek und Merkliste ist je User). Ohne aktiven Anbieter antwortet alles, was einen Anbieter
/// fragt, 409 <c>feature.unavailable</c> (D169 (5)). Steht ein gemerkter Titel inzwischen in einer sichtbaren Bibliothek,
/// wird der Eintrag zu <c>UserItemState.WatchlistAddedAt</c> am Item (mit dem alten Zeitpunkt): sofort beim Match
/// (<see cref="WatchlistWishSubscriber"/>) und sonst beim Lesen der Merkliste (neuer Zugriff oder neue Altersfreigabe).
/// </summary>
public sealed partial class DiscoverService(
    IDbContextFactory<SnugshelfDbContext> contexts, CatalogueAccess catalogue, CandidatePosters posters, IUserItemStateService states,
    IItemVisibilityCache visibility, IEventBus bus, TimeProvider time, IDiscoverTitles titles, IRequestDownloads downloads, AgeRatingTables ages,
    ITitleDetailsCache detailsCache, IItemKinds kinds, SnugshelfSettings settings)
    : IWatchlistWriter
{
    private const int IdChunk = 500;

    public const string NotFoundCode = CatalogueErrors.NotFound;
    public const string IdInvalidCode = CatalogueErrors.IdInvalid;

    /// <summary>The highest list page a client may ask for.</summary>
    public const int MaxPage = 500;

    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(30);
    private const int MaxCached = 300;

    /// <summary><see cref="Day"/> is the server's day, so lists that depend on "today" are fetched again after midnight.</summary>
    // Lists like "airing today" depend on the server zone's date, so both are part of the key.
    private sealed record CacheKey(string Provider, string List, int Page, string Language, string Zone, DateOnly Day);

    private sealed record Cached(CataloguePage Page, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<CacheKey, Cached> _cache = new();

    /// <summary>The legacy triple of a TMDB list (<c>GET /discover?category=&amp;list=&amp;kind=</c>), <c>null</c> for every other list.</summary>
    public static LegacyDiscoverList? LegacyOf(string providerId, string listKey) =>
        providerId == TmdbCatalogueProvider.ProviderId ? TmdbCatalogueLists.Find(listKey)?.Legacy : null;

    /// <summary>The lists of every active catalogue provider in registry order (built-ins first, then addons by id).</summary>
    public async Task<IReadOnlyList<DiscoverProviderLists>> ListsAsync(CancellationToken cancellationToken)
    {
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        return [.. catalogue.Active(snapshot).Select(p => new DiscoverProviderLists(p.Info.Id, p.Info.AddonId, p.Provider.Lists))];
    }

    /// <summary>
    /// A list by its legacy triple (<c>GET /discover?category=&amp;list=&amp;kind=</c>), answered by the built-in TMDB
    /// catalogue; a triple TMDB has no list for answers an empty page.
    /// </summary>
    public async Task<ItemResult<DiscoverView>> ListAsync(
        ItemViewer viewer, DiscoverCategory category, DiscoverList list, DiscoverKind animeKind, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (TmdbCatalogueLists.KeyOf(category, list, animeKind) is { } key)
            return await ListAsync(viewer, TmdbCatalogueProvider.ProviderId, key, page, cancellationToken).ConfigureAwait(false);
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!catalogue.Registry.AnyActive(snapshot))
            return Fail<DiscoverView>(CatalogueAccess.FeatureOff);
        if (catalogue.ActiveProvider(snapshot, TmdbCatalogueProvider.ProviderId) is null)
            return Fail<DiscoverView>(CatalogueAccess.NotFound);
        return new ItemResult<DiscoverView>(new DiscoverView([], 1, 0), StatusCodes.Status200OK);
    }

    /// <summary>
    /// A page of list <paramref name="listKey"/> of provider <paramref name="providerId"/> (D169 (6)): 409 without any active
    /// provider, 404 for a provider that is not active or a list it does not have, 503 when it is unreachable.
    /// </summary>
    public async Task<ItemResult<DiscoverView>> ListAsync(ItemViewer viewer, string providerId, string listKey, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!catalogue.Registry.AnyActive(snapshot))
            return Fail<DiscoverView>(CatalogueAccess.FeatureOff);
        if (catalogue.ActiveProvider(snapshot, providerId) is not { } provider || !provider.Lists.Any(l => l.Key == listKey))
            return ItemResult<DiscoverView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "No active catalogue provider has this list.");
        page = Math.Clamp(page, 1, MaxPage);
        var language = await ServerLanguageAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var zone = CronPlan.Zone(settings.Server.TimeZone);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var key = new CacheKey(providerId, listKey, page, language, zone.Id, day);
        CataloguePage result;
        if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            result = cached.Page;
        }
        else
        {
            CataloguePage? found;
            try
            {
                found = await provider.ListAsync(new CatalogueListQuery { ListKey = listKey, Page = page, Language = language }, cancellationToken).ConfigureAwait(false);
            }
            catch (ProviderUnavailableException)
            {
                return Fail<DiscoverView>(CatalogueAccess.Unavailable);
            }
            if (found is null)
                return ItemResult<DiscoverView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "The catalogue provider does not know this list.");
            result = found with { TotalPages = Math.Min(found.TotalPages, MaxPage) };
            if (_cache.Count >= MaxCached)
                _cache.Clear();
            _cache[key] = new Cached(result, now + CacheFor);
        }
        var entries = await AnnotateAsync(viewer, [.. result.Titles.Select(t => DiscoverFound.Of(providerId, t)).OfType<DiscoverFound>()], cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<DiscoverView>(new DiscoverView(entries, result.Page, result.TotalPages), StatusCodes.Status200OK);
    }

    /// <summary>
    /// Catalogue titles as the viewer sees them in Discover (lists, details, person titles): <c>itemId</c>, <c>watchlist</c>,
    /// the signed poster and <c>availability</c>, in the order given, with a fixed number of queries per 500 ids.
    /// </summary>
    public async Task<IReadOnlyList<DiscoverEntry>> AnnotateAsync(ItemViewer viewer, IReadOnlyList<DiscoverFound> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await EntriesAsync(db, viewer, [.. items.Select(i => (i, (DateTimeOffset?)null))], true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ServerLanguageAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Merklisten-Einträge ohne sichtbares Item, zuletzt gemerkte zuerst. Inzwischen vorhandene werden zum Item-Merker.</summary>
    public async Task<IReadOnlyList<DiscoverEntry>> WishesAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await AdoptAsync(viewer, null, cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var wishes = await db.WatchlistWishes.AsNoTracking().Where(w => w.UserId == viewer.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (wishes.Count == 0)
            return [];
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var availability = await AvailabilityAsync(db, viewer, wishes.Select(w => (w.Kind, CatalogueOf(w))).ToList(), cancellationToken).ConfigureAwait(false);
        return [.. wishes.OrderByDescending(w => w.AddedAt).ThenBy(w => w.Id)
            .Select(w => EntryOf(w, viewer.UserId, generation) with { Availability = availability[(w.Kind, CatalogueOf(w))] })];
    }

    /// <summary>
    /// Nach <c>ItemIdentityChanged</c>: Einträge aller User, deren Katalog-ID eines der Items trägt, werden zum Merker am Item, wenn
    /// der User es sieht. Items ohne Katalog-ID oder nicht mehr vorhandene (zusammengeführt) ändern nichts.
    /// </summary>
    public async Task AdoptArrivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var wishedBy = new Dictionary<Guid, HashSet<CatalogueId>>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (itemIds.Count == 0 || !await db.WatchlistWishes.AnyAsync(cancellationToken).ConfigureAwait(false))
                return;
            var values = new HashSet<CatalogueId>();
            foreach (var chunk in itemIds.Distinct().Chunk(IdChunk))
            {
                foreach (var e in await db.ExternalIds.Where(e => chunk.Contains(e.ItemId)).Select(e => new { e.Provider, e.Value })
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (CatalogueId.TryCreate(e.Provider, e.Value, out var id))
                        values.Add(id);
                }
            }
            foreach (var byProvider in values.GroupBy(v => v.Provider, StringComparer.Ordinal))
            {
                var provider = byProvider.Key;
                foreach (var chunk in byProvider.Select(v => v.Key).Chunk(IdChunk))
                {
                    var wishes = await db.WatchlistWishes.Where(w => w.CatalogueProvider == provider && chunk.Contains(w.CatalogueKey))
                        .Select(w => new { w.UserId, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var wish in wishes)
                    {
                        if (!wishedBy.TryGetValue(wish.UserId, out var ids))
                            wishedBy[wish.UserId] = ids = [];
                        ids.Add(CatalogueId.FromStored(wish.CatalogueProvider, wish.CatalogueKey));
                    }
                }
            }
        }
        foreach (var (userId, catalogueIds) in wishedBy)
        {
            if (await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is { } viewer)
                await AdoptAsync(viewer, catalogueIds, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Wandelt Einträge des Users (alle oder nur die mit <paramref name="catalogueIds"/>), deren Titel er inzwischen sieht, in den Merker
    /// am Item: der frühere Zeitpunkt gilt, der Eintrag verschwindet. Danach <c>item-state</c> für die geänderten Items.
    /// </summary>
    private async Task AdoptAsync(ItemViewer viewer, IReadOnlyCollection<CatalogueId>? catalogueIds, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            List<Guid> changed;
            try
            {
                changed = await AdoptOnceAsync(viewer, catalogueIds, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Abonnent und GET /discover/watchlist (oder PUT /items/{id}/state) gleichzeitig: einmal frisch lesen.
                continue;
            }
            if (changed.Count > 0)
                bus.Publish(new ItemStateChangedEvent(viewer.UserId, changed));
            return;
        }
    }

    private async Task<List<Guid>> AdoptOnceAsync(ItemViewer viewer, IReadOnlyCollection<CatalogueId>? catalogueIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.WatchlistWishes.Where(w => w.UserId == viewer.UserId);
        if (catalogueIds is not null)
        {
            var keys = catalogueIds.Select(c => c.Key).Distinct().ToList();
            query = query.Where(w => keys.Contains(w.CatalogueKey));
        }
        var wishes = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        if (catalogueIds is not null)
            wishes.RemoveAll(w => !catalogueIds.Contains(CatalogueOf(w)));
        if (wishes.Count == 0)
            return [];
        var items = await ItemsAsync(db, viewer, wishes.Select(w => (w.Kind, CatalogueOf(w))).ToList(), cancellationToken).ConfigureAwait(false);
        var arrived = wishes.Where(w => items.ContainsKey((w.Kind, CatalogueOf(w)))).ToList();
        if (arrived.Count == 0)
            return [];
        var itemIds = arrived.Select(w => items[(w.Kind, CatalogueOf(w))]).Distinct().ToList();
        var rows = await db.UserItemStates.Where(s => s.UserId == viewer.UserId && itemIds.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, cancellationToken).ConfigureAwait(false);
        var changed = new HashSet<Guid>();
        foreach (var wish in arrived)
        {
            var itemId = items[(wish.Kind, CatalogueOf(wish))];
            if (!rows.TryGetValue(itemId, out var row))
            {
                row = new UserItemState { UserId = viewer.UserId, ItemId = itemId };
                db.UserItemStates.Add(row);
                rows[itemId] = row;
            }
            if (row.WatchlistAddedAt is null || row.WatchlistAddedAt > wish.AddedAt)
            {
                row.WatchlistAddedAt = wish.AddedAt;
                changed.Add(itemId);
            }
            db.WatchlistWishes.Remove(wish);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return [.. changed];
    }

    /// <summary>
    /// Merken: steht der Titel in einer sichtbaren Bibliothek, am Item (wie <c>PUT /items/{id}/state</c>), sonst als Eintrag mit
    /// Titel, Jahr und Poster vom Katalog-Anbieter. Erneutes Merken behält den Zeitpunkt. Prüfung wie <see cref="CatalogueAccess"/>.
    /// </summary>
    public async Task<ItemResult<DiscoverEntry>> AddAsync(ItemViewer viewer, WishRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(request);
        if (catalogue.Check(request.CatalogueId?.Trim(), out var catalogueId) == CatalogueTitleCheck.Invalid)
            return Fail<DiscoverEntry>(CatalogueAccess.Invalid);
        var (provider, refusal) = await catalogue.ResolveAsync(catalogueId, cancellationToken).ConfigureAwait(false);
        if (provider is null)
            return Fail<DiscoverEntry>(refusal!);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var items = await ItemsAsync(db, viewer, [(request.Kind, catalogueId)], cancellationToken).ConfigureAwait(false);
        if (items.TryGetValue((request.Kind, catalogueId), out var itemId))
        {
            var state = await states.SetAsync(viewer, itemId, new StatePatch(null, null, null, null, Watchlist: true), cancellationToken).ConfigureAwait(false);
            if (state.State is null)
                return ItemResult<DiscoverEntry>.Fail(state.Status, state.Code!, state.Message!);
            var item = await db.VisibleItemsFor(viewer).AsNoTracking().Where(i => i.Id == itemId).Select(i => new { i.Title, i.Year })
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            return new ItemResult<DiscoverEntry>(
                new DiscoverEntry(request.Kind, catalogueId, item.Title, item.Year, null, null, null, itemId, true), StatusCodes.Status200OK);
        }

        var existing = await WishesOf(db, viewer.UserId, request.Kind, catalogueId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            var language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
            CatalogueTitleInfo? found;
            try
            {
                found = await provider.GetTitleAsync(
                    new CatalogueTitleQuery { Key = catalogueId.Key, ContentKind = CatalogueContent.Of(request.Kind), Language = language }, cancellationToken).ConfigureAwait(false);
            }
            catch (ProviderUnavailableException)
            {
                return Fail<DiscoverEntry>(CatalogueAccess.Unavailable);
            }
            if (found is null)
                return ItemResult<DiscoverEntry>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "The catalogue does not know this title.");
            existing = await InsertWishAsync(db, viewer.UserId, request.Kind, catalogueId, found.Title.Title, found.Title.Year,
                ProviderImageKeys.StoredOf(catalogueId.Provider, found.Title.PosterKey), cancellationToken).ConfigureAwait(false);
        }
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return new ItemResult<DiscoverEntry>(EntryOf(existing, viewer.UserId, generation), StatusCodes.Status200OK);
    }

    /// <summary>
    /// The auto watchlist of a request (D146, <see cref="IWatchlistWriter"/>), on the D127 paths without a TMDB call: the mark of
    /// a visible item, otherwise a wish with the request's title data. An existing mark or wish stays as it is.
    /// </summary>
    public async Task AddAsync(ItemViewer viewer, DiscoverTitle title, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(title);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var items = await ItemsAsync(db, viewer, [(title.Kind, title.CatalogueId)], cancellationToken).ConfigureAwait(false);
        if (items.TryGetValue((title.Kind, title.CatalogueId), out var itemId))
        {
            await states.SetAsync(viewer, itemId, new StatePatch(null, null, null, null, Watchlist: true), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!await WishesOf(db, viewer.UserId, title.Kind, title.CatalogueId).AnyAsync(cancellationToken).ConfigureAwait(false))
            await InsertWishAsync(db, viewer.UserId, title.Kind, title.CatalogueId, title.Title, title.Year, title.PosterPath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WatchlistWish> InsertWishAsync(
        SnugshelfDbContext db, Guid userId, DiscoverKind kind, CatalogueId catalogueId, string title, int? year, string? posterPath, CancellationToken cancellationToken)
    {
        var wish = new WatchlistWish
        {
            UserId = userId, Kind = kind, CatalogueProvider = catalogueId.Provider, CatalogueKey = catalogueId.Key,
            Title = title.Length <= WatchlistWish.MaxTitleLength ? title : title[..WatchlistWish.MaxTitleLength],
            Year = year, PosterPath = posterPath, AddedAt = time.GetUtcNow(),
        };
        db.WatchlistWishes.Add(wish);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return wish;
        }
        catch (DbUpdateException)
        {
            // Gleichzeitig gemerkt: der andere Eintrag gilt.
            db.ChangeTracker.Clear();
            return await WishesOf(db, userId, kind, catalogueId).AsNoTracking().SingleAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static IQueryable<WatchlistWish> WishesOf(SnugshelfDbContext db, Guid userId, DiscoverKind kind, CatalogueId catalogueId)
    {
        var (provider, key) = (catalogueId.Provider, catalogueId.Key);
        return db.WatchlistWishes.Where(w => w.UserId == userId && w.Kind == kind && w.CatalogueProvider == provider && w.CatalogueKey == key);
    }

    private static CatalogueId CatalogueOf(WatchlistWish wish) => CatalogueId.FromStored(wish.CatalogueProvider, wish.CatalogueKey);

    /// <summary>
    /// <c>GET /discover/{kind}/{catalogueId}</c> (D146): the catalogue title with aired episodes, the state per quality of the title and
    /// each season for the viewer, and the viewer's request rights. <paramref name="isAdmin"/> is the effective role (D138).
    /// </summary>
    public async Task<ItemResult<DiscoverTitleView>> TitleAsync(ItemViewer viewer, bool isAdmin, DiscoverKind kind, CatalogueId catalogueId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var found = await titles.GetTitleAsync(kind, catalogueId, kind == DiscoverKind.Show, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
            return ItemResult<DiscoverTitleView>.Fail(found.Status, found.Code!, found.Message!);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var key = (title.Kind, title.CatalogueId);
        var local = (await LocalTitles.ReadAsync(db, kinds, viewer, [key], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(key, LocalTitle.None(kind));
        var requests = (await LocalTitles.OpenRequestsAsync(db, [key], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(key) ?? [];
        IReadOnlyCollection<CatalogueId> heldIds = [title.CatalogueId, .. AlternateIdsOf(title.AlternateIds)];
        var held = await ArrLibraryQueries.HeldForTitleAsync(db, title.Kind, heldIds, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var (availability, seasons) = DiscoverStates.Title(local, title.Seasons, requests, [.. downloads.Current], held);
        var entry = (await EntriesAsync(db, viewer, [(new DiscoverFound(kind, title.CatalogueId, title.Title, title.Year, title.Overview, title.PosterPath, null), null)],
            false, cancellationToken).ConfigureAwait(false))[0];
        var rights = await RightsAsync(db, viewer.UserId, isAdmin, kind, cancellationToken).ConfigureAwait(false);
        return new ItemResult<DiscoverTitleView>(
            new DiscoverTitleView(kind, title.CatalogueId, title.Title, title.Year, title.Overview, entry.PosterUrl, entry.ItemId, entry.Watchlist, availability, seasons, rights),
            StatusCodes.Status200OK);
    }

    private async Task<RequestRightsView> RightsAsync(SnugshelfDbContext db, Guid userId, bool isAdmin, DiscoverKind kind, CancellationToken cancellationToken)
    {
        var contentKind = RequestTargetKeys.ContentKindOf(kind);
        var defaults = await db.ExternalServiceTargets.AsNoTracking().Where(t => t.ContentKind == contentKind && t.IsDefault)
            .Select(t => t.Quality == ExternalQuality.Uhd).ToListAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return new RequestRightsView(false, false, false, false, false, null, null, defaults.Contains(false), defaults.Contains(true));
        var principal = RequestPrincipal.Of(user, isAdmin);
        IReadOnlyList<QuotaEntry> history = [];
        if (!principal.IsAdmin && (principal.MovieQuota is not null || principal.ShowQuota is not null))
        {
            var rows = await db.MediaRequests.AsNoTracking().Where(r => r.UserId == userId).Select(r => new { r.Kind, r.CreatedAt, r.Status, r.Seasons })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            history = [.. rows.Select(r => new QuotaEntry(r.Kind, r.CreatedAt, r.Status, RequestRights.Units(r.Kind, r.Seasons)))];
        }
        var now = time.GetUtcNow();
        return new RequestRightsView(
            RequestRights.MayRequest(principal, false), RequestRights.MayRequest(principal, true), RequestRights.MayUseAdvanced(principal),
            RequestRights.AutoApproves(principal, false), RequestRights.AutoApproves(principal, true),
            RequestRights.Remaining(principal, DiscoverKind.Movie, history, now), RequestRights.Remaining(principal, DiscoverKind.Show, history, now),
            defaults.Contains(false), defaults.Contains(true));
    }

    /// <summary>Card state per quality of the titles (D146), with a fixed number of queries for any number of titles.</summary>
    private async Task<Dictionary<(DiscoverKind, CatalogueId), Availability>> AvailabilityAsync(
        SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, CancellationToken cancellationToken)
    {
        var local = await LocalTitles.ReadAsync(db, kinds, viewer, keys, cancellationToken).ConfigureAwait(false);
        var requests = await LocalTitles.OpenRequestsAsync(db, keys, cancellationToken).ConfigureAwait(false);
        var held = await ArrLibraryQueries.HeldAsync(db, keys, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var current = downloads.Current;
        var result = new Dictionary<(DiscoverKind, CatalogueId), Availability>();
        foreach (var key in keys.Distinct())
        {
            result[key] = DiscoverStates.Card(
                local.GetValueOrDefault(key, LocalTitle.None(key.Kind)), requests.GetValueOrDefault(key) ?? [], current,
                held.GetValueOrDefault(key) ?? []);
        }
        return result;
    }

    /// <summary>Entfernt den Eintrag ohne Item (ein Merker am Item geht über <c>PUT /items/{id}/state</c>). Fehlt er, ist das kein Fehler.</summary>
    public async Task RemoveAsync(Guid userId, DiscoverKind kind, CatalogueId catalogueId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await WishesOf(db, userId, kind, catalogueId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A title from a route or query (D166): kind <c>movie</c>/<c>show</c> and a catalogue id the registry does not call
    /// invalid (else 400 <c>discover.id_invalid</c>). An unregistered provider passes; the operation answers it like an unknown title.
    /// </summary>
    public bool TryParseTitle(string? kind, string? catalogueId, out DiscoverKind discoverKind, out CatalogueId id) =>
        catalogue.TryParseTitle(kind, catalogueId, out discoverKind, out id);

    /// <summary>Alternate ids of a title (such as tvdb) that can be catalogue ids.</summary>
    internal static IEnumerable<CatalogueId> AlternateIdsOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        (alternateIds ?? new Dictionary<string, string>()).Select(a => CatalogueId.TryCreate(a.Key, a.Value, out var id) ? id : (CatalogueId?)null)
            .OfType<CatalogueId>();

    private async Task<List<DiscoverEntry>> EntriesAsync(
        SnugshelfDbContext db, ItemViewer viewer, List<(DiscoverFound Item, DateTimeOffset? AddedAt)> found, bool withAvailability,
        CancellationToken cancellationToken)
    {
        var keys = found.Select(f => (f.Item.Kind, f.Item.CatalogueId)).ToList();
        var availability = withAvailability ? await AvailabilityAsync(db, viewer, keys, cancellationToken).ConfigureAwait(false) : null;
        var items = await ItemsAsync(db, viewer, keys, cancellationToken).ConfigureAwait(false);
        var watchlisted = new HashSet<Guid>();
        foreach (var chunk in items.Values.Distinct().Chunk(IdChunk))
        {
            watchlisted.UnionWith(await db.UserItemStates.AsNoTracking()
                .Where(s => s.UserId == viewer.UserId && chunk.Contains(s.ItemId) && s.WatchlistAddedAt != null)
                .Select(s => s.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var wished = new HashSet<(DiscoverKind, CatalogueId)>();
        foreach (var byProvider in keys.GroupBy(k => k.CatalogueId.Provider, StringComparer.Ordinal))
        {
            var provider = byProvider.Key;
            foreach (var chunk in byProvider.Select(k => k.CatalogueId.Key).Distinct().Chunk(IdChunk))
            {
                wished.UnionWith((await db.WatchlistWishes.AsNoTracking()
                    .Where(w => w.UserId == viewer.UserId && w.CatalogueProvider == provider && chunk.Contains(w.CatalogueKey))
                    .Select(w => new { w.Kind, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(cancellationToken).ConfigureAwait(false))
                    .Select(w => (w.Kind, CatalogueId.FromStored(w.CatalogueProvider, w.CatalogueKey))));
            }
        }
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(f =>
        {
            var k = (f.Item.Kind, f.Item.CatalogueId);
            Guid? itemId = items.TryGetValue(k, out var id) ? id : null;
            var watchlist = itemId is { } i ? watchlisted.Contains(i) : wished.Contains(k);
            return new DiscoverEntry(f.Item.Kind, f.Item.CatalogueId, f.Item.Title, f.Item.Year, f.Item.Overview,
                posters.DiscoverUrlFor(viewer.UserId, generation, f.Item.CatalogueId.Provider, f.Item.PosterStored), f.Item.Rating, itemId, watchlist, f.AddedAt,
                availability?.GetValueOrDefault(k));
        })];
    }

    /// <summary>Sichtbare Filme bzw. Serien (oberste Ebene, nicht entfernt) je (Art, Katalog-ID), bei Doppeln das älteste.</summary>
    private async Task<Dictionary<(DiscoverKind, CatalogueId), Guid>> ItemsAsync(
        SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(DiscoverKind, CatalogueId), Guid>();
        var rows = new List<(CatalogueId CatalogueId, ItemKind Kind, Guid Id, DateTimeOffset CreatedAt)>();
        var titleKinds = kinds.Titles();
        foreach (var byProvider in keys.GroupBy(k => k.CatalogueId.Provider, StringComparer.Ordinal))
        {
            // A catalogue id joins its items over ExternalId of the same provider id (D166).
            var provider = byProvider.Key;
            foreach (var ids in byProvider.Select(k => k.CatalogueId.Key).Distinct().Chunk(IdChunk))
            {
                rows.AddRange((await (from e in db.ExternalIds
                                      where e.Provider == provider && ids.Contains(e.Value)
                                      join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                                      where i.RemovedAt == null && titleKinds.Contains(i.Kind)
                                      select new { e.Value, i.Kind, i.Id, i.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false))
                    .Select(r => (CatalogueId.FromStored(provider, r.Value), r.Kind, r.Id, r.CreatedAt)));
            }
        }
        foreach (var row in rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
            result.TryAdd((kinds.DiscoverKindOf(row.Kind)!.Value, row.CatalogueId), row.Id);
        return result;
    }

    private DiscoverEntry EntryOf(WatchlistWish wish, Guid userId, long generation) =>
        new(wish.Kind, CatalogueOf(wish), wish.Title, wish.Year, null, posters.DiscoverUrlFor(userId, generation, wish.CatalogueProvider, wish.PosterPath), null, null, true, wish.AddedAt);

    private static ItemResult<T> Fail<T>(CatalogueRefusal refusal) => ItemResult<T>.Fail(refusal.Status, refusal.Code, refusal.Message);
}
