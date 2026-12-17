using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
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
/// Ein Titel in Discover oder auf der Merkliste (D127). <see cref="ItemId"/>: sichtbares Item mit dieser TMDB-ID (Film bzw.
/// Serie), dann gilt dessen Merkliste. <see cref="Watchlist"/>: gemerkt, am Item oder als Eintrag ohne Item.
/// </summary>
public sealed record DiscoverEntry(
    DiscoverKind Kind, string TmdbId, string Title, int? Year, string? Overview, string? PosterUrl, int? Rating, Guid? ItemId, bool Watchlist,
    DateTimeOffset? AddedAt = null, Availability? Availability = null);

public sealed record DiscoverView(IReadOnlyList<DiscoverEntry> Items, int Page, int TotalPages);

/// <summary>Body von <c>PUT /discover/watchlist</c>.</summary>
public sealed record WishRequest(DiscoverKind Kind, string TmdbId);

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

    public const string NotFoundCode = "discover.not_found";
    public const string TmdbIdInvalidCode = "discover.id_invalid";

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
        var availability = await AvailabilityAsync(db, viewer, wishes.Select(w => (w.Kind, w.TmdbId)).ToList(), cancellationToken).ConfigureAwait(false);
        return [.. wishes.OrderByDescending(w => w.AddedAt).ThenBy(w => w.Id)
            .Select(w => EntryOf(w, viewer.UserId, generation) with { Availability = availability[(w.Kind, w.TmdbId)] })];
    }

    /// <summary>
    /// Nach <c>ItemIdentityChanged</c>: Einträge aller User, deren TMDB-ID eines der Items trägt, werden zum Merker am Item, wenn der
    /// User es sieht. Items ohne TMDB-ID oder nicht mehr vorhandene (zusammengeführt) ändern nichts.
    /// </summary>
    public async Task AdoptArrivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var wishedBy = new Dictionary<Guid, HashSet<string>>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (itemIds.Count == 0 || !await db.WatchlistWishes.AnyAsync(cancellationToken).ConfigureAwait(false))
                return;
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in itemIds.Distinct().Chunk(IdChunk))
                values.UnionWith(await db.ExternalIds.Where(e => e.Provider == "tmdb" && chunk.Contains(e.ItemId)).Select(e => e.Value)
                    .ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var chunk in values.Chunk(IdChunk))
            {
                var wishes = await db.WatchlistWishes.Where(w => chunk.Contains(w.TmdbId)).Select(w => new { w.UserId, w.TmdbId })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var wish in wishes)
                {
                    if (!wishedBy.TryGetValue(wish.UserId, out var ids))
                        wishedBy[wish.UserId] = ids = new HashSet<string>(StringComparer.Ordinal);
                    ids.Add(wish.TmdbId);
                }
            }
        }
        foreach (var (userId, tmdbIds) in wishedBy)
        {
            if (await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is { } viewer)
                await AdoptAsync(viewer, tmdbIds, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Wandelt Einträge des Users (alle oder nur die mit <paramref name="tmdbIds"/>), deren Titel er inzwischen sieht, in den Merker
    /// am Item: der frühere Zeitpunkt gilt, der Eintrag verschwindet. Danach <c>item-state</c> für die geänderten Items.
    /// </summary>
    private async Task AdoptAsync(ItemViewer viewer, IReadOnlyCollection<string>? tmdbIds, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            List<Guid> changed;
            try
            {
                changed = await AdoptOnceAsync(viewer, tmdbIds, cancellationToken).ConfigureAwait(false);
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

    private async Task<List<Guid>> AdoptOnceAsync(ItemViewer viewer, IReadOnlyCollection<string>? tmdbIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.WatchlistWishes.Where(w => w.UserId == viewer.UserId);
        if (tmdbIds is not null)
            query = query.Where(w => tmdbIds.Contains(w.TmdbId));
        var wishes = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        if (wishes.Count == 0)
            return [];
        var items = await ItemsAsync(db, viewer, wishes.Select(w => (w.Kind, w.TmdbId)).ToList(), cancellationToken).ConfigureAwait(false);
        var arrived = wishes.Where(w => items.ContainsKey((w.Kind, w.TmdbId))).ToList();
        if (arrived.Count == 0)
            return [];
        var itemIds = arrived.Select(w => items[(w.Kind, w.TmdbId)]).Distinct().ToList();
        var rows = await db.UserItemStates.Where(s => s.UserId == viewer.UserId && itemIds.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, cancellationToken).ConfigureAwait(false);
        var changed = new HashSet<Guid>();
        foreach (var wish in arrived)
        {
            var itemId = items[(wish.Kind, wish.TmdbId)];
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
        if (!IsTmdbId(request.TmdbId))
            return ItemResult<DiscoverEntry>.Fail(StatusCodes.Status400BadRequest, TmdbIdInvalidCode, "tmdbId is a positive number.");
        var tmdbId = request.TmdbId.Trim();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var items = await ItemsAsync(db, viewer, [(request.Kind, tmdbId)], cancellationToken).ConfigureAwait(false);
        if (items.TryGetValue((request.Kind, tmdbId), out var itemId))
        {
            var state = await states.SetAsync(viewer, itemId, new StatePatch(null, null, null, null, Watchlist: true), cancellationToken).ConfigureAwait(false);
            if (state.State is null)
                return ItemResult<DiscoverEntry>.Fail(state.Status, state.Code!, state.Message!);
            var item = await db.VisibleItemsFor(viewer).AsNoTracking().Where(i => i.Id == itemId).Select(i => new { i.Title, i.Year })
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            return new ItemResult<DiscoverEntry>(
                new DiscoverEntry(request.Kind, tmdbId, item.Title, item.Year, null, null, null, itemId, true), StatusCodes.Status200OK);
        }

        var existing = await db.WatchlistWishes.SingleOrDefaultAsync(w => w.UserId == viewer.UserId && w.Kind == request.Kind && w.TmdbId == tmdbId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            if (tmdb.Client is not { } client)
                return Unavailable<DiscoverEntry>();
            var language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
            TmdbDiscoverItem? found;
            try
            {
                found = await client.GetDiscoverItemAsync(request.Kind, tmdbId, language, cancellationToken).ConfigureAwait(false);
            }
            catch (TmdbUnavailableException)
            {
                return Unavailable<DiscoverEntry>();
            }
            if (found is null)
                return ItemResult<DiscoverEntry>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "TMDB does not know this title.");
            existing = await InsertWishAsync(db, viewer.UserId, request.Kind, tmdbId, found.Title, found.Year, found.PosterPath, cancellationToken).ConfigureAwait(false);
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
        var items = await ItemsAsync(db, viewer, [(title.Kind, title.TmdbId)], cancellationToken).ConfigureAwait(false);
        if (items.TryGetValue((title.Kind, title.TmdbId), out var itemId))
        {
            await states.SetAsync(viewer, itemId, new StatePatch(null, null, null, null, Watchlist: true), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!await db.WatchlistWishes.AnyAsync(w => w.UserId == viewer.UserId && w.Kind == title.Kind && w.TmdbId == title.TmdbId, cancellationToken).ConfigureAwait(false))
            await InsertWishAsync(db, viewer.UserId, title.Kind, title.TmdbId, title.Title, title.Year, title.PosterPath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WatchlistWish> InsertWishAsync(
        SnugshelfDbContext db, Guid userId, DiscoverKind kind, string tmdbId, string title, int? year, string? posterPath, CancellationToken cancellationToken)
    {
        var wish = new WatchlistWish
        {
            UserId = userId, Kind = kind, TmdbId = tmdbId,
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
            return await db.WatchlistWishes.AsNoTracking()
                .SingleAsync(w => w.UserId == userId && w.Kind == kind && w.TmdbId == tmdbId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <c>GET /discover/{kind}/{tmdbId}</c> (D146): the TMDB title with aired episodes, the state per quality of the title and
    /// each season for the viewer, and the viewer's request rights. <paramref name="isAdmin"/> is the effective role (D138).
    /// </summary>
    public async Task<ItemResult<DiscoverTitleView>> TitleAsync(ItemViewer viewer, bool isAdmin, DiscoverKind kind, string tmdbId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!IsTmdbId(tmdbId) || !Enum.IsDefined(kind))
            return ItemResult<DiscoverTitleView>.Fail(StatusCodes.Status400BadRequest, TmdbIdInvalidCode, "kind is movie or show, tmdbId a positive number.");
        var found = await titles.GetTitleAsync(kind, tmdbId.Trim(), kind == DiscoverKind.Show, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
            return ItemResult<DiscoverTitleView>.Fail(found.Status, found.Code!, found.Message!);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var key = (title.Kind, title.TmdbId);
        var local = (await LocalTitles.ReadAsync(db, kinds, viewer, [key], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(key, LocalTitle.None(kind));
        var requests = (await LocalTitles.OpenRequestsAsync(db, [key], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(key) ?? [];
        var held = await ArrLibraryQueries.HeldForTitleAsync(db, title.Kind, title.TmdbId, title.TvdbId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var (availability, seasons) = DiscoverStates.Title(local, title.Seasons, requests, [.. downloads.Current], held);
        var entry = (await EntriesAsync(db, viewer, [(new TmdbDiscoverItem(kind, title.TmdbId, title.Title, title.Year, title.Overview, title.PosterPath, null), null)],
            false, cancellationToken).ConfigureAwait(false))[0];
        var rights = await RightsAsync(db, viewer.UserId, isAdmin, kind, cancellationToken).ConfigureAwait(false);
        return new ItemResult<DiscoverTitleView>(
            new DiscoverTitleView(kind, title.TmdbId, title.Title, title.Year, title.Overview, entry.PosterUrl, entry.ItemId, entry.Watchlist, availability, seasons, rights),
            StatusCodes.Status200OK);
    }

    private async Task<RequestRightsView> RightsAsync(SnugshelfDbContext db, Guid userId, bool isAdmin, DiscoverKind kind, CancellationToken cancellationToken)
    {
        var arrKind = kind == DiscoverKind.Movie ? ArrKind.Radarr : ArrKind.Sonarr;
        var defaults = await db.ArrRequestTargets.AsNoTracking().Where(t => t.Kind == arrKind && t.IsDefault).Select(t => t.Is4K)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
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
    private async Task<Dictionary<(DiscoverKind, string), Availability>> AvailabilityAsync(
        SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<(DiscoverKind Kind, string TmdbId)> keys, CancellationToken cancellationToken)
    {
        var local = await LocalTitles.ReadAsync(db, kinds, viewer, keys, cancellationToken).ConfigureAwait(false);
        var requests = await LocalTitles.OpenRequestsAsync(db, keys, cancellationToken).ConfigureAwait(false);
        var held = await ArrLibraryQueries.HeldAsync(db, keys, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var current = downloads.Current;
        var result = new Dictionary<(DiscoverKind, string), Availability>();
        foreach (var key in keys.Distinct())
        {
            result[key] = DiscoverStates.Card(
                local.GetValueOrDefault(key, LocalTitle.None(key.Kind)), requests.GetValueOrDefault(key) ?? [], current, held.GetValueOrDefault(key) ?? []);
        }
        return result;
    }

    /// <summary>Entfernt den Eintrag ohne Item (ein Merker am Item geht über <c>PUT /items/{id}/state</c>). Fehlt er, ist das kein Fehler.</summary>
    public async Task RemoveAsync(Guid userId, DiscoverKind kind, string tmdbId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.WatchlistWishes.Where(w => w.UserId == userId && w.Kind == kind && w.TmdbId == tmdbId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public static bool IsTmdbId(string? value) =>
        value is not null && value.Trim() is { Length: > 0 and <= 12 } id && id.All(char.IsAsciiDigit) && id[0] != '0';

    /// <summary>Region für „im Kino“ und „demnächst“: aus <c>de-DE</c> wird <c>DE</c>, ohne Region <c>US</c>.</summary>
    internal static string RegionOf(string language) =>
        language.Length == 5 && language[2] == '-' ? language[3..].ToUpperInvariant() : "US";

    private async Task<List<DiscoverEntry>> EntriesAsync(
        SnugshelfDbContext db, ItemViewer viewer, List<(TmdbDiscoverItem Item, DateTimeOffset? AddedAt)> found, bool withAvailability,
        CancellationToken cancellationToken)
    {
        var keys = found.Select(f => (f.Item.Kind, f.Item.TmdbId)).ToList();
        var availability = withAvailability ? await AvailabilityAsync(db, viewer, keys, cancellationToken).ConfigureAwait(false) : null;
        var items = await ItemsAsync(db, viewer, keys, cancellationToken).ConfigureAwait(false);
        var watchlisted = new HashSet<Guid>();
        foreach (var chunk in items.Values.Distinct().Chunk(IdChunk))
        {
            watchlisted.UnionWith(await db.UserItemStates.AsNoTracking()
                .Where(s => s.UserId == viewer.UserId && chunk.Contains(s.ItemId) && s.WatchlistAddedAt != null)
                .Select(s => s.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var wished = new HashSet<(DiscoverKind, string)>();
        foreach (var chunk in keys.Select(k => k.TmdbId).Distinct().Chunk(IdChunk))
        {
            wished.UnionWith((await db.WatchlistWishes.AsNoTracking().Where(w => w.UserId == viewer.UserId && chunk.Contains(w.TmdbId))
                .Select(w => new { w.Kind, w.TmdbId }).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(w => (w.Kind, w.TmdbId)));
        }
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(f =>
        {
            var k = (f.Item.Kind, f.Item.TmdbId);
            Guid? itemId = items.TryGetValue(k, out var id) ? id : null;
            var watchlist = itemId is { } i ? watchlisted.Contains(i) : wished.Contains(k);
            return new DiscoverEntry(f.Item.Kind, f.Item.TmdbId, f.Item.Title, f.Item.Year, f.Item.Overview,
                posters.DiscoverUrlFor(viewer.UserId, generation, f.Item.PosterPath), f.Item.Rating, itemId, watchlist, f.AddedAt,
                availability?.GetValueOrDefault(k));
        })];
    }

    /// <summary>Sichtbare Filme bzw. Serien (oberste Ebene, nicht entfernt) je (Art, TMDB-ID), bei Doppeln das älteste.</summary>
    private async Task<Dictionary<(DiscoverKind, string), Guid>> ItemsAsync(
        SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<(DiscoverKind Kind, string TmdbId)> keys, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(DiscoverKind, string), Guid>();
        var rows = new List<(string Value, ItemKind Kind, Guid Id, DateTimeOffset CreatedAt)>();
        var titleKinds = kinds.Titles();
        foreach (var ids in keys.Select(k => k.TmdbId).Distinct().Chunk(IdChunk))
        {
            rows.AddRange((await (from e in db.ExternalIds
                                  where e.Provider == "tmdb" && ids.Contains(e.Value)
                                  join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                                  where i.RemovedAt == null && titleKinds.Contains(i.Kind)
                                  select new { e.Value, i.Kind, i.Id, i.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(r => (r.Value, r.Kind, r.Id, r.CreatedAt)));
        }
        foreach (var row in rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
            result.TryAdd((kinds.DiscoverKindOf(row.Kind)!.Value, row.Value), row.Id);
        return result;
    }

    private DiscoverEntry EntryOf(WatchlistWish wish, Guid userId, long generation) =>
        new(wish.Kind, wish.TmdbId, wish.Title, wish.Year, null, posters.DiscoverUrlFor(userId, generation, wish.PosterPath), null, null, true, wish.AddedAt);

    private static ItemResult<DiscoverView> Unavailable() => Unavailable<DiscoverView>();

    private static ItemResult<T> Unavailable<T>() =>
        ItemResult<T>.Fail(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB is not configured or not reachable.");
}
