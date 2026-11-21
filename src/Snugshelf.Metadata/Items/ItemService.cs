using System.Buffers.Text;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Metadata.AgeRatings;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Items;

public sealed record ItemImageView(Guid Id, ImageKind Kind, string Url, string? BlurHash);

public sealed record ItemCreditView(string Name, CreditKind Kind, string? Role);

/// <summary>Ein Item, wie <c>/items</c> es zeigt. Bild-URLs sind signiert (<c>st</c>, D17) und relativ zu <c>Http:BaseUrl</c>.</summary>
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
    AddedAtSource AddedAtSource,
    DateTimeOffset UpdatedAt,
    DateOnly? ReleaseDate,
    string? Summary,
    int? Rating,
    string? ContentRating,
    long? RuntimeSeconds,
    DateTimeOffset? RemovedAt,
    DateTimeOffset? ReactivatedAt,
    IReadOnlyDictionary<string, string> ExternalIds,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Collections,
    IReadOnlyList<ItemCreditView>? Credits,
    IReadOnlyList<ItemImageView> Images,
    IReadOnlyList<string> LockedFields,
    string? EpisodeOrdering,
    long Version);

public sealed record ItemPage(IReadOnlyList<ItemView> Items, string? NextCursor);

/// <summary>Filter für <c>GET /items</c>.</summary>
public sealed record ItemQuery(Guid? LibraryId, ItemKind? Kind, Guid? ParentId, string? Genre, DateTimeOffset? UpdatedSince, bool IncludeRemoved, string? Cursor, int? Limit);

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

/// <summary>Ein Kandidat für den Fix-Match (D64). Übernommen wird er per <c>POST /items/{id}/match</c> mit <see cref="Provider"/> und <see cref="Id"/>.</summary>
public sealed record MatchCandidate(string Provider, string Id, string Title, string? OriginalTitle, int? Year, string? Overview);

public sealed record ItemResult<T>(T? Value, int Status, string? Code = null, string? Message = null)
{
    public static ItemResult<T> Fail(int status, string code, string message) => new(default, status, code, message);
}

/// <summary>
/// Items lesen und bearbeiten (ARCHITECTURE §7 „Items“): Liste mit Cursor, Kinder, Metadaten-Editor, Refresh, Fix-Match,
/// harte Löschung, Liste „Ungematcht“. In M1 nur für Admins, User-Sicht mit <c>VisibleItemsFor</c> folgt in Welle 2.
/// Schreibende Anfragen auf Items einer Bibliothek mit <c>DeletingAt</c> → 409 <c>library.deleting</c> (D53).
/// </summary>
public sealed partial class ItemService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobScheduler scheduler,
    IItemPurger purger,
    IEventBus events,
    IMediaUrlSigner signer,
    IEnumerable<ILibraryTypeHandler> typeHandlers,
    IEnumerable<ISettingsValidator> validators,
    ITmdbClientProvider tmdb,
    AgeRatingTables ageRatings,
    IItemVisibilityCache visibility,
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

    public async Task<ItemResult<ItemPage>> ListAsync(Guid userId, ItemQuery query, bool unmatchedOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit ?? DefaultLimit, 1, MaxLimit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var items = db.Items.AsNoTracking().AsQueryable();
        if (query.LibraryId is { } libraryId)
            items = items.Where(i => i.LibraryId == libraryId);
        if (query.Kind is { } kind)
            items = items.Where(i => i.Kind == kind);
        if (query.ParentId is { } parentId)
            items = items.Where(i => i.ParentId == parentId);
        if (!query.IncludeRemoved)
            items = items.Where(i => i.RemovedAt == null);
        if (query.UpdatedSince is { } since)
            items = items.Where(i => i.UpdatedAt > since);
        if (!string.IsNullOrWhiteSpace(query.Genre))
        {
            var key = MetadataLinks.Key(query.Genre);
            items = items.Where(i => db.ItemGenres.Any(l => l.ItemId == i.Id && db.Genres.Any(g => g.Id == l.GenreId && g.NameKey == key)));
        }
        if (unmatchedOnly)
        {
            var providers = MetadataRefresher.IdentityProviderNames.ToList();
            items = items.Where(i => i.ParentId == null && !db.ExternalIds.Any(e => e.ItemId == i.Id && providers.Contains(e.Provider)));
        }
        if (query.Cursor is { Length: > 0 } cursor)
        {
            if (DecodeCursor(cursor) is not var (sortTitle, lastId))
                return ItemResult<ItemPage>.Fail(StatusCodes.Status400BadRequest, CursorInvalidCode, "The cursor is not valid.");
            items = items.Where(i => string.Compare(i.SortTitle, sortTitle) > 0 || (i.SortTitle == sortTitle && i.Id.CompareTo(lastId) > 0));
        }
        var page = await items.OrderBy(i => i.SortTitle).ThenBy(i => i.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var next = page.Count > limit ? EncodeCursor(page[limit - 1]) : null;
        var views = await ViewsAsync(db, userId, page.Take(limit).ToList(), withCredits: false, cancellationToken).ConfigureAwait(false);
        return new ItemResult<ItemPage>(new ItemPage(views, next), StatusCodes.Status200OK);
    }

    public async Task<ItemResult<ItemPage>> UnmatchedAsync(Guid userId, Guid libraryId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await db.Libraries.AnyAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false))
                return ItemResult<ItemPage>.Fail(StatusCodes.Status404NotFound, LibraryNotFoundCode, "Library not found.");
        }
        return await ListAsync(userId, new ItemQuery(libraryId, null, null, null, null, false, cursor, limit), unmatchedOnly: true, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ItemView?> GetAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return item is null ? null : (await ViewsAsync(db, userId, [item], withCredits: true, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Kinder eines Items (Staffeln, Episoden), nach Nummer.</summary>
    public async Task<IReadOnlyList<ItemView>?> ChildrenAsync(Guid userId, Guid id, bool includeRemoved, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Items.AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false))
            return null;
        var children = await db.Items.AsNoTracking().Where(i => i.ParentId == id && (includeRemoved || i.RemovedAt == null))
            .OrderBy(i => i.IndexNumber).ThenBy(i => i.SortTitle).ThenBy(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return await ViewsAsync(db, userId, children, withCredits: false, cancellationToken).ConfigureAwait(false);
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
            return ItemResult<ItemView>.Fail(StatusCodes.Status409Conflict, LibraryDeletingCode, "The library is being deleted.");
        if (patch.Version is { } version && version != item.Version)
            return ItemResult<ItemView>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The item was changed in the meantime.");
        if (Validate(patch) is { } invalid)
            return ItemResult<ItemView>.Fail(StatusCodes.Status400BadRequest, invalid.Code, invalid.Message);

        var oldExtra = Parse(item.ExtraJson);
        JsonObject? newExtra = null;
        if (patch.EpisodeOrdering is { } ordering)
        {
            newExtra = oldExtra?.DeepClone() as JsonObject ?? [];
            if (ordering.Length == 0)
                newExtra.Remove(LibrarySettingKeys.EpisodeOrdering);
            else
                newExtra[LibrarySettingKeys.EpisodeOrdering] = ordering;
            foreach (var validator in validators)
            {
                if (validator.ValidateItemSettings(item.Kind, newExtra) is { } error)
                    return ItemResult<ItemView>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message);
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

        // D48: Die Ordnung je Serie betrifft die Identität, erst der Refresh ordnet die Episoden neu zu, dann das Event.
        if (newExtra is not null && typeHandlers.FirstOrDefault(h => h.LibraryType == library.Type) is { } handler
            && handler.ItemSettingsAffectIdentity(oldExtra, newExtra) == IdentityImpact.RefreshThenRematch)
        {
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, item.Id,
                new MetadataRefreshJobParameters(OrderingChanged: true)), cancellationToken).ConfigureAwait(false);
        }
        var view = (await ViewsAsync(db, userId, [item], withCredits: true, cancellationToken).ConfigureAwait(false))[0];
        return new ItemResult<ItemView>(view, StatusCodes.Status200OK);
    }

    public async Task<ItemResult<JobEnqueueResult>> RefreshAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await WritableAsync(id, cancellationToken).ConfigureAwait(false) is { } error)
            return ItemResult<JobEnqueueResult>.Fail(error.Status, error.Code!, error.Message!);
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, id, new MetadataRefreshJobParameters()), cancellationToken)
            .ConfigureAwait(false);
        return new ItemResult<JobEnqueueResult>(job, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// Fix-Match: ersetzt die externen IDs durch die genannte, macht sie fest und meldet <c>ItemIdentityChanged</c> nach dem
    /// Commit. Danach holt ein Refresh die Metadaten zur neuen ID (ergänzt fehlende IDs, ersetzt keine) und führt bei
    /// passender ID mit einem entfernten oder fehlenden Item zusammen (D67). Ist das Item weggeführt, 404 <c>item.not_found</c>.
    /// </summary>
    public async Task<ItemResult<JobEnqueueResult>> MatchAsync(Guid id, ItemMatchInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var provider = input.Provider?.Trim().ToLowerInvariant();
        var value = input.Value?.Trim();
        if (provider is null || value is null || !IsValidId(provider, value))
            return ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status400BadRequest, ItemErrors.MatchInvalid,
                "Provider must be tmdb, imdb or tvdb with a valid id (tmdb/tvdb digits, imdb tt…).");
        if (await WritableAsync(id, cancellationToken).ConfigureAwait(false) is { } error)
            return ItemResult<JobEnqueueResult>.Fail(error.Status, error.Code!, error.Message!);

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
    /// <c>GET /items/{id}/match/candidates</c> (D64): TMDB-Suche für Filme und Serien, ohne Suchtext mit Titel und Jahr des
    /// Items, in der Sprache der Bibliothek. Ohne TMDB-Key oder bei Ausfall 503 <c>metadata.provider_unavailable</c>.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<MatchCandidate>>> MatchCandidatesAsync(Guid id, string? query, int? year, CancellationToken cancellationToken)
    {
        if (query is { Length: > MaxCandidateQueryLength } || year is < 1800 or > 2200)
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid,
                $"query has at most {MaxCandidateQueryLength} characters, year is 1800 to 2200.");
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { i.Kind, i.Title, i.Year, Settings = db.Libraries.Where(l => l.Id == i.LibraryId).Select(l => l.Settings).Single() })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        if (item.Kind is not (ItemKind.Movie or ItemKind.Show))
            return ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status400BadRequest, ItemErrors.MatchInvalid,
                "Candidates exist for movies and shows only.");
        if (tmdb.Client is not { } client)
            return ProviderUnavailable("No TMDB key is configured (Metadata:TmdbApiKey).");
        var text = string.IsNullOrWhiteSpace(query) ? item.Title : query.Trim();
        var wantedYear = string.IsNullOrWhiteSpace(query) ? year ?? item.Year : year;
        try
        {
            var found = await client.SearchCandidatesAsync(item.Kind == ItemKind.Show, text, wantedYear,
                LibrarySettingKeys.LanguageOf(LibrarySettingKeys.Parse(item.Settings)), MaxCandidates, cancellationToken).ConfigureAwait(false);
            return new ItemResult<IReadOnlyList<MatchCandidate>>(
                [.. found.Select(c => new MatchCandidate("tmdb", c.Id, c.Title, c.OriginalTitle, c.Year, c.Overview))], StatusCodes.Status200OK);
        }
        catch (TmdbUnavailableException)
        {
            return ProviderUnavailable("TMDB is not reachable.");
        }

        static ItemResult<IReadOnlyList<MatchCandidate>> ProviderUnavailable(string message) =>
            ItemResult<IReadOnlyList<MatchCandidate>>.Fail(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, message);
    }

    /// <summary><c>DELETE /items/{id}?purge=true</c> (D53): synchron prüfen, dann Job <c>item-purge</c>.</summary>
    public async Task<ItemResult<JobEnqueueResult>> PurgeAsync(Guid id, bool purge, Guid actorId, CancellationToken cancellationToken)
    {
        if (!purge)
            return ItemResult<JobEnqueueResult>.Fail(StatusCodes.Status400BadRequest, ItemErrors.PurgeRequired,
                "Items are never deleted, only purged with purge=true (removed items only).");
        if (await purger.CheckItemAsync(id, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            var status = refusal.Code == ItemErrors.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status409Conflict;
            return ItemResult<JobEnqueueResult>.Fail(status, refusal.Code, refusal.Message);
        }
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
        return state.Deleting ? ItemResult<object>.Fail(StatusCodes.Status409Conflict, LibraryDeletingCode, "The library is being deleted.") : null;
    }

    private static SettingsError? Validate(ItemPatch patch)
    {
        if (patch.Title is { } title && title.Trim().Length is 0 or > Item.MaxTitleLength)
            return new SettingsError(ItemErrors.FieldInvalid, $"The title needs 1 to {Item.MaxTitleLength} characters.");
        if (patch.SortTitle is { } sort && sort.Trim().Length is 0 or > Item.MaxTitleLength)
            return new SettingsError(ItemErrors.FieldInvalid, $"The sort title needs 1 to {Item.MaxTitleLength} characters.");
        if (patch.OriginalTitle is { Length: > Item.MaxTitleLength })
            return new SettingsError(ItemErrors.FieldInvalid, "The original title is too long.");
        if (patch.Year is < 1800 or > 2200)
            return new SettingsError(ItemErrors.FieldInvalid, "The year is out of range.");
        if (patch.Rating is < 0 or > 100)
            return new SettingsError(ItemErrors.FieldInvalid, "The rating is 0 to 100.");
        if (patch.Summary is { Length: > 20000 })
            return new SettingsError(ItemErrors.FieldInvalid, "The summary is too long.");
        if (patch.ContentRating is { Length: > 64 })
            return new SettingsError(ItemErrors.FieldInvalid, "The content rating is too long.");
        if (patch.Unlock?.FirstOrDefault(f => !LockedFields.All.Contains(f)) is { } unknown)
            return new SettingsError(ItemErrors.FieldInvalid, $"Unknown field '{unknown}', use one of: {string.Join(", ", LockedFields.All)}.");
        return null;
    }

    private static bool IsValidId(string provider, string value) => provider switch
    {
        "tmdb" or "tvdb" => Digits().IsMatch(value),
        "imdb" => Imdb().IsMatch(value),
        _ => false,
    };

    private async Task<List<ItemView>> ViewsAsync(SnugshelfDbContext db, Guid userId, IReadOnlyList<Item> items, bool withCredits, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return [];
        var ids = items.Select(i => i.Id).ToList();
        var generation = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var externalIds = (await db.ExternalIds.AsNoTracking().Where(e => ids.Contains(e.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(e => e.ItemId);
        var genres = (await (from l in db.ItemGenres join g in db.Genres on l.GenreId equals g.Id where ids.Contains(l.ItemId) select new { l.ItemId, g.Name })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => x.Name);
        var tags = (await (from l in db.ItemTags join t in db.Tags on l.TagId equals t.Id where ids.Contains(l.ItemId) select new { l.ItemId, t.Name })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => x.Name);
        var collections = (await (from l in db.ItemCollections join c in db.Collections on l.CollectionId equals c.Id where ids.Contains(l.ItemId) select new { l.ItemId, c.Name })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => x.Name);
        var images = (await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(i => i.ItemId);
        var credits = withCredits
            ? (await (from c in db.Credits join p in db.People on c.PersonId equals p.Id where ids.Contains(c.ItemId) orderby c.Order select new { c.ItemId, p.Name, c.Kind, c.Role })
                .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.ItemId, x => new ItemCreditView(x.Name, x.Kind, x.Role))
            : null;

        return [.. items.Select(i => new ItemView(
            i.Id, i.LibraryId, i.ParentId, i.Kind, i.Title, i.SortTitle, i.OriginalTitle, i.Year, i.IndexNumber, i.ParentIndexNumber,
            i.AddedAt, i.AddedAtSource, i.UpdatedAt, i.ReleaseDate, i.Summary, i.Rating, i.ContentRating,
            i.Runtime is { } runtime ? (long)runtime.TotalSeconds : null, i.RemovedAt, i.ReactivatedAt,
            externalIds[i.Id].ToDictionary(e => e.Provider, e => e.Value, StringComparer.Ordinal),
            [.. genres[i.Id].Order(StringComparer.Ordinal)],
            [.. tags[i.Id].Order(StringComparer.Ordinal)],
            [.. collections[i.Id].Order(StringComparer.Ordinal)],
            credits is null ? null : [.. credits[i.Id]],
            [.. images[i.Id].OrderBy(x => x.Kind).Select(x => new ItemImageView(x.Id, x.Kind, ImageUrl(userId, generation, x.Id), x.BlurHash))],
            [.. LockedFields.Read(i.LockedFields)],
            LibrarySettingKeys.ReadString(Parse(i.ExtraJson), LibrarySettingKeys.EpisodeOrdering),
            i.Version))];
    }

    /// <summary>
    /// Neues <c>ContentRating</c>: <c>AgeRating</c> über die Tabelle (Präfix-Land, sonst <c>RatingCountry</c>) und die
    /// wirksame Stufe des Items samt Nachkommen (Staffeln, Episoden), im Kontext. Zurück die Items mit neuer wirksamer Stufe.
    /// </summary>
    private async Task<List<Guid>> ApplyAgeRatingAsync(SnugshelfDbContext db, Item item, Library library, CancellationToken cancellationToken)
    {
        var parentEffective = item.ParentId is { } parentId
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

    /// <summary>Relativ zu <c>Http:BaseUrl</c>, der Client hängt <c>w</c> und <c>format</c> an.</summary>
    public string ImageUrl(Guid userId, long generation, Guid imageId) =>
        $"api/v1/images/{imageId}?st={Uri.EscapeDataString(signer.SignImage(userId, generation, imageId))}";

    private static JsonObject? Parse(string? json) => LibrarySettingKeys.Parse(json);

    private static string EncodeCursor(Item last) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(last.SortTitle + "\u001f" + last.Id.ToString("N")));

    private static (string SortTitle, Guid Id)? DecodeCursor(string cursor)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor));
            var split = text.LastIndexOf('\u001f');
            return split > 0 && Guid.TryParseExact(text[(split + 1)..], "N", out var id) ? (text[..split], id) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex Digits();

    [GeneratedRegex("^tt[0-9]{5,12}$")]
    private static partial Regex Imdb();
}
