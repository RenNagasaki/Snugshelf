using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data.Items;
using Snugshelf.Data.Playback;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.LiveTv;

/// <summary>Registration of the Live TV data participants (D136), called from <c>AddSnugshelfItemPurge</c> after the playback participants.</summary>
public static class LiveTvDataServices
{
    public static IServiceCollection AddSnugshelfLiveTvData(this IServiceCollection services)
    {
        services.AddSingleton<IChannelScheduleRequests, ChannelScheduleRequests>();
        services.AddSingleton<IItemPurgeParticipant, LiveTvPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, LiveTvMergeParticipant>();
        return services;
    }
}

/// <summary>
/// Channel rows of items, also removed ones (direct item reader, listed in <c>ItemVisibilityTests</c>). Every Live TV
/// query of hard deletion and merge that joins <c>db.Items</c> lives here.
/// </summary>
internal static class LiveTvRows
{
    private const int ChunkSize = 500;

    /// <summary>
    /// Channels with a schedule entry or a program on an item of the library, a <see cref="ChannelLibrary"/> row on it or a
    /// filler preset using it as clip library (superset of what a hard deletion in the library touches).
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ChannelsOfLibraryAsync(SnugshelfDbContext db, Guid libraryId, CancellationToken cancellationToken)
    {
        var items = db.Items.Where(i => i.LibraryId == libraryId).Select(i => (Guid?)i.Id);
        var byEntry = from e in db.ScheduleEntries
                      join b in db.ScheduleBlocks on e.BlockId equals b.Id
                      where items.Contains(e.SourceItemId)
                      select b.ChannelId;
        var byProgram = db.ChannelPrograms.Where(p => items.Contains(p.ItemId)).Select(p => p.ChannelId);
        return await byEntry.Union(byProgram).Union(ChannelsUsingLibrary(db, libraryId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Channels with a schedule entry on one of <paramref name="itemIds"/> or a program playing one of them; with
    /// <paramref name="programsEndingAfter"/> only programs that end after it count.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ChannelsOfItemsAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds,
        DateTimeOffset? programsEndingAfter, CancellationToken cancellationToken)
    {
        var ids = itemIds.Select(i => (Guid?)i).ToList();
        var byEntry = from e in db.ScheduleEntries
                      join b in db.ScheduleBlocks on e.BlockId equals b.Id
                      where ids.Contains(e.SourceItemId)
                      select b.ChannelId;
        var programs = db.ChannelPrograms.Where(p => ids.Contains(p.ItemId));
        if (programsEndingAfter is { } after)
            programs = programs.Where(p => p.EndsAt > after);
        return await byEntry.Union(programs.Select(p => p.ChannelId)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Channels with an audio pin on one of <paramref name="itemIds"/> (D143). Only for lock keys: a pin never makes a
    /// channel rebuild, so <see cref="ChannelsOfItemsAsync"/> leaves pins out.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ChannelsPinningAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<Guid>();
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            result.UnionWith(await db.ChannelAudioPins.Where(p => chunk.Contains(p.ItemId)).Select(p => p.ChannelId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        return [.. result];
    }

    /// <summary>Channels with an audio pin on an item of the library, for the lock keys of a hard deletion in it.</summary>
    public static async Task<IReadOnlyList<Guid>> ChannelsPinningLibraryAsync(SnugshelfDbContext db, Guid libraryId,
        CancellationToken cancellationToken)
    {
        var items = db.Items.Where(i => i.LibraryId == libraryId).Select(i => i.Id);
        return await db.ChannelAudioPins.Where(p => items.Contains(p.ItemId)).Select(p => p.ChannelId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Channels with a <see cref="ChannelLibrary"/> row on the library or a filler whose preset uses it as clip library.</summary>
    public static IQueryable<Guid> ChannelsUsingLibrary(SnugshelfDbContext db, Guid libraryId)
    {
        var bySource = db.ChannelLibraries.Where(l => l.LibraryId == libraryId).Select(l => l.ChannelId);
        var byFiller = from f in db.ChannelFillers
                       join p in db.FillerPresets on f.FillerPresetId equals p.Id
                       where p.ClipLibraryId == libraryId
                       select f.ChannelId;
        return bySource.Union(byFiller);
    }
}

/// <summary>
/// Hard deletion (D53, D136 "Hard deletion"): never refuses, never touches sessions (the playback participant ends and
/// deletes them). Per affected channel the running program is nulled only when it plays a purged item, every later
/// program is deleted, the entries, clip tags and audio pins of the items go, and <c>RebuildFrom(now)</c> is recorded in
/// <see cref="SnugshelfDbContext.ChannelRebuilds"/>. The final <c>library-delete</c> batch marks every channel using the
/// library as source or clip library <c>RatingStale</c> and records a rebuild before the cascades run.
/// </summary>
public sealed class LiveTvPurgeParticipant(TimeProvider time) : IItemPurgeParticipant
{
    public string Module => "livetv";

    public async Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (reason == PurgeReason.FolderRemove)
            return [];
        var channels = await LiveTvRows.ChannelsOfLibraryAsync(db, libraryId, cancellationToken).ConfigureAwait(false);
        var pinning = await LiveTvRows.ChannelsPinningLibraryAsync(db, libraryId, cancellationToken).ConfigureAwait(false);
        return [.. channels.Union(pinning).Select(JobLockKeys.Channel)];
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.Reason == PurgeReason.FolderRemove)
            return counters;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var rebuilt = new HashSet<Guid>();
        long programs = 0, entries = 0, pins = 0;

        if (batch.ItemIds.Count > 0)
        {
            var ids = batch.ItemIds.ToList();
            var nullable = ids.Select(i => (Guid?)i).ToList();
            var affected = (await LiveTvRows.ChannelsOfItemsAsync(db, ids, now, cancellationToken).ConfigureAwait(false)).ToList();
            if (affected.Count > 0)
            {
                programs += await db.ChannelPrograms
                    .Where(p => affected.Contains(p.ChannelId) && p.StartsAt <= now && p.EndsAt > now && nullable.Contains(p.ItemId))
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(p => p.ItemId, (Guid?)null)
                        .SetProperty(p => p.MediaVersionId, (Guid?)null), cancellationToken).ConfigureAwait(false);
                programs += await db.ChannelPrograms.Where(p => affected.Contains(p.ChannelId) && p.StartsAt > now)
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                rebuilt.UnionWith(affected);
            }
            entries = await db.ScheduleEntries.Where(e => nullable.Contains(e.SourceItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.ClipTags.Where(t => ids.Contains(t.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            pins = await db.ChannelAudioPins.Where(p => ids.Contains(p.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        if (batch.Reason == PurgeReason.LibraryDelete && batch.IsFinal)
        {
            var users = await LiveTvRows.ChannelsUsingLibrary(db, batch.LibraryId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (users.Count > 0)
            {
                await db.Channels.Where(c => users.Contains(c.Id))
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true), cancellationToken).ConfigureAwait(false);
                rebuilt.UnionWith(users);
            }
        }

        foreach (var channelId in rebuilt)
            db.ChannelRebuilds.Add(channelId, now);
        if (entries > 0)
            counters["livetv.entries"] = entries;
        if (programs > 0)
            counters["livetv.programs"] = programs;
        if (rebuilt.Count > 0)
            counters["livetv.channels"] = rebuilt.Count;
        if (pins > 0)
            counters["livetv.audioPins"] = pins;
        return counters;
    }
}

/// <summary>
/// Merge after D67 (D136 "Hard deletion, merge, user deletion"): schedule entries and every program (past and future) of
/// a pair move to the target, clip tags become the union, audio pins move unless the channel already pins the target
/// (D143; the channels pinning a source are locked too). Never refuses.
/// </summary>
public sealed class LiveTvMergeParticipant : IItemMergeParticipant
{
    public string Module => "livetv";

    public async Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var from = merge.Pairs.Select(p => p.FromItemId).ToList();
        var channels = await LiveTvRows.ChannelsOfItemsAsync(db, from, null, cancellationToken).ConfigureAwait(false);
        var pinning = await LiveTvRows.ChannelsPinningAsync(db, from, cancellationToken).ConfigureAwait(false);
        return [.. channels.Union(pinning).Select(JobLockKeys.Channel)];
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long entries = 0, programs = 0, tags = 0, pins = 0;
        foreach (var pair in merge.Pairs)
        {
            Guid? from = pair.FromItemId;
            Guid? into = pair.IntoItemId;
            entries += await db.ScheduleEntries.Where(e => e.SourceItemId == from)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SourceItemId, into), cancellationToken).ConfigureAwait(false);
            programs += await db.ChannelPrograms.Where(p => p.ItemId == from)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.ItemId, into), cancellationToken).ConfigureAwait(false);

            // Duplicates first, otherwise moving would break the key (ItemId, Tag).
            var existing = await db.ClipTags.Where(t => t.ItemId == pair.IntoItemId).Select(t => t.Tag)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (existing.Count > 0)
            {
                await db.ClipTags.Where(t => t.ItemId == pair.FromItemId && existing.Contains(t.Tag))
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            tags += await db.ClipTags.Where(t => t.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);

            // The target's own pin wins; moving the source pin would break the key (ChannelId, ItemId).
            var pinnedOnTarget = await db.ChannelAudioPins.Where(p => p.ItemId == pair.IntoItemId).Select(p => p.ChannelId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (pinnedOnTarget.Count > 0)
            {
                await db.ChannelAudioPins.Where(p => p.ItemId == pair.FromItemId && pinnedOnTarget.Contains(p.ChannelId))
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            pins += await db.ChannelAudioPins.Where(p => p.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);
        }
        if (entries > 0)
            counters["livetv.entries"] = entries;
        if (programs > 0)
            counters["livetv.programs"] = programs;
        if (tags > 0)
            counters["livetv.clipTags"] = tags;
        if (pins > 0)
            counters["livetv.audioPins"] = pins;
        return counters;
    }
}

/// <summary>
/// Deletion table (ARCHITECTURE section 7, D136 "User deletion"), order 15 between the sessions (10) and the devices (20):
/// open sessions of the user's channels end <see cref="SessionEndReason.Revoked"/> (reported through
/// <c>db.SessionEndings</c>); presets used by another owner's channel move to the owner of the earliest-created such
/// channel (ties by channel id); then the user's channels with their cascades and the remaining presets go. The user's
/// <see cref="ChannelMember"/> rows go by cascade with the user.
/// </summary>
internal sealed class LiveTvUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } =
        ["Channel", "ChannelMember", "ChannelLibrary", "ScheduleBlock", "ScheduleEntry", "SourcePosition", "ChannelFiller", "ChannelProgram", "ChannelAudioPin", "FillerPreset"];

    public int Order => 15;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var userId = context.UserId;
        var channels = await db.Channels.Where(c => c.OwnerUserId == userId).Select(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (channels.Count > 0)
        {
            var sessions = db.PlaybackSessions.Where(s => s.ChannelId != null && channels.Contains(s.ChannelId.Value));
            await PlaybackSessionCleanup.CloseOpenAsync(db, sessions, SessionEndReason.Revoked, context.Now, cancellationToken).ConfigureAwait(false);
        }

        var usedElsewhere = await (from f in db.ChannelFillers
                                   join p in db.FillerPresets on f.FillerPresetId equals p.Id
                                   join c in db.Channels on f.ChannelId equals c.Id
                                   where p.OwnerUserId == userId && c.OwnerUserId != userId
                                   select new { PresetId = p.Id, c.OwnerUserId, c.CreatedAt, ChannelId = c.Id })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = SnugshelfDbContext.TruncateToMicroseconds(context.Now);
        foreach (var preset in usedElsewhere.GroupBy(u => u.PresetId))
        {
            var heir = preset.OrderBy(u => u.CreatedAt).ThenBy(u => u.ChannelId).First().OwnerUserId;
            await db.FillerPresets.Where(p => p.Id == preset.Key).ExecuteUpdateAsync(u => u
                .SetProperty(p => p.OwnerUserId, heir)
                .SetProperty(p => p.UpdatedAt, now)
                .SetProperty(p => p.Version, p => p.Version + 1), cancellationToken).ConfigureAwait(false);
        }

        if (channels.Count > 0)
            await db.Channels.Where(c => c.OwnerUserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.FillerPresets.Where(p => p.OwnerUserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
