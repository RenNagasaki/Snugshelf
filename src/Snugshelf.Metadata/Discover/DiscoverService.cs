using System.Collections.Concurrent;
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
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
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

/// <summary>
/// Discover und die Merkliste für Titel, die noch nicht im Regal stehen (D127). Listen kommen von TMDB in der Sprache des
/// Servers, je Liste und Seite 30 min im Speicher (alle User teilen sie, nur der Abgleich mit Bibliothek und Merkliste ist je
/// User). Steht ein gemerkter Titel inzwischen in einer sichtbaren Bibliothek, wird der Eintrag zu
/// <c>UserItemState.WatchlistAddedAt</c> am Item (mit dem alten Zeitpunkt): sofort beim Match (<see cref="WatchlistWishSubscriber"/>)
/// und sonst beim Lesen der Merkliste (neuer Zugriff oder neue Altersfreigabe).
/// </summary>
public sealed partial class DiscoverService(
    IDbContextFactory<SnugshelfDbContext> contexts, ITmdbClientProvider tmdb, CandidatePosters posters, IUserItemStateService states,
    IItemVisibilityCache visibility, IEventBus bus, TimeProvider time, IDiscoverTitles titles, IRequestDownloads downloads, AgeRatingTables ages,
    ITitleDetailsCache detailsCache, AnimeSeasonService animeSeason, IItemKinds kinds, SnugshelfSettings settings)
    : IWatchlistWriter
{
    private const int IdChunk = 500;

    public const string NotFoundCode = CatalogueErrors.NotFound;
    public const string IdInvalidCode = CatalogueErrors.IdInvalid;

    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(30);
    private const int MaxCached = 300;

    /// <summary>
    /// <see cref="TimeZone"/> and <see cref="Day"/> only for <see cref="DiscoverList.AiringToday"/> (its "today" depends on
    /// them), else empty and default.
    /// </summary>
    private sealed record CacheKey(DiscoverCategory Category, DiscoverList List, DiscoverKind Kind, int Page, string Language, string TimeZone, DateOnly Day);

    private sealed record Cached(TmdbDiscoverPage Page, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<CacheKey, Cached> _cache = new();

    public async Task<ItemResult<DiscoverView>> ListAsync(
        ItemViewer viewer, DiscoverCategory category, DiscoverList list, DiscoverKind animeKind, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (tmdb.Client is not { } client)
            return Unavailable();
        page = Math.Clamp(page, 1, TmdbClient.MaxDiscoverPage);
        var language = await ServerLanguageAsync(cancellationToken).ConfigureAwait(false);
        var kind = category switch { DiscoverCategory.Movies => DiscoverKind.Movie, DiscoverCategory.Shows => DiscoverKind.Show, _ => animeKind };
        var timeZone = list == DiscoverList.AiringToday ? CronPlan.Zone(settings.Server.TimeZone).Id : "";
        var now = time.GetUtcNow();
        var key = new CacheKey(category, list, kind, page, language, timeZone, timeZone.Length == 0 ? default : TmdbClient.TodayIn(timeZone, now));
        TmdbDiscoverPage result;
        if (list == DiscoverList.CurrentSeason)
        {
            if (category != DiscoverCategory.Anime || page > 1)
            {
                result = new TmdbDiscoverPage([], page, category == DiscoverCategory.Anime ? 1 : 0);
            }
            else
            {
                try
                {
                    var season = await animeSeason.CurrentAsync(client, kind, language, cancellationToken).ConfigureAwait(false);
                    result = new TmdbDiscoverPage(season, 1, season.Count == 0 ? 0 : 1);
                }
                catch (Exception e) when (e is AniListUnavailableException or TmdbUnavailableException)
                {
                    return Unavailable();
                }
            }
        }
        else if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            result = cached.Page;
        }
        else
        {
            try
            {
                result = await client.DiscoverAsync(category, list, kind, page, language, RegionOf(language), timeZone.Length == 0 ? "UTC" : timeZone, cancellationToken).ConfigureAwait(false);
            }
            catch (TmdbUnavailableException)
            {
                return Unavailable();
            }
            if (_cache.Count >= MaxCached)
                _cache.Clear();
            _cache[key] = new Cached(result, now + CacheFor);
        }
        var entries = await AnnotateAsync(viewer, result.Items, cancellationToken).ConfigureAwait(false);
        return new ItemResult<DiscoverView>(new DiscoverView(entries, result.Page, result.TotalPages), StatusCodes.Status200OK);
    }

    /// <summary>
    /// TMDB titles as the viewer sees them in Discover (lists, details, person titles): <c>itemId</c>, <c>watchlist</c>, the
    /// signed <c>w185</c> poster and <c>availability</c>, in the order given, with a fixed number of queries per 500 ids.
    /// </summary>
    public async Task<IReadOnlyList<DiscoverEntry>> AnnotateAsync(ItemViewer viewer, IReadOnlyList<TmdbDiscoverItem> items, CancellationToken cancellationToken)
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
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in itemIds.Distinct().Chunk(IdChunk))
                values.UnionWith(await db.ExternalIds.Where(e => e.Provider == TransitionalCatalogue.TmdbProviderId && chunk.Contains(e.ItemId)).Select(e => e.Value)
                    .ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var chunk in values.Chunk(IdChunk))
            {
                var wishes = await db.WatchlistWishes.Where(w => w.CatalogueProvider == TransitionalCatalogue.TmdbProviderId && chunk.Contains(w.CatalogueKey))
                    .Select(w => new { w.UserId, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var wish in wishes)
                {
                    if (!wishedBy.TryGetValue(wish.UserId, out var ids))
                        wishedBy[wish.UserId] = ids = [];
                    ids.Add(CatalogueId.FromStored(wish.CatalogueProvider, wish.CatalogueKey));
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
    /// Titel, Jahr und Poster von TMDB. Erneutes Merken behält den Zeitpunkt.
    /// </summary>
    public async Task<ItemResult<DiscoverEntry>> AddAsync(ItemViewer viewer, WishRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(request);
        if (CheckTitle<DiscoverEntry>(request.CatalogueId?.Trim(), out var catalogueId) is { } refused)
            return refused;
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
            if (tmdb.Client is not { } client)
                return Unavailable<DiscoverEntry>();
            var language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
            TmdbDiscoverItem? found;
            try
            {
                found = await client.GetDiscoverItemAsync(request.Kind, catalogueId.Key, language, cancellationToken).ConfigureAwait(false);
            }
            catch (TmdbUnavailableException)
            {
                return Unavailable<DiscoverEntry>();
            }
            if (found is null)
                return ItemResult<DiscoverEntry>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "TMDB does not know this title.");
            existing = await InsertWishAsync(db, viewer.UserId, request.Kind, catalogueId, found.Title, found.Year, found.PosterPath, cancellationToken).ConfigureAwait(false);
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
    /// A catalogue title id from a client (D166): <c>null</c> when served, else the refusal: 400 <c>discover.id_invalid</c>
    /// for a malformed id or a TMDB key that is no positive number, 404 <c>discover.not_found</c> for a provider no catalogue serves.
    /// </summary>
    internal static ItemResult<T>? CheckTitle<T>(string? value, out CatalogueId catalogueId) =>
        TransitionalCatalogue.CheckTitle(value, out catalogueId) switch
        {
            CatalogueTitleCheck.Served => null,
            CatalogueTitleCheck.NotServed => ItemResult<T>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "No catalogue serves this title."),
            _ => ItemResult<T>.Fail(StatusCodes.Status400BadRequest, IdInvalidCode, "catalogueId is tmdb:<positive number>."),
        };

    /// <summary>The TMDB keys of the titles of the TMDB catalogue, for the *arr tables that keep TMDB ids until the plan "Neutral core tables".</summary>
    private static List<(DiscoverKind Kind, string TmdbId)> TmdbKeys(IEnumerable<(DiscoverKind Kind, CatalogueId CatalogueId)> keys) =>
        [.. keys.Where(k => TransitionalCatalogue.IsTmdb(k.CatalogueId)).Select(k => (k.Kind, k.CatalogueId.Key))];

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
        var tvdbId = title.AlternateIds is not null && title.AlternateIds.TryGetValue(TransitionalCatalogue.TvdbProviderId, out var tvdb) ? tvdb : null;
        var held = TransitionalCatalogue.IsTmdb(title.CatalogueId)
            ? await ArrLibraryQueries.HeldForTitleAsync(db, title.Kind, title.CatalogueId.Key, tvdbId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false)
            : [];
        var (availability, seasons) = DiscoverStates.Title(local, title.Seasons, requests, [.. downloads.Current], held);
        var entry = (await EntriesAsync(db, viewer, [(new TmdbDiscoverItem(kind, title.CatalogueId.Key, title.Title, title.Year, title.Overview, title.PosterPath, null), null)],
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
        var held = await ArrLibraryQueries.HeldAsync(db, TmdbKeys(keys), time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var current = downloads.Current;
        var result = new Dictionary<(DiscoverKind, CatalogueId), Availability>();
        foreach (var key in keys.Distinct())
        {
            result[key] = DiscoverStates.Card(
                local.GetValueOrDefault(key, LocalTitle.None(key.Kind)), requests.GetValueOrDefault(key) ?? [], current,
                (TransitionalCatalogue.IsTmdb(key.CatalogueId) ? held.GetValueOrDefault((key.Kind, key.CatalogueId.Key)) : null) ?? []);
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
    /// A title from a route or query (D166): kind <c>movie</c>/<c>show</c> and a catalogue id that is not <see cref="CatalogueTitleCheck.Invalid"/>
    /// (else 400 <c>discover.id_invalid</c>). A provider no catalogue serves passes; the operation answers it like an unknown title.
    /// </summary>
    public static bool TryParseTitle(string? kind, string? catalogueId, out DiscoverKind discoverKind, out CatalogueId id)
    {
        id = default;
        return Enum.TryParse(kind, true, out discoverKind) && Enum.IsDefined(discoverKind)
            && TransitionalCatalogue.CheckTitle(catalogueId, out id) != CatalogueTitleCheck.Invalid;
    }

    /// <summary>A raw TMDB id of an item's external ids (not a catalogue title id): a positive number, surrounding blanks allowed.</summary>
    public static bool IsTmdbNumber(string? value) => value is not null && TransitionalCatalogue.IsTmdbKey(value.Trim());

    /// <summary>Region für „im Kino“ und „demnächst“: aus <c>de-DE</c> wird <c>DE</c>, ohne Region <c>US</c>.</summary>
    internal static string RegionOf(string language) =>
        language.Length == 5 && language[2] == '-' ? language[3..].ToUpperInvariant() : "US";

    private async Task<List<DiscoverEntry>> EntriesAsync(
        SnugshelfDbContext db, ItemViewer viewer, List<(TmdbDiscoverItem Item, DateTimeOffset? AddedAt)> found, bool withAvailability,
        CancellationToken cancellationToken)
    {
        var keys = found.Select(f => (f.Item.Kind, TransitionalCatalogue.Tmdb(f.Item.TmdbId))).ToList();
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
        foreach (var chunk in keys.Select(k => k.Item2.Key).Distinct().Chunk(IdChunk))
        {
            wished.UnionWith((await db.WatchlistWishes.AsNoTracking()
                .Where(w => w.UserId == viewer.UserId && w.CatalogueProvider == TransitionalCatalogue.TmdbProviderId && chunk.Contains(w.CatalogueKey))
                .Select(w => new { w.Kind, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(w => (w.Kind, CatalogueId.FromStored(w.CatalogueProvider, w.CatalogueKey))));
        }
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(f =>
        {
            var k = (f.Item.Kind, TransitionalCatalogue.Tmdb(f.Item.TmdbId));
            Guid? itemId = items.TryGetValue(k, out var id) ? id : null;
            var watchlist = itemId is { } i ? watchlisted.Contains(i) : wished.Contains(k);
            return new DiscoverEntry(f.Item.Kind, k.Item2, f.Item.Title, f.Item.Year, f.Item.Overview,
                posters.DiscoverUrlFor(viewer.UserId, generation, f.Item.PosterPath), f.Item.Rating, itemId, watchlist, f.AddedAt,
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
        new(wish.Kind, CatalogueOf(wish), wish.Title, wish.Year, null, posters.DiscoverUrlFor(userId, generation, wish.PosterPath), null, null, true, wish.AddedAt);

    private static ItemResult<DiscoverView> Unavailable() => Unavailable<DiscoverView>();

    private static ItemResult<T> Unavailable<T>() =>
        ItemResult<T>.Fail(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB is not configured or not reachable.");
}
