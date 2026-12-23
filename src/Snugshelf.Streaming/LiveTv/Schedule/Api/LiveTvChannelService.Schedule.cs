using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Schedule read and full replace (work package "Channels", decisions BLK-3, Q5): new or changed sources need the owner's
/// full viewer (403 <c>channel.source_forbidden</c>), playlists and presets must be the owner's own (400
/// <c>schedule.invalid</c>); a kept entry with an unchanged source and a kept filler are exempt, so entries and fillers
/// the owner lost (also after a transfer) may stay and be deleted. The write raises <c>ScheduleVersion</c> with a
/// conditional update, sets <c>RatingStale</c> in the same transaction and requests <c>RebuildFrom(now)</c>.
/// </summary>
public sealed partial class LiveTvChannelService
{
    public async Task<LiveTvResult<ScheduleView>> GetScheduleAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (Gate<ScheduleView>(viewer, row, edit: true) is { } failure)
            return failure;
        return LiveTvResult<ScheduleView>.Ok(await ReadScheduleAsync(db, viewer, row!.Channel, cancellationToken).ConfigureAwait(false));
    }

    public async Task<LiveTvResult<ScheduleView>> ReplaceScheduleAsync(ItemViewer viewer, Guid channelId, ScheduleView schedule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(schedule);
        schedule = ScheduleValidator.Normalize(schedule);
        ChannelWithAudience before;
        ChannelWithAudience? after;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<ScheduleView>(viewer, row, edit: true) is { } failure)
                return failure;
            before = row!;
            if (schedule.Version != before.Channel.ScheduleVersion)
                return VersionConflict<ScheduleView>();
            var stored = await StoredScheduleAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (ScheduleValidator.Validate(schedule, stored.Blocks.Select(b => b.Id).ToHashSet(), stored.Entries.Keys.ToHashSet()) is { } shape)
                return ScheduleInvalid(shape);
            if (await CheckReferencesAsync(db, before.Channel.OwnerUserId, schedule, stored, cancellationToken).ConfigureAwait(false) is { } reference)
                return reference;

            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                var expected = schedule.Version;
                var raised = await db.Channels.Where(c => c.Id == channelId && c.ScheduleVersion == expected).ExecuteUpdateAsync(u => u
                    .SetProperty(c => c.ScheduleVersion, c => c.ScheduleVersion + 1)
                    .SetProperty(c => c.RatingStale, true), cancellationToken).ConfigureAwait(false);
                if (raised == 0)
                    return VersionConflict<ScheduleView>();
                await WriteScheduleAsync(db, channelId, schedule, stored, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            db.ChangeTracker.Clear();
            after = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        }
        if (after is null)
            return NotFound<ScheduleView>();
        events.Updated(channelId, before.Audience, after.Audience);
        await RequestAsync(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.RebuildFrom, time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        await using var read = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return LiveTvResult<ScheduleView>.Ok(await ReadScheduleAsync(read, viewer, after.Channel, cancellationToken).ConfigureAwait(false));
    }

    private sealed record StoredSchedule(
        IReadOnlyList<ScheduleBlock> Blocks,
        IReadOnlyDictionary<Guid, ScheduleEntry> Entries,
        IReadOnlyList<ChannelFiller> Fillers)
    {
        public bool KeepsSource(ScheduleEntryView entry) =>
            entry.Id is { } id && Entries.TryGetValue(id, out var old)
            && old.SourceKind == entry.SourceKind && old.SourceItemId == entry.SourceItemId && old.SourcePlaylistId == entry.SourcePlaylistId;

        public bool KeepsFiller(Guid? blockId, ChannelFillerView filler) =>
            Fillers.Any(f => f.BlockId == blockId && f.Role == filler.Role && f.FillerPresetId == filler.FillerPresetId);
    }

    private static async Task<StoredSchedule> StoredScheduleAsync(SnugshelfDbContext db, Guid channelId, CancellationToken cancellationToken)
    {
        var blocks = await db.ScheduleBlocks.AsNoTracking().Where(b => b.ChannelId == channelId).OrderBy(b => b.Index)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var entries = await db.ScheduleEntries.AsNoTracking()
            .Where(e => db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var fillers = await db.ChannelFillers.AsNoTracking().Where(f => f.ChannelId == channelId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new StoredSchedule(blocks, entries.ToDictionary(e => e.Id), fillers);
    }

    /// <summary>Playlists and presets of the owner (400), roles equal to the preset role (400), sources the owner can see (403).</summary>
    private async Task<LiveTvResult<ScheduleView>?> CheckReferencesAsync(SnugshelfDbContext db, Guid ownerUserId, ScheduleView schedule,
        StoredSchedule stored, CancellationToken cancellationToken)
    {
        var located = Locate(schedule).ToList();

        var playlistIds = located.Where(l => l.Entry.SourceKind == ScheduleSourceKind.Playlist && !stored.KeepsSource(l.Entry))
            .Select(l => l.Entry.SourcePlaylistId!.Value).Distinct().ToList();
        var ownPlaylists = new HashSet<Guid>();
        foreach (var chunk in playlistIds.Chunk(ChunkSize))
        {
            ownPlaylists.UnionWith(await db.Playlists.AsNoTracking().Where(p => chunk.Contains(p.Id) && p.UserId == ownerUserId).Select(p => p.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        foreach (var (path, entry) in located)
        {
            if (entry.SourceKind == ScheduleSourceKind.Playlist && !stored.KeepsSource(entry) && !ownPlaylists.Contains(entry.SourcePlaylistId!.Value))
                return ScheduleInvalid(new FieldError(path + ".sourcePlaylistId", "Only the owner's own playlists.",
                    ProblemText.Of("problems.schedule.invalid.playlist_not_own")));
        }

        var fillers = LocateFillers(schedule).ToList();
        var presetIds = fillers.Select(f => f.Filler.FillerPresetId).Distinct().ToList();
        var presets = new Dictionary<Guid, (Guid OwnerUserId, FillerRole Role)>();
        foreach (var chunk in presetIds.Chunk(ChunkSize))
        {
            foreach (var preset in await db.FillerPresets.AsNoTracking().Where(p => chunk.Contains(p.Id))
                .Select(p => new { p.Id, p.OwnerUserId, p.Role }).ToListAsync(cancellationToken).ConfigureAwait(false))
                presets[preset.Id] = (preset.OwnerUserId, preset.Role);
        }
        foreach (var (path, blockId, filler) in fillers)
        {
            if (!presets.TryGetValue(filler.FillerPresetId, out var preset)
                || (preset.OwnerUserId != ownerUserId && !stored.KeepsFiller(blockId, filler)))
                return ScheduleInvalid(new FieldError(path + ".fillerPresetId", "Only the owner's own filler presets.",
                    ProblemText.Of("problems.schedule.invalid.filler_preset_not_own")));
            if (preset.Role != filler.Role)
                return ScheduleInvalid(new FieldError(path + ".role", "The role must be the role of the filler preset.",
                    ProblemText.Of("problems.schedule.invalid.filler_role_mismatch")));
        }

        var checkedSources = located.Where(l => l.Entry.SourceKind != ScheduleSourceKind.Playlist && !stored.KeepsSource(l.Entry)).ToList();
        if (checkedSources.Count == 0)
            return null;
        var owner = await visibility.GetViewerAsync(ownerUserId, cancellationToken).ConfigureAwait(false);
        var visible = owner is null
            ? new Dictionary<Guid, ItemKind>()
            : await KindsAsync(db, owner, [.. checkedSources.Select(l => l.Entry.SourceItemId!.Value)], cancellationToken).ConfigureAwait(false);
        foreach (var (path, entry) in checkedSources)
        {
            if (!visible.TryGetValue(entry.SourceItemId!.Value, out var kind) || !SourceFits(entry.SourceKind, kind))
            {
                return LiveTvFields.Fail<ScheduleView>(StatusCodes.Status403Forbidden, LiveTvErrors.SourceForbidden, path + ".sourceItemId",
                    "The owner cannot see this source, or it is not of the source kind.", ProblemText.Of("problems.channel.source_forbidden"));
            }
        }
        return null;
    }

    private static async Task WriteScheduleAsync(SnugshelfDbContext db, Guid channelId, ScheduleView schedule, StoredSchedule stored,
        CancellationToken cancellationToken)
    {
        // Indexes are unique per channel and per block: move the kept rows out of the way before the new order is saved.
        await db.ScheduleBlocks.Where(b => b.ChannelId == channelId).ExecuteUpdateAsync(u => u.SetProperty(b => b.Index, b => -1 - b.Index),
            cancellationToken).ConfigureAwait(false);
        await db.ScheduleEntries.Where(e => db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId))
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Index, e => -1 - e.Index), cancellationToken).ConfigureAwait(false);
        await db.ChannelFillers.Where(f => f.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var changedSources = schedule.Blocks.SelectMany(b => b.Entries)
            .Where(e => e.Id is { } id && stored.Entries.ContainsKey(id) && !stored.KeepsSource(e))
            .Select(e => e.Id!.Value).ToList();
        foreach (var chunk in changedSources.Chunk(ChunkSize))
            await db.SourcePositions.Where(p => chunk.Contains(p.EntryId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var blocks = await db.ScheduleBlocks.Where(b => b.ChannelId == channelId).ToDictionaryAsync(b => b.Id, cancellationToken).ConfigureAwait(false);
        var entries = await db.ScheduleEntries.Where(e => db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId))
            .ToDictionaryAsync(e => e.Id, cancellationToken).ConfigureAwait(false);
        var keptEntries = new HashSet<Guid>();
        var keptBlocks = new HashSet<Guid>();

        for (var b = 0; b < schedule.Blocks.Count; b++)
        {
            var view = schedule.Blocks[b];
            ScheduleBlock block;
            if (view.Id is { } blockId)
            {
                block = blocks[blockId];
                keptBlocks.Add(blockId);
            }
            else
            {
                block = new ScheduleBlock { ChannelId = channelId };
                db.ScheduleBlocks.Add(block);
            }
            block.Index = b;
            block.Name = Trimmed(view.Name);
            block.Days = view.Days.Aggregate(WeekDays.None, (mask, day) => mask | ScheduleCalendar.DayFlag(day));
            block.StartLocal = view.StartLocal;
            for (var e = 0; e < view.Entries.Count; e++)
            {
                var source = view.Entries[e];
                ScheduleEntry entry;
                if (source.Id is { } entryId)
                {
                    entry = entries[entryId];
                    keptEntries.Add(entryId);
                }
                else
                {
                    entry = new ScheduleEntry();
                    db.ScheduleEntries.Add(entry);
                }
                entry.BlockId = block.Id;
                entry.Index = e;
                entry.SourceKind = source.SourceKind;
                entry.SourceItemId = source.SourceItemId;
                entry.SourcePlaylistId = source.SourcePlaylistId;
                entry.Order = source.Order;
                entry.PlayMode = source.PlayMode;
                entry.Count = source.Count;
                entry.DurationMinutes = source.DurationMinutes;
                entry.FixedStartLocal = source.FixedStartLocal;
                entry.MinRepeatDistance = source.MinRepeatDistance;
                entry.CustomTitle = Trimmed(source.CustomTitle);
                entry.KeepMultiPartTogether = source.KeepMultiPartTogether;
            }
            db.ChannelFillers.AddRange((view.Fillers ?? []).Select(f => new ChannelFiller
            {
                ChannelId = channelId, Role = f.Role, FillerPresetId = f.FillerPresetId, BlockId = block.Id,
            }));
        }
        db.ChannelFillers.AddRange((schedule.Fillers ?? []).Select(f => new ChannelFiller { ChannelId = channelId, Role = f.Role, FillerPresetId = f.FillerPresetId }));
        db.ScheduleEntries.RemoveRange(entries.Values.Where(e => !keptEntries.Contains(e.Id)));
        db.ScheduleBlocks.RemoveRange(blocks.Values.Where(b => !keptBlocks.Contains(b.Id)));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ScheduleView> ReadScheduleAsync(SnugshelfDbContext db, ItemViewer caller, Snugshelf.Core.Entities.Channel channel,
        CancellationToken cancellationToken)
    {
        var stored = await StoredScheduleAsync(db, channel.Id, cancellationToken).ConfigureAwait(false);
        var itemIds = stored.Entries.Values.Where(e => e.SourceItemId is not null).Select(e => e.SourceItemId!.Value).Distinct().ToList();
        var titles = await TitlesAsync(db, caller, itemIds, cancellationToken).ConfigureAwait(false);
        var owner = caller.UserId == channel.OwnerUserId ? caller : await visibility.GetViewerAsync(channel.OwnerUserId, cancellationToken).ConfigureAwait(false);
        var ownerKinds = owner is null
            ? new Dictionary<Guid, ItemKind>()
            : await KindsAsync(db, owner, itemIds, cancellationToken).ConfigureAwait(false);
        var playlistIds = stored.Entries.Values.Where(e => e.SourcePlaylistId is not null).Select(e => e.SourcePlaylistId!.Value).Distinct().ToList();
        var playlists = new Dictionary<Guid, (Guid UserId, string Name)>();
        foreach (var chunk in playlistIds.Chunk(ChunkSize))
        {
            foreach (var playlist in await db.Playlists.AsNoTracking().Where(p => chunk.Contains(p.Id)).Select(p => new { p.Id, p.UserId, p.Name })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                playlists[playlist.Id] = (playlist.UserId, playlist.Name);
        }

        ScheduleEntryView Entry(ScheduleEntry e)
        {
            string? title;
            bool forbidden;
            if (e.SourceKind == ScheduleSourceKind.Playlist)
            {
                var found = e.SourcePlaylistId is { } playlistId && playlists.TryGetValue(playlistId, out var playlist) ? playlist : default;
                title = found.Name;
                forbidden = found.Name is null || found.UserId != channel.OwnerUserId;
            }
            else
            {
                title = e.SourceItemId is { } itemId && titles.TryGetValue(itemId, out var itemTitle) ? itemTitle : null;
                forbidden = e.SourceItemId is not { } id || !ownerKinds.TryGetValue(id, out var kind) || !SourceFits(e.SourceKind, kind);
            }
            return new ScheduleEntryView(e.Id, e.SourceKind, e.SourceItemId, e.SourcePlaylistId, e.Order, e.PlayMode, e.Count, e.DurationMinutes,
                e.FixedStartLocal, e.MinRepeatDistance, e.CustomTitle, e.KeepMultiPartTogether, title, forbidden);
        }

        var entriesByBlock = stored.Entries.Values.ToLookup(e => e.BlockId);
        var fillersByBlock = stored.Fillers.ToLookup(f => f.BlockId);
        var blocks = stored.Blocks.Select(b => new ScheduleBlockView(b.Id, b.Name, Days(b.Days), b.StartLocal,
            [.. entriesByBlock[b.Id].OrderBy(e => e.Index).Select(Entry)],
            [.. fillersByBlock[b.Id].OrderBy(f => f.Role).Select(f => new ChannelFillerView(f.Role, f.FillerPresetId))])).ToList();
        var channelWide = stored.Fillers.Where(f => f.BlockId is null).OrderBy(f => f.Role).Select(f => new ChannelFillerView(f.Role, f.FillerPresetId)).ToList();
        return new ScheduleView(blocks, channelWide, channel.ScheduleVersion);
    }

    private static IReadOnlyList<DayOfWeek> Days(WeekDays days) =>
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday }
            .Where(d => days.HasFlag(ScheduleCalendar.DayFlag(d)))];

    private static async Task<Dictionary<Guid, string>> TitlesAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        var visible = db.VisibleItemsFor(viewer);
        foreach (var chunk in itemIds.Chunk(ChunkSize))
        {
            foreach (var item in await visible.Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.Title }).ToListAsync(cancellationToken).ConfigureAwait(false))
                result[item.Id] = item.Title;
        }
        return result;
    }

    private static async Task<Dictionary<Guid, ItemKind>> KindsAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ItemKind>();
        var visible = db.VisibleItemsFor(viewer);
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            foreach (var item in await visible.Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.Kind }).ToListAsync(cancellationToken).ConfigureAwait(false))
                result[item.Id] = item.Kind;
        }
        return result;
    }

    /// <summary>Whether an item of <paramref name="kind"/> is a source of <paramref name="source"/> (stored kinds mapped to roles, D165).</summary>
    private bool SourceFits(ScheduleSourceKind source, ItemKind kind) => (source, kinds.Describe(kind)) switch
    {
        (_, null) => false,
        (ScheduleSourceKind.Movie, { } d) => d.Role == ItemKindRole.Standalone && d.Flags.HasFlag(ItemKindFlags.Listed),
        (ScheduleSourceKind.Episode, { } d) => d.Role == ItemKindRole.SeriesEntry,
        (ScheduleSourceKind.Season, { } d) => d.Role == ItemKindRole.SeriesGroup,
        (ScheduleSourceKind.Show, { } d) => d.Role == ItemKindRole.Series,
        _ => false,
    };

    private static IEnumerable<(string Path, ScheduleEntryView Entry)> Locate(ScheduleView schedule)
    {
        for (var b = 0; b < schedule.Blocks.Count; b++)
        {
            for (var e = 0; e < schedule.Blocks[b].Entries.Count; e++)
                yield return (ScheduleValidator.Path(ScheduleValidator.Path("blocks", b) + ".entries", e), schedule.Blocks[b].Entries[e]);
        }
    }

    private static IEnumerable<(string Path, Guid? BlockId, ChannelFillerView Filler)> LocateFillers(ScheduleView schedule)
    {
        for (var f = 0; f < (schedule.Fillers?.Count ?? 0); f++)
            yield return (ScheduleValidator.Path("fillers", f), null, schedule.Fillers![f]);
        for (var b = 0; b < schedule.Blocks.Count; b++)
        {
            var fillers = schedule.Blocks[b].Fillers ?? [];
            for (var f = 0; f < fillers.Count; f++)
                yield return (ScheduleValidator.Path(ScheduleValidator.Path("blocks", b) + ".fillers", f), schedule.Blocks[b].Id ?? Guid.Empty, fillers[f]);
        }
    }

    private static LiveTvResult<ScheduleView> ScheduleInvalid(FieldError error) => error.Fail<ScheduleView>(LiveTvErrors.ScheduleInvalid);
}
