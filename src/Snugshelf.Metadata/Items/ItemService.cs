using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.AgeRatings;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Items;

public sealed record ItemImageView(Guid Id, ImageKind Kind, string Url, string? BlurHash);

/// <summary>
/// Eine Mitwirkung (D124). <see cref="PhotoUrl"/>: signiertes Foto über Snugshelf (TMDB-Durchreiche), relativ zu
/// <c>Http:BaseUrl</c>, leer ohne Foto. Seite der Person: <c>GET /people/{personId}</c>.
/// </summary>
public sealed record ItemCreditView(string Name, CreditKind Kind, string? Role, Guid PersonId, string? PhotoUrl);

/// <summary>Eine Version eines Items, ohne Grabsteine (<c>RemovedAt</c>). Auswahl und Wiedergabe kommen mit M3.</summary>
public sealed record MediaVersionView(Guid Id, string? Name, int? Width, int? Height, string? VideoRange);

/// <summary>
/// Ein Item, wie <c>GET /items/{id}</c> es zeigt. Bild-URLs sind signiert (<c>st</c>, D17) und relativ zu
/// <c>Http:BaseUrl</c>. Admin-Felder (<see cref="AddedAtSource"/>, <see cref="RemovedAt"/>, <see cref="ReactivatedAt"/>,
/// <see cref="LockedFields"/>) sind für User <c>null</c> (M2 Welle 0b). <see cref="Credits"/> einer Episode: erst die
/// Darsteller der Serie, dann die eigenen Gastrollen, dann der Stab der Folge (D124). <see cref="ThemeUrl"/> (D125):
/// signierte Titelmusik des Films bzw. der Serie (auch für Staffeln und Episoden), leer ohne Datei oder wenn der Server sie
/// abgeschaltet hat. <see cref="CatalogueId"/> (D166): der Katalog-Titel eines Films bzw. einer Serie aus der externen ID des
/// Katalog-Anbieters, sonst <c>null</c>; Clients bauen ihn nie selbst. <see cref="AddedAtProvider"/>: Addon-ID bei Quelle
/// <c>provider</c> (Admin-Feld).
/// </summary>
public sealed record ItemView(
    Guid Id,
    Guid LibraryId,
    Guid? ParentId,
    ItemKind Kind,
    string Title,
    string SortTitle,
    string? OriginalTitle,
    int? Year,
    int? IndexNumber,
    int? ParentIndexNumber,
    DateTimeOffset AddedAt,
    AddedAtSource? AddedAtSource,
    string? AddedAtProvider,
    DateTimeOffset UpdatedAt,
    DateOnly? ReleaseDate,
    string? Summary,
    int? Rating,
    string? ContentRating,
    int? AgeRating,
    int? EffectiveAgeRating,
    long? RuntimeSeconds,
    DateTimeOffset? RemovedAt,
    DateTimeOffset? ReactivatedAt,
    IReadOnlyDictionary<string, string> ExternalIds,
    CatalogueId? CatalogueId,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Collections,
    IReadOnlyList<ItemCreditView>? Credits,
    IReadOnlyList<ItemImageView> Images,
    IReadOnlyList<MediaVersionView> Versions,
    UserStateView UserState,
    IReadOnlyList<string>? LockedFields,
    string? EpisodeOrdering,
    long Version,
    CleanupBadge? Cleanup = null,
    string? ThemeUrl = null);

/// <summary>Seite der Admin-Liste „Ungematcht“ (<c>GET /libraries/{id}/unmatched</c>), volle Items.</summary>
public sealed record ItemPage(IReadOnlyList<ItemView> Items, string? NextCursor);

/// <summary>
/// Ein Item in Listen (<c>GET /items</c>, <c>/items/{id}/children</c>, <c>/home</c>, <c>/search</c>, M2 Welle 0b):
/// Poster (sonst Vorschaubild), bei Staffel und Episode die Serie, der Benutzerstatus. <see cref="RuntimeSeconds"/> in jeder
/// Karte (D81, M-10: Fortschrittsbalken, „Weiterschauen“): <c>Item.Runtime</c>, sonst die längste Dauer seiner Versionen.
/// </summary>
public sealed record ItemCard(
    Guid Id,
    Guid LibraryId,
    ItemKind Kind,
    string Title,
    int? Year,
    int? IndexNumber,
    int? ParentIndexNumber,
    Guid? ShowId,
    string? ShowTitle,
    ItemImageView? Poster,
    UserStateView UserState,
    long? RuntimeSeconds = null,
    DateTimeOffset? DeleteAt = null);

public sealed record ItemCardPage(IReadOnlyList<ItemCard> Items, string? NextCursor);

/// <summary>
/// Guide details of a visible item (<see cref="ItemService.GuideDetailsAsync"/>, plan <c>m6-iptv</c>): <see cref="ShowTitle"/>
/// only for a season or episode whose show the viewer sees, <see cref="Season"/> and <see cref="Episode"/> from the parent
/// and own index numbers, <see cref="Overview"/> the summary.
/// </summary>
public sealed record ItemGuideDetails(Guid Id, ItemKind Kind, string Title, string? ShowTitle, int? Season, int? Episode, int? Year, string? Overview);

/// <summary>
/// Sortierung von <c>GET /items</c> (<c>ItemQueries</c>): <see cref="Title"/> auf <c>Item.SortKey</c>, <see cref="UserRating"/>
/// = eigene Bewertung. Keyset über (Wert, Id), Items ohne Wert in beiden Richtungen zuletzt.
/// </summary>
public enum ItemSort
{
    Title,
    AddedAt,
    Year,
    Rating,
    UserRating,
    ReleaseDate,

    /// <summary>Zeitpunkt, zu dem der Aufrufer das Item auf die Merkliste gesetzt hat (D127), ohne Eintrag zuletzt.</summary>
    WatchlistAddedAt,
}

/// <summary>
/// Filter für <c>GET /items</c> und <c>GET /items/facets</c> (Signatur seit M2 Welle 0b, Umsetzung <c>ItemQueries</c>,
/// Plan <c>m2-browse</c>). <see cref="Watched"/> aus dem eigenen Status (Serie und Staffel: keine ungesehene sichtbare
/// Episode), <see cref="Resolution"/> <c>sd|hd|uhd</c> aus der höchsten Version (<see cref="ItemResolutions"/>),
/// <see cref="StartAt"/> Buchstabe der A–Z-Leiste (<c>A</c> bis <c>Z</c>, <c>#</c>) als Keyset-Anfang, nur mit
/// <see cref="ItemSort.Title"/>. <see cref="Favorite"/> und <see cref="Watchlist"/> aus dem eigenen Status, nur das Item
/// selbst (D127, Seiten „Favoriten“ und „Merkliste“). <see cref="PersonIds"/> (D155): titles credited with every listed
/// person, in <see cref="Role"/> (<c>cast</c>, <c>director</c>, none = either). <see cref="CollectionId"/>: members of a
/// collection the viewer sees. <see cref="FacetScope"/> only for facets: <see cref="ItemFacetScope.Rules"/> lists TMDB/NFO and
/// shared collections only (rule editor suggestions, D155 (s)). <see cref="UpdatedSince"/>: delta filter
/// (<see cref="ItemQueries.ChangedSince"/>, D157); <see cref="Ids"/>: only these items (at most <see cref="ItemService.MaxLimit"/>).
/// <see cref="TopLevel"/>: only the listed top-level kinds (<see cref="ItemKindSets.ListedTopLevel"/>), together with <see cref="Kind"/> both apply.
/// </summary>
public sealed record ItemQuery(
    Guid? LibraryId,
    ItemKind? Kind,
    Guid? ParentId,
    string? Genre,
    DateTimeOffset? UpdatedSince,
    bool IncludeRemoved,
    string? Cursor,
    int? Limit,
    int? YearFrom = null,
    int? YearTo = null,
    bool? Watched = null,
    string? Resolution = null,
    ItemSort Sort = ItemSort.Title,
    bool Desc = false,
    string? StartAt = null,
    bool? Favorite = null,
    bool? Watchlist = null,
    IReadOnlyList<Guid>? PersonIds = null,
    string? Role = null,
    Guid? CollectionId = null,
    ItemFacetScope FacetScope = ItemFacetScope.Grid,
    IReadOnlyList<Guid>? Ids = null,
    bool TopLevel = false);

/// <summary>Which collections <c>GET /items/facets</c> lists (D155 (s)).</summary>
public enum ItemFacetScope
{
    /// <summary>TMDB/NFO collections, shared ones and the viewer's own personal ones.</summary>
    Grid,

    /// <summary>TMDB/NFO and shared collections: the ones deletion rules act on.</summary>
    Rules,
}

/// <summary>Anzahl je Wert für die Filter der Rasterseite (<c>GET /items/facets</c>, <c>ItemQueries.FacetsAsync</c>).</summary>
public sealed record FacetCount(string Value, int Count);

public sealed record ItemFacets(
    int Total,
    IReadOnlyList<FacetCount> Genres,
    IReadOnlyList<FacetCount> Years,
    IReadOnlyList<FacetCount> Letters,
    IReadOnlyList<FacetCount> Tags,
    IReadOnlyList<FacetCount> Collections);

/// <summary>
/// <c>PATCH /items/{id}</c>: gesetzte Felder werden fest (<see cref="LockedFields"/>), <see cref="Unlock"/> gibt Felder
/// wieder frei. <see cref="EpisodeOrdering"/> nur bei Serien, leer = Ordnung der Bibliothek (D48).
/// </summary>
public sealed record ItemPatch(
    string? Title,
    string? SortTitle,
    string? OriginalTitle,
    int? Year,
    DateOnly? ReleaseDate,
    string? Summary,
    int? Rating,
    string? ContentRating,
    IReadOnlyList<string>? Genres,
    IReadOnlyList<string>? Tags,
    string? EpisodeOrdering,
    IReadOnlyList<string>? Unlock,
    long? Version);

/// <summary>Fix-Match: die richtige externe ID (<c>tmdb</c>, <c>imdb</c> oder <c>tvdb</c>).</summary>
public sealed record ItemMatchInput(string? Provider, string? Value);

/// <summary>
/// Ein Kandidat für den Fix-Match (D64). Übernommen wird er per <c>POST /items/{id}/match</c> mit <see cref="Provider"/> und
/// <see cref="Id"/>. <see cref="PosterUrl"/> (D120) relativ zu <c>Http:BaseUrl</c>, signiert wie Bild-URLs, leer ohne Poster.
/// </summary>
public sealed record MatchCandidate(string Provider, string Id, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterUrl = null);

/// <summary>An item answer: the value, or a failure with its status, code, English message (the <c>title</c>), server text and fields (D173).</summary>
public sealed record ItemResult<T>(T? Value, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ItemResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static ItemResult<T> Fail(int status, string code, string message, ProblemText? text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, message, text, fields);

    /// <summary>The same failure as <paramref name="failure"/> for another value type.</summary>
    public static ItemResult<T> Fail(IProblemOutcome failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(default, failure.Status, failure.Code, failure.Message, failure.Text, failure.Fields);
    }
}

/// <summary>
/// Items lesen und bearbeiten (ARCHITECTURE §7 „Items“): Liste mit Cursor, Kinder, Metadaten-Editor, Refresh, Fix-Match,
/// harte Löschung, Liste „Ungematcht“. Lesen für alle angemeldeten User: Admins sehen alles (auch entfernte Items mit
/// <c>includeRemoved</c>), User nur über <c>db.VisibleItemsFor(viewer)</c> (M2 Welle 0b). Schreibende Anfragen auf Items einer Bibliothek mit <c>DeletingAt</c> → 409 <c>library.deleting</c> (D53).
/// </summary>
public sealed partial class ItemService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    CandidatePosters posters,
    IJobScheduler scheduler,
    IItemPurger purger,
    IEventBus events,
    IMediaUrlSigner signer,
    ILibraryTypeRegistry libraryTypes,
    IItemKinds kinds,
    IEnumerable<ISettingsValidator> validators,
    IMetadataProviderRegistry providerRegistry,
    IMetadataProviders providers,
    IProviderSnapshots snapshots,
    ICatalogueProviderRegistry catalogues,
    IEnumerable<ICoreSettingsImpact> coreImpacts,
    AgeRatingTables ageRatings,
    IItemVisibilityCache visibility,
    IItemCleanupInfo cleanup,
    Themes.ThemeService themes,
    People.PersonPhotoService photos,
    TimeProvider time)
{
    public const int MaxCandidates = 20;
    public const int MaxCandidateQueryLength = 200;
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;
    public const string LibraryDeletingCode = "library.deleting";
    public const string LibraryNotFoundCode = "library.not_found";
    public const string ConflictCode = "item.conflict";
    public const string CursorInvalidCode = "item.cursor_invalid";

    /// <summary>
    /// Sicht des Aufrufers: Admins ohne Grenzen, User aus dem Sichtbarkeits-Cache (unbekannt → <c>null</c>).
    /// <paramref name="isAdmin"/> comes from the principal; without it a DB admin gets the non-admin view (API key, D138).
    /// </summary>
    public async ValueTask<ItemViewer?> ViewerAsync(Guid userId, bool isAdmin, CancellationToken cancellationToken) =>
        isAdmin ? ItemViewer.Admin(userId) : await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Items, die der Aufrufer lesen darf: Admins alle (entfernte nur mit <paramref name="includeRemoved"/>), User über den Filter.
    /// Items of a kind no library type registers are inert and never readable (D165).
    /// </summary>
    private IQueryable<Item> Readable(SnugshelfDbContext db, ItemViewer viewer, bool includeRemoved)
    {
        var registered = kinds.All;
        if (!viewer.IsAdmin)
            return db.VisibleItemsFor(viewer).Where(i => registered.Contains(i.Kind));
        var items = db.Items.AsNoTracking().Where(i => registered.Contains(i.Kind));
        return includeRemoved ? items : items.Where(i => i.RemovedAt == null);
    }

    public async Task<ItemResult<ItemCardPage>> ListAsync(ItemViewer viewer, ItemQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(query);
        if (ItemQueries.Validate(query) is { } invalid)
            return ItemResult<ItemCardPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, invalid.Message, invalid.Text);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await ResetRequiredAsync(db, viewer, query.UpdatedSince, cancellationToken).ConfigureAwait(false))
            return ItemResult<ItemCardPage>.Fail(StatusCodes.Status410Gone, SyncResetRequiredCode, SyncResetRequiredMessage);
        var found = await PageAsync(db, viewer, query, null, cancellationToken).ConfigureAwait(false);
        if (found.Page is not { } page)
            return ItemResult<ItemCardPage>.Fail(StatusCodes.Status400BadRequest, CursorInvalidCode, "The cursor is not valid.");
        var cards = await CardsAsync(db, viewer, page, cancellationToken).ConfigureAwait(false);
        return new ItemResult<ItemCardPage>(new ItemCardPage(cards, found.Next), StatusCodes.Status200OK);
    }

    /// <summary>Facetten der Rasterseite über dieselben Filter wie <see cref="ListAsync"/> (ohne Cursor, Sortierung, <c>startAt</c>).</summary>
    public async Task<ItemResult<ItemFacets>> FacetsAsync(ItemViewer viewer, ItemQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(query);
        if (ItemQueries.Validate(query with { StartAt = null }) is { } invalid)
            return ItemResult<ItemFacets>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, invalid.Message, invalid.Text);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var filtered = await ItemQueries.FilterAsync(db, kinds, viewer, Readable(db, viewer, viewer.IsAdmin && query.IncludeRemoved), query, cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<ItemFacets>(await ItemQueries.FacetsAsync(db, kinds, viewer, filtered, query, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    private async Task<(List<Item>? Page, string? Next)> PageAsync(
        SnugshelfDbContext db, ItemViewer viewer, ItemQuery query, IReadOnlyList<string>? unmatchedOnly, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(query.Limit ?? DefaultLimit, 1, MaxLimit);
        var items = await ItemQueries.FilterAsync(db, kinds, viewer, Readable(db, viewer, viewer.IsAdmin && query.IncludeRemoved), query, cancellationToken)
            .ConfigureAwait(false);
        if (query.UpdatedSince is { } since)
            items = ItemQueries.ChangedSince(db, kinds, viewer, items, db.Items.AsNoTracking(), since);
        if (unmatchedOnly is not null)
        {
            var identity = unmatchedOnly.ToList();
            items = items.Where(i => i.ParentId == null && !db.ExternalIds.Any(e => e.ItemId == i.Id && identity.Contains(e.Provider)));
        }
        return await ItemQueries.PageAsync(db, viewer, items, query, limit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ItemResult<ItemPage>> UnmatchedAsync(Guid userId, Guid libraryId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId).Select(l => new { l.Type, l.Settings })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (library is null)
            return ItemResult<ItemPage>.Fail(StatusCodes.Status404NotFound, LibraryNotFoundCode, "Library not found.",
                ProblemText.Of("problems.library.not_found.items_unmatched"));
        var viewer = ItemViewer.Admin(userId);
        // Unmatched (D169 (4)): no external id of an identity key of a registered provider in the library's effective list.
        var identity = providerRegistry.IdentityKeys(library.Type, Parse(library.Settings));
        var found = await PageAsync(db, viewer, new ItemQuery(libraryId, null, null, null, null, false, cursor, limit), identity, cancellationToken)
            .ConfigureAwait(false);
        if (found.Page is not { } page)
            return ItemResult<ItemPage>.Fail(StatusCodes.Status400BadRequest, CursorInvalidCode, "The cursor is not valid.");
        var views = await ViewsAsync(db, viewer, page, withCredits: false, cancellationToken).ConfigureAwait(false);
        return new ItemResult<ItemPage>(new ItemPage(views, found.Next), StatusCodes.Status200OK);
    }

    public async Task<ItemView?> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await Readable(db, viewer, includeRemoved: true).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return item is null ? null : (await ViewsAsync(db, viewer, [item], withCredits: true, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// Kinder eines Items (Staffeln, Episoden), nach Nummer. Entfernte nur für Admins mit <paramref name="includeRemoved"/>.
    /// <paramref name="updatedSince"/>: only children whose card may have changed (<see cref="ItemQueries.ChangedSince"/>), 410 like
    /// <see cref="ListAsync"/>; unknown or hidden parent 404.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<ItemCard>>> ChildrenAsync(ItemViewer viewer, Guid id, bool includeRemoved, DateTimeOffset? updatedSince,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Reset first: an access change that hides the parent must still tell the walk to restart.
        if (await ResetRequiredAsync(db, viewer, updatedSince, cancellationToken).ConfigureAwait(false))
            return ItemResult<IReadOnlyList<ItemCard>>.Fail(StatusCodes.Status410Gone, SyncResetRequiredCode, SyncResetRequiredMessage);
        if (!await Readable(db, viewer, includeRemoved: true).AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false))
            return ItemResult<IReadOnlyList<ItemCard>>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        var children = Readable(db, viewer, viewer.IsAdmin && includeRemoved).Where(i => i.ParentId == id);
        if (updatedSince is { } since)
            children = ItemQueries.ChangedSince(db, kinds, viewer, children, db.Items.AsNoTracking(), since);
        var ordered = await children.OrderBy(i => i.IndexNumber).ThenBy(i => i.SortKey).ThenBy(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ItemResult<IReadOnlyList<ItemCard>>(await CardsAsync(db, viewer, ordered, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    /// <summary>Karten in der Reihenfolge von <paramref name="itemIds"/>, nur sichtbare (für <c>/home</c> und <c>/search</c> im Host).</summary>
    public async Task<IReadOnlyList<ItemCard>> CardsAsync(ItemViewer viewer, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ids = itemIds.Distinct().ToList();
        var found = (await Readable(db, viewer, includeRemoved: false).Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(i => i.Id);
        var ordered = ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
        return await CardsAsync(db, viewer, ordered, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Guide details of the visible items among <paramref name="itemIds"/> (IPTV XMLTV, plan <c>m6-iptv</c>), unordered;
    /// hidden, removed and unknown ids give nothing. Chunks of <see cref="MaxLimit"/> ids with at most three queries each:
    /// the items, their parents and the shows above seasons, read like the show of <see cref="CardsAsync(ItemViewer, IReadOnlyList{Guid}, CancellationToken)"/>.
    /// </summary>
    public async Task<IReadOnlyList<ItemGuideDetails>> GuideDetailsAsync(ItemViewer viewer, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new List<ItemGuideDetails>();
        if (itemIds.Count == 0)
            return result;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in itemIds.Distinct().Chunk(MaxLimit))
        {
            var items = await Readable(db, viewer, includeRemoved: false).Where(i => chunk.Contains(i.Id))
                .Select(i => new { i.Id, i.Kind, i.Title, i.ParentId, i.ParentIndexNumber, i.IndexNumber, i.Year, i.Summary })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var rows = await ShowRowsAsync(db, viewer, items.Where(i => BelowSeries(i.Kind)).Select(i => i.ParentId), cancellationToken).ConfigureAwait(false);
            result.AddRange(items.Select(i =>
            {
                var entry = kinds.Is(i.Kind, ItemKindRole.SeriesEntry);
                return new ItemGuideDetails(i.Id, i.Kind, i.Title, BelowSeries(i.Kind) ? ShowOf(rows, i.ParentId)?.Title : null,
                    entry ? i.ParentIndexNumber : null, entry ? i.IndexNumber : null, i.Year, i.Summary);
            }));
        }
        return result;
    }

    public async Task<ItemResult<ItemView>> PatchAsync(Guid userId, Guid id, ItemPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return ItemResult<ItemView>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        var library = await db.Libraries.AsNoTracking().SingleAsync(l => l.Id == item.LibraryId, cancellationToken).ConfigureAwait(false);
        if (library.DeletingAt is not null)
            return ItemResult<ItemView>.Fail(StatusCodes.Status409Conflict, LibraryDeletingCode, "The library is being deleted.", LibraryDeletingText);
        if (patch.Version is { } version && version != item.Version)
            return ItemResult<ItemView>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The item was changed in the meantime.");
        if (Validate(patch) is { } invalid)
            return invalid;

        var oldExtra = Parse(item.ExtraJson);
        JsonObject? newExtra = null;
        if (patch.EpisodeOrdering is { } ordering)
        {
            newExtra = oldExtra?.DeepClone() as JsonObject ?? [];
            if (ordering.Length == 0)
                newExtra.Remove(LibrarySettingKeys.EpisodeOrdering);
            else
                newExtra[LibrarySettingKeys.EpisodeOrdering] = ordering;
            if (libraryTypes.Find(library.Type)?.ValidateItemSettings(item.Kind, newExtra) is { } refused)
                return SettingsRefusal(refused);
            foreach (var validator in validators)
            {
                if (validator.ValidateItemSettings(library, item.Kind, newExtra, oldExtra) is { } error)
                    return SettingsRefusal(error);
            }
            item.ExtraJson = newExtra.ToJsonString();
        }

        var locked = LockedFields.Read(item.LockedFields);
        foreach (var field in patch.Unlock ?? [])
            locked.Remove(field);
        void Lock(string field) => locked.Add(field);
        if (patch.Title is { } title)
        {
            item.Title = title.Trim();
            Lock(LockedFields.Title);
            if (patch.SortTitle is null && !locked.Contains(LockedFields.SortTitle))
                item.SortTitle = item.Title;
        }
        if (patch.SortTitle is { } sortTitle)
        {
            item.SortTitle = sortTitle.Trim();
            Lock(LockedFields.SortTitle);
        }
        if (patch.OriginalTitle is { } originalTitle)
        {
            item.OriginalTitle = originalTitle.Trim().Length == 0 ? null : originalTitle.Trim();
            Lock(LockedFields.OriginalTitle);
        }
        if (patch.Year is { } year)
        {
            item.Year = year;
            Lock(LockedFields.Year);
        }
        if (patch.ReleaseDate is { } releaseDate)
        {
            item.ReleaseDate = releaseDate;
            Lock(LockedFields.ReleaseDate);
        }
        if (patch.Summary is { } summary)
        {
            item.Summary = summary.Length == 0 ? null : summary;
            Lock(LockedFields.Summary);
        }
        if (patch.Rating is { } rating)
        {
            item.Rating = rating;
            Lock(LockedFields.Rating);
        }
        if (patch.ContentRating is { } contentRating)
        {
            item.ContentRating = contentRating.Trim().Length == 0 ? null : contentRating.Trim();
            Lock(LockedFields.ContentRating);
        }
        List<Guid> visibilityChanged = patch.ContentRating is null ? [] : await ApplyAgeRatingAsync(db, item, library, cancellationToken).ConfigureAwait(false);
        if (patch.Genres is { } genres)
        {
            await MetadataLinks.SetGenresAsync(db, item.Id, genres, cancellationToken).ConfigureAwait(false);
            Lock(LockedFields.Genres);
        }
        if (patch.Tags is { } tags)
        {
            await MetadataLinks.SetTagsAsync(db, item.Id, tags, cancellationToken).ConfigureAwait(false);
            Lock(LockedFields.Tags);
        }
        item.LockedFields = LockedFields.Write(locked);
        item.UpdatedAt = time.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ItemResult<ItemView>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The item was changed in the meantime.");
        }
        if (visibilityChanged.Count > 0)
            visibility.InvalidateItems(visibilityChanged);
        // Erst nach dem Commit (ein gescheitertes Speichern endet oben): Client-Event `item` für offene Detailseiten und Raster
        // (Plan m2-metadata-editor). Nachkommen mit neuer Altersfreigabe gehören dazu, sie können sichtbar oder verborgen werden.
        events.Publish(new ItemsChanged(item.LibraryId, [item.Id, .. visibilityChanged.Where(changed => changed != item.Id)]));

        // D48: Die Ordnung je Serie betrifft die Identität, erst der Refresh ordnet die Episoden neu zu, dann das Event.
        // D169 (4): the core ordering key counts for every type, next to the type's own impact.
        if (newExtra is not null
            && (libraryTypes.Find(library.Type)?.ItemSettingsAffectIdentity(oldExtra, newExtra) == IdentityImpact.RefreshThenRematch
                || coreImpacts.Any(c => c.Of(library.Type, oldExtra, newExtra).Identity == IdentityImpact.RefreshThenRematch)))
        {
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, item.Id,
                new MetadataRefreshJobParameters(OrderingChanged: true)), cancellationToken).ConfigureAwait(false);
        }
        var view = (await ViewsAsync(db, ItemViewer.Admin(userId), [item], withCredits: true, cancellationToken).ConfigureAwait(false))[0];
        return new ItemResult<ItemView>(view, StatusCodes.Status200OK);
    }

    public async Task<ItemResult<JobEnqueueResult>> RefreshAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await WritableAsync(id, cancellationToken).ConfigureAwait(false) is { } error)
            return ItemResult<JobEnqueueResult>.Fail(error);
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, id, new MetadataRefreshJobParameters()), cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<JobEnqueueResult>(job, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// Fix-match (D169 (7)): replaces the external ids by the given one, locks them and reports <c>ItemIdentityChanged</c>
    /// after the commit. <paramref name="input"/> names a registered provider of the library's effective list or one of its
    /// identity keys, its value must pass the provider's <c>IsValidId</c> (400 <c>item.match_invalid</c>); without an active
    /// provider for the item 409 <c>metadata.no_provider</c>. A refresh then fetches the data for the new id (adds missing ids,
    /// replaces none) and merges with a removed or missing item of the same id (D67). A merged-away item answers 404.
    /// </summary>
    public async Task<ItemResult<JobEnqueueResult>> MatchAsync(Guid id, ItemMatchInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var provider = input.Provider?.Trim().ToLowerInvariant();
        var value = input.Value?.Trim();
        if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(value))
            return MatchInvalid<JobEnqueueResult>("Name a provider and a value.", ProblemText.Of("problems.item.match_invalid.value_required"));
        if (await WritableAsync(id, cancellationToken).ConfigureAwait(false) is { } error)
            return ItemResult<JobEnqueueResult>.Fail(error);
        if (await MatchTargetAsync(id, cancellationToken).ConfigureAwait(false) is not { } target)
            return ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        if (target.Refusal is { } refusal)
            return ItemResult<JobEnqueueResult>.Fail(refusal);
        var owner = target.Serving.FirstOrDefault(p => p.Id == provider || p.IdentityKeys.Contains(provider, StringComparer.Ordinal));
        if (owner is null || providers.Find(owner.Id) is not { } contract || !ValidId(contract, provider, value))
        {
            var choices = string.Join(", ", target.Serving.SelectMany(p => p.IdentityKeys.Prepend(p.Id)).Distinct(StringComparer.Ordinal));
            return MatchInvalid<JobEnqueueResult>($"Provider must be one of {choices} with a valid id.",
                ProblemText.Of("problems.item.match_invalid.provider_choices", ("choices", choices)));
        }

        Guid libraryId;
        bool changed;
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            // Ein Refresh kann das Item seit WritableAsync zusammengeführt haben (D67 Punkt 8).
            var item = await db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
            if (item is null)
                return ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
            libraryId = item.LibraryId;
            var before = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == id)
                .ToDictionaryAsync(e => e.Provider, e => e.Value, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
            changed = await MetadataLinks.SetExternalIdsAsync(db, id, before, new Dictionary<string, string> { [provider] = value }, cancellationToken)
                .ConfigureAwait(false);
            var locked = LockedFields.Read(item.LockedFields);
            locked.Add(LockedFields.ExternalIds);
            item.LockedFields = LockedFields.Write(locked);
            item.UpdatedAt = time.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Weggeführt zwischen Lesen und Speichern → 404, sonst ein anderer Schreiber → 409 (D67 Punkt 8).
            await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await check.Items.AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false)
                ? ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The item was changed in the meantime.")
                : ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        }
        if (changed)
            events.Publish(new ItemIdentityChanged(libraryId, [id]));
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, id, new MetadataRefreshJobParameters()), cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<JobEnqueueResult>(job, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// <c>GET /items/{id}/match/candidates</c> (D64, D169 (7)): the search of <paramref name="provider"/>, default the first
    /// searching active provider of the library's effective list; without a search text by title and year of the item, in
    /// the library's language. 400 <c>item.match_invalid</c> for a provider outside the list or without search, 409
    /// <c>metadata.no_provider</c> without an active searching provider, 503 <c>metadata.provider_unavailable</c> on an outage.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<MatchCandidate>>> MatchCandidatesAsync(
        Guid id, Guid userId, string? query, int? year, string? provider, CancellationToken cancellationToken)
    {
        if (query is { Length: > MaxCandidateQueryLength } || year is < 1800 or > 2200)
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid,
                $"query has at most {MaxCandidateQueryLength} characters, year is 1800 to 2200.",
                ProblemText.Of("problems.item.field_invalid.candidate_search", ("max", MaxCandidateQueryLength), ("firstYear", 1800), ("lastYear", 2200)));
        if (await MatchTargetAsync(id, cancellationToken).ConfigureAwait(false) is not { } target)
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        if (target.Refusal is { } refusal)
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(refusal);
        MetadataProviderInfo? chosen;
        if (string.IsNullOrWhiteSpace(provider))
        {
            chosen = target.Serving.FirstOrDefault(p => p.SupportsSearch && target.Snapshot.IsMetadataActive(p.Id));
            if (chosen is null)
                return NoProvider<IReadOnlyList<MatchCandidate>>();
        }
        else
        {
            chosen = target.Serving.FirstOrDefault(p => p.Id == provider.Trim() && p.SupportsSearch);
            if (chosen is null)
                return MatchInvalid<IReadOnlyList<MatchCandidate>>($"Provider '{provider.Trim()}' is no searching provider of the library.",
                    ProblemText.Of("problems.item.match_invalid.provider_not_searching", ("provider", provider.Trim())));
            if (!target.Snapshot.IsMetadataActive(chosen.Id))
                return NoProvider<IReadOnlyList<MatchCandidate>>();
        }
        if (providers.Find(chosen.Id) is not { } contract)
            return NoProvider<IReadOnlyList<MatchCandidate>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var serverLanguage = await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false);
        var generation = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration).SingleAsync(cancellationToken).ConfigureAwait(false);
        var text = string.IsNullOrWhiteSpace(query) ? target.Title : query.Trim();
        var wantedYear = string.IsNullOrWhiteSpace(query) ? year ?? target.Year : year;
        try
        {
            var found = await contract.SearchAsync(new MetadataSearch
            {
                Kind = target.Kind.Value,
                Text = text,
                Year = wantedYear,
                Language = LibrarySettingKeys.LanguageOf(target.Settings, serverLanguage),
                Limit = MaxCandidates,
            }, cancellationToken).ConfigureAwait(false);
            return new ItemResult<IReadOnlyList<MatchCandidate>>(
                [.. found.OfType<MetadataCandidate>().Where(c => !string.IsNullOrEmpty(c.Key) && !string.IsNullOrEmpty(c.Title)).Take(MaxCandidates)
                    .Select(c => new MatchCandidate(chosen.Id, c.Key, c.Title, c.OriginalTitle, c.Year, c.Summary,
                        posters.UrlFor(userId, generation, chosen.Id, ProviderImageKeys.StoredOf(chosen.Id, c.PosterKey))))],
                StatusCodes.Status200OK);
        }
        catch (ProviderUnavailableException)
        {
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice,
                $"Metadata provider {chosen.Id} is not reachable.", ProblemText.Of("problems.metadata.provider_unavailable.named", ("provider", chosen.Id)));
        }
    }

    /// <summary>What a fix-match needs of an item: kind, title, library settings, the providers serving it and the activity snapshot.</summary>
    private sealed record MatchTarget(
        ItemKind Kind, string Title, int? Year, JsonObject? Settings, IReadOnlyList<MetadataProviderInfo> Serving, ProviderSnapshot Snapshot,
        ItemResult<object>? Refusal);

    /// <summary>
    /// The item's match target: <c>null</c> when it does not exist. Refused with 400 for seasons, episodes and kinds no
    /// provider of the list serves, with 409 <c>metadata.no_provider</c> when none of them is active (D169 (5)) or
    /// registered at this start.
    /// </summary>
    private async Task<MatchTarget?> MatchTargetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.Items.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { i.Kind, i.Title, i.Year, Library = db.Libraries.Where(l => l.Id == i.LibraryId).Select(l => new { l.Type, l.Settings }).Single() })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;
        var settings = Parse(row.Library.Settings);
        var serving = providerRegistry.EffectiveList(row.Library.Type, settings).Where(p => p.Serves(row.Kind.Value)).ToList();
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        ItemResult<object>? refusal = null;
        // A first-party provider that is off is not registered after a restart: the library has a provider, none is active.
        var absent = serving.Count == 0 && providerRegistry.AbsentReserved(row.Library.Type, settings).Count > 0;
        if (kinds.RoleOf(row.Kind) is not { } role || !role.IsTopLevel() || (serving.Count == 0 && !absent))
            refusal = ItemResult<object>.Fail(StatusCodes.Status400BadRequest, ItemErrors.MatchInvalid, "No metadata provider of the library matches this item.",
                ProblemText.Of("problems.item.match_invalid.no_matching_provider"));
        else if (!serving.Any(p => snapshot.IsMetadataActive(p.Id)))
            refusal = ItemResult<object>.Fail(StatusCodes.Status409Conflict, ItemErrors.NoProvider, "No metadata provider of the library is active.");
        return new MatchTarget(row.Kind, row.Title, row.Year, settings, serving, snapshot, refusal);
    }

    private static bool ValidId(IMetadataProvider provider, string key, string value) =>
        value.Length <= ExternalId.MaxValueLength && (provider.IdentityKeys.Contains(key, StringComparer.Ordinal)
            ? provider.IsValidId(key, value)
            : ProviderRules.IsValidExternalId(value));

    private static ItemResult<T> MatchInvalid<T>(string message, ProblemText text) =>
        ItemResult<T>.Fail(StatusCodes.Status400BadRequest, ItemErrors.MatchInvalid, message, text);

    private static ItemResult<T> NoProvider<T>() =>
        ItemResult<T>.Fail(StatusCodes.Status409Conflict, ItemErrors.NoProvider, "No searching metadata provider of the library is active.",
            ProblemText.Of("problems.metadata.no_provider.searching"));

    /// <summary><c>DELETE /items/{id}?purge=true</c> (D53): synchron prüfen, dann Job <c>item-purge</c>.</summary>
    public async Task<ItemResult<JobEnqueueResult>> PurgeAsync(Guid id, bool purge, Guid actorId, CancellationToken cancellationToken)
    {
        if (!purge)
            return ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status400BadRequest, ItemErrors.PurgeRequired,
                "Items are never deleted, only purged with purge=true (removed items only).");
        if (await purger.CheckItemAsync(id, cancellationToken).ConfigureAwait(false) is { } refusal)
            return ItemResult<JobEnqueueResult>.Fail(refusal);
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ItemPurge, JobTargetTypes.Item, id, new ItemPurgeJobParameters(actorId)), cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<JobEnqueueResult>(job, StatusCodes.Status202Accepted);
    }

    private async Task<ItemResult<object>?> WritableAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.Items.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { Deleting = db.Libraries.Any(l => l.Id == i.LibraryId && l.DeletingAt != null) })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (state is null)
            return ItemResult<object>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        return state.Deleting ? ItemResult<object>.Fail(StatusCodes.Status409Conflict, LibraryDeletingCode, "The library is being deleted.", LibraryDeletingText) : null;
    }

    private static readonly ProblemText LibraryDeletingText = ProblemText.Of("problems.library.deleting.items_admin");

    /// <summary>
    /// A refused item setting answers its code and text; its field becomes the <see cref="ItemPatch"/> property the setting
    /// comes from (D173 "Settings fields"), a key no property sets is left out.
    /// </summary>
    private static ItemResult<ItemView> SettingsRefusal(SettingsError error)
    {
        IReadOnlyList<ProblemField>? fields = error.Field is { Name: LibrarySettingKeys.EpisodeOrdering } field
            ? [field with { Name = EpisodeOrderingField }]
            : null;
        return ItemResult<ItemView>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message, error.Text, fields);
    }

    private const string EpisodeOrderingField = "episodeOrdering";

    /// <summary>Every invalid field of <paramref name="patch"/> as <c>errors[&lt;property&gt;]</c>, the first one as the message and text.</summary>
    private static ItemResult<ItemView>? Validate(ItemPatch patch)
    {
        var failures = new List<(string Field, string Message, ProblemText Text)>();
        if (patch.Title is { } title && title.Trim().Length is 0 or > Item.MaxTitleLength)
            failures.Add(("title", $"The title needs 1 to {Item.MaxTitleLength} characters.",
                ProblemText.Of("problems.item.field_invalid.title_length", ("max", Item.MaxTitleLength))));
        if (patch.SortTitle is { } sort && sort.Trim().Length is 0 or > Item.MaxTitleLength)
            failures.Add(("sortTitle", $"The sort title needs 1 to {Item.MaxTitleLength} characters.",
                ProblemText.Of("problems.item.field_invalid.sort_title_length", ("max", Item.MaxTitleLength))));
        if (patch.OriginalTitle is { Length: > Item.MaxTitleLength })
            failures.Add(("originalTitle", "The original title is too long.",
                ProblemText.Of("problems.item.field_invalid.original_title_length", ("max", Item.MaxTitleLength))));
        if (patch.Year is < MinYear or > MaxYear)
            failures.Add(("year", "The year is out of range.", ProblemText.Of("problems.item.field_invalid.year_range", ("min", MinYear), ("max", MaxYear))));
        if (patch.Rating is < 0 or > MaxRating)
            failures.Add(("rating", "The rating is 0 to 100.", ProblemText.Of("problems.item.field_invalid.rating_range", ("max", MaxRating))));
        if (patch.Summary is { Length: > MaxSummaryLength })
            failures.Add(("summary", "The summary is too long.", ProblemText.Of("problems.item.field_invalid.summary_length", ("max", MaxSummaryLength))));
        if (patch.ContentRating is { Length: > MaxContentRatingLength })
            failures.Add(("contentRating", "The content rating is too long.",
                ProblemText.Of("problems.item.field_invalid.content_rating_length", ("max", MaxContentRatingLength))));
        if (patch.Unlock?.FirstOrDefault(f => !LockedFields.All.Contains(f)) is { } unknown)
            failures.Add(("unlock", $"Unknown field '{unknown}', use one of: {string.Join(", ", LockedFields.All)}.",
                ProblemText.Of("problems.item.field_invalid.unlock_unknown", ("value", unknown), ("allowed", string.Join(", ", LockedFields.All)))));
        if (failures.Count == 0)
            return null;
        var first = failures[0];
        return ItemResult<ItemView>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, first.Message, first.Text,
            [.. failures.Select(f => new ProblemField(f.Field, f.Text))]);
    }

    private const int MinYear = 1800;
    private const int MaxYear = 2200;
    private const int MaxRating = 100;
    private const int MaxSummaryLength = 20000;
    private const int MaxContentRatingLength = 64;

    private sealed record ParentRow(Guid Id, ItemKind Kind, string Title, Guid? ParentId);

    private async Task<List<ItemCard>> CardsAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<Item> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return [];
        var ids = items.Select(i => i.Id).ToList();
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var states = await UserStates.LoadAsync(db, kinds, viewer, items, cancellationToken).ConfigureAwait(false);
        var badges = await cleanup.GetAsync(viewer, ids, cancellationToken).ConfigureAwait(false);
        var images = (await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.ItemId) && (i.Kind == ImageKind.Poster || i.Kind == ImageKind.Thumb))
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(i => i.ItemId);

        // Serie zu Staffel (Eltern) und Episode (Großeltern), nur wenn der Aufrufer sie sieht.
        var rows = await ShowRowsAsync(db, viewer, items.Where(i => BelowSeries(i.Kind)).Select(i => i.ParentId), cancellationToken).ConfigureAwait(false);
        // Laufzeit ohne Metadaten: längste Dauer der Versionen (D81, M-10).
        var withoutRuntime = items.Where(i => i.Runtime is null && kinds.Has(i.Kind, ItemKindFlags.Progress)).Select(i => i.Id).ToList();
        var versionRuntimes = new Dictionary<Guid, TimeSpan>();
        if (withoutRuntime.Count > 0)
        {
            var versions = await db.MediaVersions.AsNoTracking().Where(v => withoutRuntime.Contains(v.ItemId) && v.RemovedAt == null && v.Runtime != null)
                .Select(v => new { v.ItemId, v.Runtime }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var version in versions)
            {
                if (!versionRuntimes.TryGetValue(version.ItemId, out var known) || version.Runtime!.Value > known)
                    versionRuntimes[version.ItemId] = version.Runtime!.Value;
            }
        }
        long? RuntimeSeconds(Item item) =>
            (item.Runtime ?? (versionRuntimes.TryGetValue(item.Id, out var length) ? length : null)) is { } runtime ? (long)runtime.TotalSeconds : null;
        return [.. items.Select(i =>
        {
            var poster = images[i.Id].OrderBy(x => x.Kind).FirstOrDefault();
            var show = ShowOf(rows, i.ParentId);
            return new ItemCard(i.Id, i.LibraryId, i.Kind, i.Title, i.Year, i.IndexNumber, i.ParentIndexNumber, show?.Id, show?.Title,
                poster is null ? null : new ItemImageView(poster.Id, poster.Kind, ImageUrl(viewer.UserId, generation, poster.Id), poster.BlurHash),
                states[i.Id], RuntimeSeconds(i), badges.GetValueOrDefault(i.Id)?.DeleteAt);
        })];
    }

    /// <summary>Parents (<paramref name="parentIds"/>) and the shows above seasons among them, only those the viewer sees; at most two queries.</summary>
    private async Task<Dictionary<Guid, ParentRow>> ShowRowsAsync(SnugshelfDbContext db, ItemViewer viewer, IEnumerable<Guid?> parentIds,
        CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(db, viewer, [.. parentIds.OfType<Guid>().Distinct()], cancellationToken).ConfigureAwait(false);
        var showIds = rows.Values.Where(p => kinds.Is(p.Kind, ItemKindRole.SeriesGroup) && p.ParentId is not null).Select(p => p.ParentId!.Value)
            .Where(id => !rows.ContainsKey(id)).Distinct().ToList();
        foreach (var (id, row) in await RowsAsync(db, viewer, showIds, cancellationToken).ConfigureAwait(false))
            rows[id] = row;
        return rows;
    }

    /// <summary>The show of an item with parent <paramref name="parentId"/>: the parent itself or the parent's parent, from <see cref="ShowRowsAsync"/>.</summary>
    private ParentRow? ShowOf(Dictionary<Guid, ParentRow> rows, Guid? parentId)
    {
        if (parentId is not { } id || !rows.TryGetValue(id, out var parent))
            return null;
        if (kinds.Is(parent.Kind, ItemKindRole.Series))
            return parent;
        return parent.ParentId is { } showId && rows.TryGetValue(showId, out var show) && kinds.Is(show.Kind, ItemKindRole.Series) ? show : null;
    }

    /// <summary>
    /// The catalogue title of a top-level item (D166, D169 (10)): its external id of the first registered catalogue
    /// provider it has a valid id of, <c>null</c> for seasons, episodes and items without one.
    /// </summary>
    private CatalogueId? CatalogueIdOf(ItemKind kind, IEnumerable<ExternalId> externalIds) =>
        kinds.RoleOf(kind) is { } role && role.IsTopLevel()
            ? catalogues.CatalogueIdOf(externalIds.Select(e => new KeyValuePair<string, string>(e.Provider, e.Value)))
            : null;

    /// <summary>A group or an entry: an item whose card and guide entry name the series above it.</summary>
    private bool BelowSeries(ItemKind kind) => kinds.RoleOf(kind) is ItemKindRole.SeriesGroup or ItemKindRole.SeriesEntry;

    private async Task<Dictionary<Guid, ParentRow>> RowsAsync(SnugshelfDbContext db, ItemViewer viewer, List<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? []
            : await Readable(db, viewer, includeRemoved: viewer.IsAdmin).Where(i => ids.Contains(i.Id))
                .Select(i => new ParentRow(i.Id, i.Kind, i.Title, i.ParentId)).ToDictionaryAsync(r => r.Id, cancellationToken).ConfigureAwait(false);

    private async Task<List<ItemView>> ViewsAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<Item> items, bool withCredits, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return [];
        var ids = items.Select(i => i.Id).ToList();
        var userId = viewer.UserId;
        var admin = viewer.IsAdmin;
        var generation = await TokenGenerations.OfAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var states = await UserStates.LoadAsync(db, kinds, viewer, items, cancellationToken).ConfigureAwait(false);
        var badges = await cleanup.GetAsync(viewer, ids, cancellationToken).ConfigureAwait(false);
        var externalIds = (await db.ExternalIds.AsNoTracking().Where(e => ids.Contains(e.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(e => e.ItemId);
        var genres = (await (from l in db.ItemGenres join g in db.Genres on l.GenreId equals g.Id where ids.Contains(l.ItemId) select new { l.ItemId, g.Name })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => x.Name);
        var tags = (await (from l in db.ItemTags join t in db.Tags on l.TagId equals t.Id where ids.Contains(l.ItemId) select new { l.ItemId, t.Name })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => x.Name);
        var collections = await Collections.CollectionMembers.NamesOfAsync(db, kinds, viewer, items, cancellationToken).ConfigureAwait(false);
        var images = (await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(i => i.ItemId);
        var versions = (await db.MediaVersions.AsNoTracking().Where(v => ids.Contains(v.ItemId) && v.RemovedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false))
            .OrderByDescending(v => v.Height ?? -1).ThenBy(v => v.Id)
            .ToLookup(v => v.ItemId, v => new MediaVersionView(v.Id, v.Name, v.Width, v.Height, v.VideoRange));
        var credits = withCredits ? await CreditsAsync(db, viewer, generation, items, cancellationToken).ConfigureAwait(false) : null;
        var themeUrls = await ThemeUrlsAsync(db, viewer, generation, items, cancellationToken).ConfigureAwait(false);

        return [.. items.Select(i => new ItemView(
            i.Id, i.LibraryId, i.ParentId, i.Kind, i.Title, i.SortTitle, i.OriginalTitle, i.Year, i.IndexNumber, i.ParentIndexNumber,
            i.AddedAt, admin ? i.AddedAtSource : null, admin ? i.AddedAtProvider : null, i.UpdatedAt, i.ReleaseDate, i.Summary, i.Rating, i.ContentRating,
            i.AgeRating, i.EffectiveAgeRating,
            i.Runtime is { } runtime ? (long)runtime.TotalSeconds : null, admin ? i.RemovedAt : null, admin ? i.ReactivatedAt : null,
            externalIds[i.Id].ToDictionary(e => e.Provider, e => e.Value, StringComparer.Ordinal),
            CatalogueIdOf(i.Kind, externalIds[i.Id]),
            [.. genres[i.Id].Order(StringComparer.Ordinal)],
            [.. tags[i.Id].Order(StringComparer.Ordinal)],
            [.. collections[i.Id].Order(StringComparer.Ordinal)],
            credits is null ? null : credits[i.Id],
            [.. images[i.Id].OrderBy(x => x.Kind).Select(x => new ItemImageView(x.Id, x.Kind, ImageUrl(userId, generation, x.Id), x.BlurHash))],
            [.. versions[i.Id]],
            states[i.Id],
            admin ? [.. LockedFields.Read(i.LockedFields)] : null,
            LibrarySettingKeys.ReadString(Parse(i.ExtraJson), LibrarySettingKeys.EpisodeOrdering),
            i.Version,
            badges.GetValueOrDefault(i.Id),
            themeUrls.GetValueOrDefault(i.Id)))];
    }

    /// <summary>
    /// Credits je Item nach <c>Order</c>. Bei Episoden zuerst die Darsteller der Serie (in deren Reihenfolge), dann die
    /// Gastrollen der Folge, die dort noch fehlen, dann ihr Stab (D124).
    /// </summary>
    private async Task<Dictionary<Guid, List<ItemCreditView>>> CreditsAsync(
        SnugshelfDbContext db, ItemViewer viewer, long generation, IReadOnlyList<Item> items, CancellationToken cancellationToken)
    {
        var showOf = await ShowsOfAsync(db, viewer, items.Where(i => kinds.Is(i.Kind, ItemKindRole.SeriesEntry)).ToList(), cancellationToken).ConfigureAwait(false);
        var ids = items.Select(i => i.Id).Concat(showOf.Values).Distinct().ToList();
        var rows = await (from c in db.Credits
                          join p in db.People on c.PersonId equals p.Id
                          where ids.Contains(c.ItemId)
                          orderby c.Order
                          select new { c.ItemId, c.PersonId, p.Name, p.ProviderId, p.ProfilePath, p.PhotoPath, c.Kind, c.Role })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var byItem = rows.ToLookup(r => r.ItemId, r => new ItemCreditView(r.Name, r.Kind, r.Role, r.PersonId, photos.UrlFor(viewer.UserId, generation, r.PersonId, r.ProviderId, r.ProfilePath, r.PhotoPath)));
        var result = new Dictionary<Guid, List<ItemCreditView>>();
        foreach (var item in items)
        {
            var own = byItem[item.Id].ToList();
            if (!showOf.TryGetValue(item.Id, out var showId))
            {
                result[item.Id] = own;
                continue;
            }
            var merged = byItem[showId].Where(c => c.Kind == CreditKind.Actor).ToList();
            var listed = merged.Select(c => c.PersonId).ToHashSet();
            merged.AddRange(own.Where(c => c.Kind == CreditKind.Actor && listed.Add(c.PersonId)));
            merged.AddRange(own.Where(c => c.Kind != CreditKind.Actor));
            result[item.Id] = merged;
        }
        return result;
    }

    /// <summary>Serie je Staffel bzw. Episode, nur wenn der Aufrufer sie sieht.</summary>
    private async Task<Dictionary<Guid, Guid>> ShowsOfAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<Item> items, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, Guid>();
        if (items.Count == 0)
            return result;
        var parentIds = items.Where(i => i.ParentId is not null).Select(i => i.ParentId!.Value).Distinct().ToList();
        var parents = await RowsAsync(db, viewer, parentIds, cancellationToken).ConfigureAwait(false);
        var grandIds = parents.Values.Where(p => kinds.Is(p.Kind, ItemKindRole.SeriesGroup) && p.ParentId is not null).Select(p => p.ParentId!.Value)
            .Where(id => !parents.ContainsKey(id)).Distinct().ToList();
        foreach (var (id, row) in await RowsAsync(db, viewer, grandIds, cancellationToken).ConfigureAwait(false))
            parents[id] = row;
        foreach (var item in items)
        {
            if (item.ParentId is not { } parentId || !parents.TryGetValue(parentId, out var parent))
                continue;
            if (kinds.Is(parent.Kind, ItemKindRole.Series))
                result[item.Id] = parent.Id;
            else if (parent.ParentId is { } showId && parents.TryGetValue(showId, out var show) && kinds.Is(show.Kind, ItemKindRole.Series))
                result[item.Id] = show.Id;
        }
        return result;
    }

    /// <summary>
    /// Titelmusik je Item (D125): Film und Serie die eigene, Staffel und Episode die der Serie. The URL names the variant the
    /// caller hears (D162, <see cref="ItemViewerContext"/> loaded once here) in its <c>v</c> value.
    /// </summary>
    private async Task<Dictionary<Guid, string>> ThemeUrlsAsync(
        SnugshelfDbContext db, ItemViewer viewer, long generation, IReadOnlyList<Item> items, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        var enabled = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.ThemeMusicEnabled)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        if (!enabled)
            return result;
        var showOf = await ShowsOfAsync(db, viewer, items.Where(i => BelowSeries(i.Kind)).ToList(), cancellationToken).ConfigureAwait(false);
        var showIds = showOf.Values.Distinct().ToList();
        var readableShows = showIds.Count == 0
            ? []
            : await Readable(db, viewer, includeRemoved: viewer.IsAdmin).Where(i => showIds.Contains(i.Id))
                .Select(i => new { i.Id, i.OriginalLanguage }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var owners = new Dictionary<Guid, string?>();
        foreach (var item in items.Where(i => kinds.DiscoverKindOf(i.Kind) is not null))
            owners[item.Id] = item.OriginalLanguage;
        foreach (var show in readableShows)
            owners[show.Id] = show.OriginalLanguage;
        if (owners.Count == 0)
            return result;
        var context = await ItemViewerContexts.LoadAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var selected = await themes.SelectedAsync(db, owners, context, cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            var owner = kinds.DiscoverKindOf(item.Kind) is not null ? item.Id : showOf.TryGetValue(item.Id, out var showId) ? showId : (Guid?)null;
            if (owner is { } id && selected.TryGetValue(id, out var theme))
                result[item.Id] = themes.UrlFor(viewer.UserId, generation, id, theme);
        }
        return result;
    }

    /// <summary>
    /// Neues <c>ContentRating</c>: <c>AgeRating</c> über die Tabelle (Präfix-Land, sonst <c>RatingCountry</c>) und die
    /// wirksame Stufe des Items samt Nachkommen (Staffeln, Episoden), im Kontext. Zurück die Items mit neuer wirksamer Stufe.
    /// </summary>
    private async Task<List<Guid>> ApplyAgeRatingAsync(SnugshelfDbContext db, Item item, Library library, CancellationToken cancellationToken)
    {
        var parentEffective = UsesLibraryDefaultAgeRating(item.Kind)
            ? ClipRules.DefaultAgeRating(library.Settings)
            : item.ParentId is { } parentId
            ? await db.Items.AsNoTracking().Where(i => i.Id == parentId).Select(i => i.EffectiveAgeRating).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        item.AgeRating = ageRatings.Evaluate(item.ContentRating, library.RatingCountry).Age;
        var changed = new List<Guid>();
        void SetEffective(Item target, int? inherited)
        {
            var effective = AgeRatingInheritance.Effective(target.AgeRating, inherited);
            if (effective == target.EffectiveAgeRating)
                return;
            target.EffectiveAgeRating = effective;
            changed.Add(target.Id);
        }
        SetEffective(item, parentEffective);
        var level = new Dictionary<Guid, Item> { [item.Id] = item };
        for (var depth = 0; depth < 4 && level.Count > 0; depth++)
        {
            var parentIds = level.Keys.ToList();
            var children = await db.Items.Where(i => i.ParentId != null && parentIds.Contains(i.ParentId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var child in children)
                SetEffective(child, level[child.ParentId!.Value].EffectiveAgeRating);
            level = children.ToDictionary(c => c.Id);
        }
        return changed;
    }

    /// <summary>A filler-capable kind without content kind (today: clip) inherits the library's default age rating, not a parent's.</summary>
    private bool UsesLibraryDefaultAgeRating(ItemKind kind) => kinds.Has(kind, ItemKindFlags.FillerCapable) && kinds.Describe(kind)!.ContentKind is null;

    /// <summary>Relativ zu <c>Http:BaseUrl</c>, der Client hängt <c>w</c> und <c>format</c> an.</summary>
    public string ImageUrl(Guid userId, long generation, Guid imageId) =>
        $"api/v1/images/{imageId}?st={Uri.EscapeDataString(signer.SignImage(userId, generation, imageId))}";

    private static JsonObject? Parse(string? json) => LibrarySettingKeys.Parse(json);

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex Digits();

    [GeneratedRegex("^tt[0-9]{5,12}$")]
    private static partial Regex Imdb();
}
