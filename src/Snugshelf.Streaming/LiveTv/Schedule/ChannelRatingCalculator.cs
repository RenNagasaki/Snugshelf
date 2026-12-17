using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Playback;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule;

/// <summary>An eligible item or clip with what the rating and <c>ChannelLibrary</c> need.</summary>
public sealed record RatedItem(Guid ItemId, Guid LibraryId, int? AgeRating);

/// <summary>
/// Eligible items per entry id in source order, every eligible item once in <see cref="Eligible"/>, and the number of
/// distinct ineligible items (<c>livetv.skipped</c>).
/// </summary>
public sealed record ChannelSources(IReadOnlyDictionary<Guid, IReadOnlyList<SourceItem>> ByEntry, IReadOnlyList<RatedItem> Eligible, long Skipped)
{
    public static ChannelSources Empty { get; } = new(new Dictionary<Guid, IReadOnlyList<SourceItem>>(), [], 0);
}

/// <summary>Eligible clips per preset id in preset order (title, then id), every eligible clip once, ineligible ones counted.</summary>
public sealed record ChannelClips(IReadOnlyDictionary<Guid, IReadOnlyList<SourceItem>> ByPreset, IReadOnlyList<RatedItem> Eligible, long Skipped)
{
    public static ChannelClips Empty { get; } = new(new Dictionary<Guid, IReadOnlyList<SourceItem>>(), [], 0);
}

/// <summary>A row of <c>ChannelLibrary</c> as computed.</summary>
public sealed record ChannelLibraryRef(Guid LibraryId, bool IsClipLibrary);

/// <summary>
/// The rating of a channel over exactly what the engine may schedule: <see cref="AgeRating"/> null = no rated content,
/// <see cref="Libraries"/> sorted by id.
/// </summary>
public sealed record ChannelRating(int? AgeRating, bool HasUnrated, IReadOnlyList<ChannelLibraryRef> Libraries);

/// <summary>
/// A channel one of the changed items reaches. <see cref="Ratings"/> are the distinct <c>EffectiveAgeRating</c> values
/// of the reached items that are not removed; <see cref="PossiblyRaising"/> is set when only libraries are known.
/// </summary>
public sealed record AffectedChannel(Guid ChannelId, IReadOnlyList<int?> Ratings, bool PossiblyRaising)
{
    /// <summary>
    /// Whether the reached items can raise the stored rating of <paramref name="stored"/>: a rating above the stored one
    /// (a stored null means no rated content) or unrated while <c>HasUnrated</c> is false. Items the owner's viewer does
    /// not allow never play, so they cannot raise it; without a viewer every item counts.
    /// </summary>
    public bool CanRaise(ChannelAudience stored, ItemViewer? owner)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (PossiblyRaising)
            return true;
        foreach (var rating in Ratings)
        {
            if (owner is not null && !owner.AllowsRating(rating))
                continue;
            if (rating is { } value ? stored.AgeRating is not { } current || value > current : !stored.HasUnrated)
                return true;
        }
        return false;
    }
}

/// <summary>
/// What a channel may play for its owner (decision BLK-3, N-MAJ-1) and its rating: the single source closure and clip
/// queries of the schedule, and the mapping of changed items to channels. Besides the builder the only Live TV class
/// that reads <c>db.Items</c> (<c>ItemVisibilityTests</c>); every id list is chunked at 500, so the number of queries
/// depends on entity types and chunks, not on how many items a source holds.
/// </summary>
public sealed class ChannelRatingCalculator(IItemVisibilityCache visibility, IItemKinds kinds, TimeProvider time)
{
    private const int ChunkSize = 500;

    private static readonly long MinRuntimeTicks = TimeSpan.TicksPerSecond;

    /// <summary>
    /// Eligible items per entry in source order: <c>Movie</c> the item when it is a listed <see cref="ItemKindRole.Standalone"/>,
    /// <c>Episode</c> the item when it is a <see cref="ItemKindRole.SeriesEntry"/>; <c>Season</c> its entries by number;
    /// <c>Show</c> all entries, groups by number with group 0 last (D123); <c>Playlist</c> its playable entries with
    /// <see cref="ItemKindFlags.Progress"/> by position (roles of D165). Eligible = not removed, rating allowed by <paramref name="owner"/>, a playable
    /// <see cref="MediaParts.DefaultVersion"/> over the non-removed versions with a runtime of at least 1 s. Library
    /// access is not checked here (only when editing). Chapter starts come from one <see cref="VersionChapters"/> call.
    /// </summary>
    public static async Task<ChannelSources> SourceItemsAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer owner,
        IReadOnlyCollection<ScheduleEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            return ChannelSources.Empty;

        var direct = entries.Where(e => e.SourceKind is ScheduleSourceKind.Movie or ScheduleSourceKind.Episode && e.SourceItemId is not null)
            .Select(e => e.SourceItemId!.Value).ToHashSet();
        var seasons = Ids(entries, ScheduleSourceKind.Season);
        var shows = Ids(entries, ScheduleSourceKind.Show);
        var playlists = entries.Where(e => e.SourceKind == ScheduleSourceKind.Playlist && e.SourcePlaylistId is not null)
            .Select(e => e.SourcePlaylistId!.Value).Distinct().ToList();

        var playlistEntries = new List<(Guid PlaylistId, Guid ItemId, int Position, Guid EntryId)>();
        foreach (var chunk in playlists.Chunk(ChunkSize))
        {
            var rows = await db.PlaylistEntries.AsNoTracking().Where(p => chunk.Contains(p.PlaylistId))
                .Select(p => new { p.PlaylistId, p.ItemId, p.Position, p.Id })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            playlistEntries.AddRange(rows.Select(r => (r.PlaylistId, r.ItemId, r.Position, r.Id)));
        }
        direct.UnionWith(playlistEntries.Select(p => p.ItemId));

        var seriesEntries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var items = new Dictionary<Guid, ItemRow>();
        foreach (var chunk in direct.Chunk(ChunkSize))
            AddRows(items, await Rows(db, kinds).Where(r => chunk.Contains(r.Id)).ToListAsync(cancellationToken).ConfigureAwait(false));
        foreach (var chunk in seasons.Chunk(ChunkSize))
        {
            AddRows(items, await Rows(db, kinds).Where(r => seriesEntries.Contains(r.Kind) && chunk.Contains(r.ParentId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        foreach (var chunk in shows.Chunk(ChunkSize))
        {
            AddRows(items, await Rows(db, kinds).Where(r => seriesEntries.Contains(r.Kind) && chunk.Contains(r.ShowId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var episodeOrder = items.Values.Where(r => kinds.RoleOf(r.Kind) == ItemKindRole.SeriesEntry)
            .OrderBy(r => r.SeasonNumber == 0)
            .ThenBy(r => r.SeasonNumber ?? int.MaxValue)
            .ThenBy(r => r.Episode ?? int.MaxValue)
            .ThenBy(r => r.Id)
            .ToList();
        var bySeason = episodeOrder.ToLookup(r => r.ParentId);
        var byShow = episodeOrder.ToLookup(r => r.ShowId);
        var byPlaylist = playlistEntries.OrderBy(p => p.Position).ThenBy(p => p.EntryId).ToLookup(p => p.PlaylistId, p => p.ItemId);

        var candidates = new Dictionary<Guid, List<ItemRow>>();
        foreach (var entry in entries)
        {
            IEnumerable<ItemRow> rows = entry.SourceKind switch
            {
                ScheduleSourceKind.Movie or ScheduleSourceKind.Episode when entry.SourceItemId is { } id && items.TryGetValue(id, out var row) =>
                    [row],
                ScheduleSourceKind.Season when entry.SourceItemId is { } id => bySeason[id],
                ScheduleSourceKind.Show when entry.SourceItemId is { } id => byShow[id],
                ScheduleSourceKind.Playlist when entry.SourcePlaylistId is { } id =>
                    byPlaylist[id].Where(items.ContainsKey).Select(i => items[i]),
                _ => [],
            };
            candidates[entry.Id] = [.. rows];
        }

        var playable = await PlayableAsync(db, items.Values, cancellationToken).ConfigureAwait(false);
        var eligible = items.Values
            .Where(r => r.RemovedAt is null && owner.AllowsRating(r.AgeRating) && playable.ContainsKey(r.Id))
            .ToDictionary(r => r.Id);
        var chapters = await VersionChapters.ForVersionsAsync(db, [.. eligible.Keys.Select(id => playable[id].VersionId)], cancellationToken)
            .ConfigureAwait(false);

        var skipped = new HashSet<Guid>();
        var byEntry = new Dictionary<Guid, IReadOnlyList<SourceItem>>();
        foreach (var entry in entries)
        {
            var list = new List<SourceItem>();
            foreach (var row in candidates[entry.Id])
            {
                if (!eligible.ContainsKey(row.Id) || !KindFits(kinds, entry.SourceKind, row.Kind))
                {
                    skipped.Add(row.Id);
                    continue;
                }
                var version = playable[row.Id];
                list.Add(ToSourceItem(kinds, row, version, chapters[version.VersionId]));
            }
            byEntry[entry.Id] = list;
        }
        var used = byEntry.Values.SelectMany(l => l).Select(s => s.ItemId).ToHashSet();
        skipped.ExceptWith(used);
        return new ChannelSources(byEntry, [.. used.Order().Select(id => Rated(eligible[id]))], skipped.Count);
    }

    /// <summary>
    /// The one clip item source of a channel: <c>VisibleItemsFor(owner with every filler library)</c> (library types with a
    /// <see cref="ItemKindFlags.FillerCapable"/> kind, D165), so the owner's
    /// rating (incl. <c>UnratedPolicy</c>) applies but not the owner's library access (decision N-MAJ-1). Async because
    /// it reads the ids of the clips libraries first.
    /// </summary>
    public static async Task<IQueryable<Item>> ClipItemSourceAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer owner,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(owner);
        var fillerTypes = kinds.LibraryTypesWith(ItemKindFlags.FillerCapable);
        var clipLibraries = await db.Libraries.AsNoTracking().Where(l => fillerTypes.Contains(l.Type)).Select(l => l.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return db.VisibleItemsFor(owner with { LibraryIds = clipLibraries.ToHashSet() });
    }

    /// <summary>
    /// Eligible clips per preset, selected only through <see cref="ClipQueries.Matching"/> on
    /// <see cref="ClipItemSourceAsync"/> (one query per preset), then a playable default version of at least 1 s.
    /// </summary>
    public static async Task<ChannelClips> ClipsAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer owner, IReadOnlyCollection<FillerPreset> presets,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(presets);
        if (presets.Count == 0)
            return ChannelClips.Empty;
        var source = await ClipItemSourceAsync(db, kinds, owner, cancellationToken).ConfigureAwait(false);
        var matches = new Dictionary<Guid, List<ItemRow>>();
        var rows = new Dictionary<Guid, ItemRow>();
        foreach (var preset in presets.DistinctBy(p => p.Id))
        {
            var matching = ClipQueries.Matching(source, db.ClipTags, kinds, preset.ClipLibraryId, preset.ClipTag);
            var found = await matching
                .Select(i => new ItemRow
                {
                    Id = i.Id, Kind = i.Kind, LibraryId = i.LibraryId, Title = i.Title, SortKey = i.SortKey, AgeRating = i.EffectiveAgeRating,
                    CreatedAt = i.CreatedAt, RemovedAt = i.RemovedAt,
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            matches[preset.Id] = [.. found.OrderBy(r => r.SortKey, StringComparer.Ordinal).ThenBy(r => r.Id)];
            AddRows(rows, found);
        }

        var playable = await PlayableAsync(db, rows.Values, cancellationToken).ConfigureAwait(false);
        var byPreset = matches.ToDictionary(m => m.Key, m => (IReadOnlyList<SourceItem>)[.. m.Value
            .Where(r => playable.ContainsKey(r.Id))
            .Select(r => ToSourceItem(kinds, r, playable[r.Id], []))]);
        var eligible = rows.Values.Where(r => playable.ContainsKey(r.Id)).OrderBy(r => r.Id).Select(Rated).ToList();
        return new ChannelClips(byPreset, eligible, rows.Count - eligible.Count);
    }

    /// <summary>
    /// The item of a materialized program as the engine sees it, regardless of eligibility (<c>ResumeState.LastContent</c>):
    /// the program's own version with its runtime and chapters. Null when item or version is gone or has no runtime.
    /// </summary>
    public static async Task<SourceItem?> ProgramItemAsync(SnugshelfDbContext db, IItemKinds kinds, Guid itemId, Guid versionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        var row = await Rows(db, kinds).Where(r => r.Id == itemId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;
        var version = await db.MediaVersions.AsNoTracking().Include(v => v.Files).Where(v => v.Id == versionId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (version is null || version.Files.Count == 0 || RuntimeTicks(version) is not { } ticks || ticks < MinRuntimeTicks)
            return null;
        var chapters = await VersionChapters.ForVersionAsync(db, versionId, cancellationToken).ConfigureAwait(false);
        return ToSourceItem(kinds, row, new PlayableVersion(versionId, ticks / TimeSpan.TicksPerMillisecond), chapters);
    }

    /// <summary>The rating and <c>ChannelLibrary</c> rows over exactly the eligible items and clips.</summary>
    public static ChannelRating Rate(ChannelSources sources, ChannelClips clips)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(clips);
        var all = sources.Eligible.Concat(clips.Eligible).ToList();
        var rated = all.Where(i => i.AgeRating is not null).Select(i => i.AgeRating!.Value).ToList();
        var libraries = sources.Eligible.Select(i => new ChannelLibraryRef(i.LibraryId, false))
            .Concat(clips.Eligible.Select(i => new ChannelLibraryRef(i.LibraryId, true)))
            .DistinctBy(l => l.LibraryId)
            .OrderBy(l => l.LibraryId)
            .ToList();
        return new ChannelRating(rated.Count == 0 ? null : rated.Max(), all.Any(i => i.AgeRating is null), libraries);
    }

    /// <summary>
    /// Rating and libraries of a channel for its owner's current viewer (<see cref="IItemVisibilityCache"/>, admins without
    /// limits). Null when the channel does not exist or its owner has no viewer.
    /// </summary>
    public async Task<ChannelRating?> ComputeAsync(SnugshelfDbContext db, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var ownerId = await db.Channels.AsNoTracking().Where(c => c.Id == channelId).Select(c => (Guid?)c.OwnerUserId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (ownerId is not { } owner || await visibility.GetViewerAsync(owner, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return null;
        var entries = await db.ScheduleEntries.AsNoTracking()
            .Where(e => db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var presets = await db.FillerPresets.AsNoTracking()
            .Where(p => db.ChannelFillers.Any(f => f.FillerPresetId == p.Id && f.ChannelId == channelId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var sources = await SourceItemsAsync(db, kinds, viewer, entries, cancellationToken).ConfigureAwait(false);
        var clips = await ClipsAsync(db, kinds, viewer, presets, cancellationToken).ConfigureAwait(false);
        return Rate(sources, clips);
    }

    /// <summary>
    /// Writes the rating fields with <c>ExecuteUpdate</c> (<c>RatingStale = false</c>, neither <c>Version</c> nor
    /// <c>ScheduleVersion</c> raised) and replaces the <c>ChannelLibrary</c> rows, saving the context. Runs in the caller's
    /// transaction. False when the channel row is gone.
    /// </summary>
    public static async Task<bool> ApplyAsync(SnugshelfDbContext db, Guid channelId, ChannelRating rating, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rating);
        var updated = await db.Channels.Where(c => c.Id == channelId).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.AgeRating, rating.AgeRating)
            .SetProperty(c => c.HasUnrated, rating.HasUnrated)
            .SetProperty(c => c.RatingStale, false), cancellationToken).ConfigureAwait(false);
        if (updated == 0)
            return false;
        await db.ChannelLibraries.Where(l => l.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.ChannelLibraries.AddRange(rating.Libraries.Select(l => new ChannelLibrary { ChannelId = channelId, LibraryId = l.LibraryId, IsClipLibrary = l.IsClipLibrary }));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Channels the items reach: as entry source (the item, its season or its show), through a playlist entry, as a clip
    /// matching a used preset by library or tag (<see cref="ClipQueries.Matching"/>), or through a program that has not
    /// ended. Sorted by channel id. The clip match runs on the changed item ids, not on <see cref="ClipItemSourceAsync"/>:
    /// the mapping spans every owner, and the owner's rating is applied afterwards in <see cref="AffectedChannel.CanRaise"/>.
    /// </summary>
    public async Task<IReadOnlyList<AffectedChannel>> AffectedChannelsAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var now = time.GetUtcNow();
        var reached = new Dictionary<Guid, HashSet<Guid>>();
        var items = new Dictionary<Guid, (Guid? ParentId, Guid? GrandparentId, ItemKind Kind, int? Rating, bool Removed)>();
        List<(Guid ChannelId, Guid? LibraryId, string? Tag)>? presets = null;

        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            var rows = await (from i in db.Items.AsNoTracking()
                              where chunk.Contains(i.Id)
                              join p in db.Items on i.ParentId equals (Guid?)p.Id into parents
                              from p in parents.DefaultIfEmpty()
                              select new { i.Id, i.ParentId, Grandparent = p.ParentId, i.Kind, i.EffectiveAgeRating, Removed = i.RemovedAt != null })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
                items[row.Id] = (row.ParentId, row.Grandparent, row.Kind, row.EffectiveAgeRating, row.Removed);

            var sourceIds = rows.SelectMany(r => new[] { (Guid?)r.Id, r.ParentId, r.Grandparent }).Where(id => id is not null).Distinct().ToList();
            foreach (var sources in sourceIds.Chunk(ChunkSize))
            {
                var entries = await (from e in db.ScheduleEntries
                                     join b in db.ScheduleBlocks on e.BlockId equals b.Id
                                     where sources.Contains(e.SourceItemId)
                                     select new { b.ChannelId, e.SourceItemId })
                    .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var entry in entries)
                {
                    foreach (var row in rows.Where(r => r.Id == entry.SourceItemId || r.ParentId == entry.SourceItemId || r.Grandparent == entry.SourceItemId))
                        Reach(reached, entry.ChannelId, row.Id);
                }
            }

            var viaPlaylists = await (from pe in db.PlaylistEntries
                                      where chunk.Contains(pe.ItemId)
                                      join e in db.ScheduleEntries on (Guid?)pe.PlaylistId equals e.SourcePlaylistId
                                      join b in db.ScheduleBlocks on e.BlockId equals b.Id
                                      select new { b.ChannelId, pe.ItemId })
                .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var hit in viaPlaylists)
                Reach(reached, hit.ChannelId, hit.ItemId);

            var nullable = chunk.Select(id => (Guid?)id).ToList();
            var viaPrograms = await db.ChannelPrograms.AsNoTracking().Where(p => nullable.Contains(p.ItemId) && p.EndsAt > now)
                .Select(p => new { p.ChannelId, p.ItemId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var hit in viaPrograms)
                Reach(reached, hit.ChannelId, hit.ItemId!.Value);

            var clips = rows.Where(r => kinds.Has(r.Kind, ItemKindFlags.FillerCapable)).Select(r => r.Id).ToList();
            if (clips.Count == 0)
                continue;
            presets ??= [.. (await (from f in db.ChannelFillers
                                    join p in db.FillerPresets on f.FillerPresetId equals p.Id
                                    select new { f.ChannelId, p.ClipLibraryId, p.ClipTag })
                    .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(p => (p.ChannelId, p.ClipLibraryId, p.ClipTag))];
            foreach (var filter in presets.GroupBy(p => (p.LibraryId, p.Tag)))
            {
                var matched = await ClipQueries.Matching(db.Items.AsNoTracking().Where(i => clips.Contains(i.Id)), db.ClipTags, kinds, filter.Key.LibraryId, filter.Key.Tag)
                    .Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var clip in matched)
                {
                    foreach (var preset in filter)
                        Reach(reached, preset.ChannelId, clip);
                }
            }
        }

        return [.. reached.OrderBy(r => r.Key).Select(r => new AffectedChannel(r.Key,
            [.. r.Value.Where(id => items.TryGetValue(id, out var item) && !item.Removed).Select(id => items[id].Rating).Distinct().OrderBy(v => v)],
            false))];
    }

    /// <summary>
    /// Channels using one of the libraries, each possibly raising (the pending trigger set collapsed to libraries): a
    /// <c>ChannelLibrary</c> row, an entry or playlist entry on an item of the library, a preset with it as clip library;
    /// with <paramref name="anyClipLibrary"/> (or when one of the libraries is a filler library, D165) also every channel with
    /// a preset that picks by tag alone.
    /// </summary>
    public async Task<IReadOnlyList<AffectedChannel>> AffectedChannelsOfLibrariesAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> libraryIds,
        bool anyClipLibrary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(libraryIds);
        var fillerTypes = kinds.LibraryTypesWith(ItemKindFlags.FillerCapable);
        var channels = new HashSet<Guid>();
        foreach (var chunk in libraryIds.Distinct().Chunk(ChunkSize))
        {
            var items = db.Items.Where(i => chunk.Contains(i.LibraryId));
            var itemIds = items.Select(i => (Guid?)i.Id);
            var byLibrary = db.ChannelLibraries.Where(l => chunk.Contains(l.LibraryId)).Select(l => l.ChannelId);
            var byEntry = from e in db.ScheduleEntries
                          join b in db.ScheduleBlocks on e.BlockId equals b.Id
                          where itemIds.Contains(e.SourceItemId)
                          select b.ChannelId;
            var byPlaylist = from pe in db.PlaylistEntries
                             join e in db.ScheduleEntries on (Guid?)pe.PlaylistId equals e.SourcePlaylistId
                             join b in db.ScheduleBlocks on e.BlockId equals b.Id
                             where items.Any(i => i.Id == pe.ItemId)
                             select b.ChannelId;
            var byPreset = from f in db.ChannelFillers
                           join p in db.FillerPresets on f.FillerPresetId equals p.Id
                           where p.ClipLibraryId != null && chunk.Contains(p.ClipLibraryId.Value)
                           select f.ChannelId;
            channels.UnionWith(await byLibrary.Union(byEntry).Union(byPlaylist).Union(byPreset).ToListAsync(cancellationToken).ConfigureAwait(false));
            anyClipLibrary |= await db.Libraries.AnyAsync(l => chunk.Contains(l.Id) && fillerTypes.Contains(l.Type), cancellationToken)
                .ConfigureAwait(false);
        }
        if (anyClipLibrary)
        {
            channels.UnionWith(await (from f in db.ChannelFillers
                                      join p in db.FillerPresets on f.FillerPresetId equals p.Id
                                      where p.ClipLibraryId == null
                                      select f.ChannelId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        return [.. channels.Order().Select(id => new AffectedChannel(id, [], true))];
    }

    private static List<Guid?> Ids(IEnumerable<ScheduleEntry> entries, ScheduleSourceKind kind) =>
        [.. entries.Where(e => e.SourceKind == kind && e.SourceItemId is not null).Select(e => e.SourceItemId).Distinct()];

    private static void AddRows(Dictionary<Guid, ItemRow> target, IEnumerable<ItemRow> rows)
    {
        foreach (var row in rows)
            target[row.Id] = row;
    }

    private static void Reach(Dictionary<Guid, HashSet<Guid>> reached, Guid channelId, Guid itemId)
    {
        if (!reached.TryGetValue(channelId, out var set))
            reached[channelId] = set = [];
        set.Add(itemId);
    }

    /// <summary>The stored source kinds mapped to roles (D165): what an entry of <paramref name="source"/> may play.</summary>
    private static bool KindFits(IItemKinds kinds, ScheduleSourceKind source, ItemKind kind) => (source, kinds.Describe(kind)) switch
    {
        (_, null) => false,
        (ScheduleSourceKind.Movie, { } d) => d.Role == ItemKindRole.Standalone && d.Flags.HasFlag(ItemKindFlags.Listed),
        (ScheduleSourceKind.Episode or ScheduleSourceKind.Season or ScheduleSourceKind.Show, { } d) => d.Role == ItemKindRole.SeriesEntry,
        (ScheduleSourceKind.Playlist, { } d) => d.Role.IsPlayable() && d.Flags.HasFlag(ItemKindFlags.Progress),
        _ => false,
    };

    private static RatedItem Rated(ItemRow row) => new(row.Id, row.LibraryId, row.AgeRating);

    private static SourceItem ToSourceItem(IItemKinds kinds, ItemRow row, PlayableVersion version, IReadOnlyList<VersionChapter> chapters) => new(
        row.Id, version.VersionId, row.Kind, kinds.RoleOf(row.Kind), row.ShowId, row.SeasonNumber, row.Episode, row.Title, row.ShowTitle, version.RuntimeMs,
        row.CreatedAt, [.. chapters.Select(c => c.StartTicks / TimeSpan.TicksPerMillisecond)]);

    /// <summary>
    /// Items and series entries with their group and series. EF composes filters on the member-init projection, so callers
    /// filter by <see cref="ItemRow.ParentId"/> or <see cref="ItemRow.ShowId"/>.
    /// </summary>
    private static IQueryable<ItemRow> Rows(SnugshelfDbContext db, IItemKinds kinds) => Rows(db, kinds.WithRole(ItemKindRole.SeriesEntry));

    private static IQueryable<ItemRow> Rows(SnugshelfDbContext db, IReadOnlyList<ItemKind> entries) =>
        from i in db.Items.AsNoTracking()
        join s in db.Items on i.ParentId equals (Guid?)s.Id into seasons
        from s in seasons.DefaultIfEmpty()
        join sh in db.Items on s.ParentId equals (Guid?)sh.Id into shows
        from sh in shows.DefaultIfEmpty()
        select new ItemRow
        {
            Id = i.Id,
            Kind = i.Kind,
            LibraryId = i.LibraryId,
            ParentId = i.ParentId,
            ShowId = entries.Contains(i.Kind) ? (Guid?)sh.Id : null,
            ShowTitle = entries.Contains(i.Kind) ? sh.Title : null,
            SeasonNumber = entries.Contains(i.Kind) ? s.IndexNumber ?? i.ParentIndexNumber : null,
            Episode = entries.Contains(i.Kind) ? i.IndexNumber : null,
            Title = i.Title,
            SortKey = i.SortKey,
            AgeRating = i.EffectiveAgeRating,
            CreatedAt = i.CreatedAt,
            RemovedAt = i.RemovedAt,
        };

    /// <summary>
    /// The playable default version per item (only items that have one with a runtime of at least 1 s): versions, files
    /// and the streams of multi-part versions, one query each per chunk of 500 item ids.
    /// </summary>
    private static async Task<Dictionary<Guid, PlayableVersion>> PlayableAsync(SnugshelfDbContext db, IEnumerable<ItemRow> rows,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, PlayableVersion>();
        foreach (var chunk in rows.Where(r => r.RemovedAt is null).Select(r => r.Id).Distinct().Chunk(ChunkSize))
        {
            var versions = await db.MediaVersions.AsNoTracking().Where(v => chunk.Contains(v.ItemId) && v.RemovedAt == null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (versions.Count == 0)
                continue;
            var files = await db.MediaFiles.AsNoTracking()
                .Where(f => db.MediaVersions.Any(v => v.Id == f.MediaVersionId && v.RemovedAt == null && chunk.Contains(v.ItemId)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var multiPart = files.GroupBy(f => f.MediaVersionId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            var streams = multiPart.Count == 0
                ? []
                : await db.MediaStreams.AsNoTracking()
                    .Where(s => db.MediaFiles.Any(f => f.Id == s.MediaFileId && db.MediaVersions.Any(v => v.Id == f.MediaVersionId
                        && v.RemovedAt == null && chunk.Contains(v.ItemId))
                        && db.MediaFiles.Count(other => other.MediaVersionId == f.MediaVersionId) > 1))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);

            var streamsByFile = streams.ToLookup(s => s.MediaFileId);
            var filesByVersion = files.ToLookup(f => f.MediaVersionId);
            foreach (var version in versions)
            {
                foreach (var file in filesByVersion[version.Id])
                {
                    file.Streams.AddRange(streamsByFile[file.Id]);
                    version.Files.Add(file);
                }
            }
            foreach (var item in versions.GroupBy(v => v.ItemId))
            {
                if (MediaParts.DefaultVersion(item) is not { } chosen || !MediaParts.Playable(chosen))
                    continue;
                if (RuntimeTicks(chosen) is { } ticks && ticks >= MinRuntimeTicks)
                    result[item.Key] = new PlayableVersion(chosen.Id, ticks / TimeSpan.TicksPerMillisecond);
            }
        }
        return result;
    }

    /// <summary>Sum of the parts' runtimes for a multi-part version (all needed), a single file falls back to the version.</summary>
    private static long? RuntimeTicks(MediaVersion version)
    {
        if (!MediaParts.IsMultiPart(version))
            return (version.Files[0].Runtime ?? version.Runtime)?.Ticks;
        var parts = MediaParts.Ordered(version);
        return parts.All(p => p.Runtime is not null) ? parts.Sum(p => p.Runtime!.Value.Ticks) : null;
    }

    private sealed record PlayableVersion(Guid VersionId, long RuntimeMs);

    private sealed class ItemRow
    {
        public Guid Id { get; init; }

        public ItemKind Kind { get; init; }

        public Guid LibraryId { get; init; }

        public Guid? ParentId { get; init; }

        public Guid? ShowId { get; init; }

        public string? ShowTitle { get; init; }

        public int? SeasonNumber { get; init; }

        public int? Episode { get; init; }

        public string Title { get; init; } = "";

        public string SortKey { get; init; } = "";

        public int? AgeRating { get; init; }

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset? RemovedAt { get; init; }
    }
}
