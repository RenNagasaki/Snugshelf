using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.Scanning.Clips;

/// <summary>A clip the scan touched in its current batch and the path its folder tags come from (null = unknown, keep them).</summary>
public sealed record ClipScanEntry(Item Item, string? TagSourcePath);

/// <summary>Result of the clip API: a value or status, code and message for the problem answer.</summary>
public sealed record ClipResult<T>(T? Value, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ClipResult<T> Ok(T value) => new(value, 200);

    public static ClipResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static ClipResult<T> Fail(int status, string code, string message, ProblemText text) => new(default, status, code, message, text);
}

/// <summary>
/// Clip tags and ratings (plan m6-clips, LIVE_TV "Wave 0b additions"): the scan step in the batch of
/// <see cref="LibraryScanner"/>, <c>PUT /clips/{itemId}/tags</c>, <c>GET /clips</c> and <c>GET /clips/tags</c>. The API is
/// for admins and channel creators (<see cref="ChannelAccess.CanCreate"/>) and reads clips only through
/// <c>VisibleItemsFor</c> and <see cref="ClipQueries.Matching"/>.
/// </summary>
public sealed class ClipTagService(IDbContextFactory<SnugshelfDbContext> contexts, IEventBus events, IItemVisibilityCache visibility, IItemKinds kinds)
{
    /// <summary>Like <c>ProblemCodes.BadRequest</c>, which Scanning cannot reference.</summary>
    public const string BadRequestCode = "request.invalid";

    public const int MaxManualTags = 100;

    public const int DefaultLimit = 50;

    public const int MaxLimit = 200;

    /// <summary>Longest accepted <c>q</c> after trimming.</summary>
    public const int MaxQueryLength = 100;

    /// <summary>Id lists in blocks, otherwise SQLite fails with "too many SQL variables" on large batches.</summary>
    private const int IdChunk = 500;

    /// <summary>
    /// Sets the effective rating of every entry and replaces the folder tags of entries with a known path, through the
    /// change tracker of <paramref name="db"/> (saved by the caller with its batch). Returns the clips whose tag set changed.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ApplyScanAsync(SnugshelfDbContext db, Library library, IReadOnlyList<ClipScanEntry> entries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(entries);
        var libraryDefault = ClipRules.DefaultAgeRating(library.Settings);
        foreach (var entry in entries)
            entry.Item.EffectiveAgeRating = ClipRules.Effective(entry.Item.AgeRating, libraryDefault);

        var withPath = entries.Where(e => e.TagSourcePath is not null).ToList();
        var stored = new List<Guid>();
        foreach (var entry in withPath)
        {
            if (db.Entry(entry.Item).State != EntityState.Added)
                stored.Add(entry.Item.Id);
        }
        var rows = new Dictionary<Guid, List<ClipTag>>();
        foreach (var chunk in stored.Distinct().Chunk(IdChunk))
        {
            var ids = chunk.ToList();
            foreach (var row in await db.ClipTags.Where(t => ids.Contains(t.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!rows.TryGetValue(row.ItemId, out var list))
                    rows[row.ItemId] = list = [];
                list.Add(row);
            }
        }

        var changed = new List<Guid>();
        foreach (var entry in withPath)
        {
            var existing = rows.GetValueOrDefault(entry.Item.Id) ?? [];
            var derived = new HashSet<string>(ClipRules.FolderTags(entry.TagSourcePath!), StringComparer.Ordinal);
            var plan = ClipTagSync.Plan(derived, [.. existing.Select(r => (r.Tag, r.Source))], null);
            Apply(db, entry.Item.Id, existing, plan);
            if (plan.TagSetChanged)
                changed.Add(entry.Item.Id);
        }
        return changed;
    }

    /// <summary>
    /// <c>PUT /clips/{itemId}/tags</c>: replaces the manual tags and keeps the folder tags. Checks 401, 403, 400, 404 in
    /// this order. Answers every tag of the clip, ordinal.
    /// </summary>
    public async Task<ClipResult<IReadOnlyList<string>>> ReplaceManualAsync(Guid userId, bool isAdmin, Guid itemId, IReadOnlyList<string>? tags,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (viewer, status, code, message) = await AuthorizeAsync(db, userId, isAdmin, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return ClipResult<IReadOnlyList<string>>.Fail(status, code!, message!);

        if (tags is null)
            return ClipResult<IReadOnlyList<string>>.Fail(400, BadRequestCode, "The body must be a JSON array of tags.",
                ProblemText.Of("problems.request.invalid.clips_tags_not_list"));
        if (tags.Count > MaxManualTags)
            return ClipResult<IReadOnlyList<string>>.Fail(400, BadRequestCode, $"At most {MaxManualTags} tags.",
                ProblemText.Of("problems.request.invalid.clips_too_many_tags", ("max", MaxManualTags)));
        var requested = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in tags)
        {
            if (ClipTags.Normalize(raw) is not { } tag)
                return ClipResult<IReadOnlyList<string>>.Fail(400, BadRequestCode, $"Every tag needs 1 to {ClipTags.MaxLength} characters.",
                    ProblemText.Of("problems.request.invalid.clips_tag_length", ("max", ClipTags.MaxLength)));
            requested.Add(tag);
        }

        var clips = ClipQueries.Matching(db.VisibleItemsFor(viewer), db.ClipTags, kinds, null, null);
        var libraryId = await clips.Where(i => i.Id == itemId).Select(i => (Guid?)i.LibraryId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (libraryId is not { } library)
            return ClipResult<IReadOnlyList<string>>.Fail(404, ItemErrors.NotFound, "Clip not found.", ProblemText.Of("problems.item.not_found.clips_clip"));

        try
        {
            return await WriteManualAsync(itemId, library, requested, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A scan of the same clip committed in between (unique key ItemId, Tag): once more on fresh rows.
            return await WriteManualAsync(itemId, library, requested, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ClipResult<IReadOnlyList<string>>> WriteManualAsync(Guid itemId, Guid libraryId, IReadOnlySet<string> requested,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var files = await (from f in db.MediaFiles.AsNoTracking()
                           join v in db.MediaVersions on f.MediaVersionId equals v.Id
                           join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                           where v.ItemId == itemId && folder.LibraryId == libraryId
                           select new ClipFile(f.Path, folder.Path, f.MissingSince))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.ClipTags.Where(t => t.ItemId == itemId).ToListAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlySet<string> derived = ClipRules.TagSourcePath(files) is { } path
            ? new HashSet<string>(ClipRules.FolderTags(path), StringComparer.Ordinal)
            : new HashSet<string>(existing.Where(t => t.Source == ClipTagSource.Folder).Select(t => t.Tag), StringComparer.Ordinal);
        var plan = ClipTagSync.Plan(derived, [.. existing.Select(r => (r.Tag, r.Source))], requested);
        Apply(db, itemId, existing, plan);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (plan.TagSetChanged)
            events.Publish(new ClipTagsChanged([itemId]));
        return ClipResult<IReadOnlyList<string>>.Ok(plan.Final);
    }

    /// <summary><c>GET /clips</c>: one keyset page by (<c>SortKey</c>, <c>Id</c>).</summary>
    public async Task<ClipResult<ClipPage>> ListAsync(Guid userId, bool isAdmin, Guid? libraryId, string? tag, string? q, string? cursor, int? limit,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (viewer, status, code, message) = await AuthorizeAsync(db, userId, isAdmin, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return ClipResult<ClipPage>.Fail(status, code!, message!);

        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
            return ClipResult<ClipPage>.Fail(400, BadRequestCode, $"limit must be 1 to {MaxLimit}.",
                ProblemText.Of("problems.request.invalid.clips_limit_range", ("max", MaxLimit)));
        string? normalizedTag = null;
        if (!string.IsNullOrWhiteSpace(tag) && (normalizedTag = ClipTags.Normalize(tag)) is null)
            return ClipResult<ClipPage>.Fail(400, BadRequestCode, $"tag must have at most {ClipTags.MaxLength} characters.",
                ProblemText.Of("problems.request.invalid.clips_tag_filter_length", ("max", ClipTags.MaxLength)));
        var text = q?.Trim();
        if (text is { Length: > MaxQueryLength })
            return ClipResult<ClipPage>.Fail(400, BadRequestCode, $"q must have at most {MaxQueryLength} characters.",
                ProblemText.Of("problems.request.invalid.clips_query_length", ("max", MaxQueryLength)));
        ClipCursor? after = null;
        if (!string.IsNullOrEmpty(cursor) && (after = ClipCursor.Decode(cursor)) is null)
            return ClipResult<ClipPage>.Fail(400, BadRequestCode, "The cursor is invalid.", ProblemText.Of("problems.request.invalid.clips_cursor_invalid"));

        var clips = ClipQueries.Matching(db.VisibleItemsFor(viewer), db.ClipTags, kinds, libraryId, normalizedTag);
        if (!string.IsNullOrEmpty(text) && TextKeys.Fold(text) is { Length: > 0 } folded)
            clips = clips.Where(i => i.SearchText.Contains(folded));
        if (after is not null)
        {
            var key = after.SortKey;
            var id = after.Id;
            clips = clips.Where(i => string.Compare(i.SortKey, key) > 0 || (i.SortKey == key && i.Id.CompareTo(id) > 0));
        }
        var rows = await clips.OrderBy(i => i.SortKey).ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id, i.LibraryId, i.Title, i.Runtime, i.ContentRating, i.AgeRating, i.EffectiveAgeRating, i.AddedAt, i.SortKey,
            })
            .Take(take + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = rows.Take(take).ToList();
        var ids = page.Select(r => r.Id).ToList();
        var tagRows = await db.ClipTags.AsNoTracking().Where(t => ids.Contains(t.ItemId))
            .Select(t => new { t.ItemId, t.Tag, t.Source })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var tagsOf = tagRows.GroupBy(t => t.ItemId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ClipTagView>)[.. g.OrderBy(t => t.Tag, StringComparer.Ordinal).Select(t => new ClipTagView(t.Tag, t.Source))]);
        var items = page.Select(r => new ClipView(r.Id, r.LibraryId, r.Title, r.Runtime is { } runtime ? runtime.Ticks / TimeSpan.TicksPerMillisecond : null,
            r.ContentRating, r.AgeRating, r.EffectiveAgeRating, tagsOf.GetValueOrDefault(r.Id) ?? [], r.AddedAt)).ToList();
        var next = rows.Count > take ? new ClipCursor(page[^1].SortKey, page[^1].Id).Encode() : null;
        return ClipResult<ClipPage>.Ok(new ClipPage(items, next));
    }

    /// <summary><c>GET /clips/tags</c>: every tag of the visible clips with the number of clips carrying it, ordinal.</summary>
    public async Task<ClipResult<IReadOnlyList<ClipTagCount>>> ListTagsAsync(Guid userId, bool isAdmin, Guid? libraryId,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (viewer, status, code, message) = await AuthorizeAsync(db, userId, isAdmin, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return ClipResult<IReadOnlyList<ClipTagCount>>.Fail(status, code!, message!);

        var clips = ClipQueries.Matching(db.VisibleItemsFor(viewer), db.ClipTags, kinds, libraryId, null);
        var counts = await db.ClipTags.AsNoTracking()
            .Where(t => clips.Any(c => c.Id == t.ItemId))
            .GroupBy(t => t.Tag)
            .Select(g => new { Tag = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return ClipResult<IReadOnlyList<ClipTagCount>>.Ok([.. counts.OrderBy(c => c.Tag, StringComparer.Ordinal).Select(c => new ClipTagCount(c.Tag, c.Count))]);
    }

    /// <summary>401 for an unknown or disabled user, then 403 <c>channel.create_forbidden</c> unless the user may create channels.</summary>
    private async Task<(ItemViewer? Viewer, int Status, string? Code, string? Message)> AuthorizeAsync(SnugshelfDbContext db, Guid userId, bool isAdmin,
        CancellationToken cancellationToken)
    {
        var viewer = isAdmin ? ItemViewer.Admin(userId) : await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return (null, 401, "auth.token_revoked", "The sign-in is no longer valid.");
        if (isAdmin)
            return (viewer, 200, null, null);
        if (!await CreatorRights.CanCreateAsync(db, userId, isAdmin: false, cancellationToken).ConfigureAwait(false))
            return (null, 403, LiveTvErrors.CreateForbidden, "Only admins and channel creators may use clips.");
        return (viewer, 200, null, null);
    }

    private static void Apply(SnugshelfDbContext db, Guid itemId, List<ClipTag> existing, ClipTagChanges plan)
    {
        foreach (var (tag, source) in plan.Change)
            existing.First(r => string.Equals(r.Tag, tag, StringComparison.Ordinal)).Source = source;
        foreach (var tag in plan.Delete)
            db.ClipTags.Remove(existing.First(r => string.Equals(r.Tag, tag, StringComparison.Ordinal)));
        foreach (var (tag, source) in plan.Add)
            db.ClipTags.Add(new ClipTag { ItemId = itemId, Tag = tag, Source = source });
    }
}
