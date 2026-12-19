using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Security;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.History;

/// <summary>
/// Harte Löschung (D53): <c>UserItemState</c> und die Session- und Manual-Events der Items. Import-Events räumt ab M3.5
/// der Teilnehmer des Imports ab (parken statt löschen), bis dahin gibt es keine. Lehnt nie ab.
/// </summary>
public sealed class HistoryPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "history";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.ItemIds.Count == 0)
            return counters;
        var ids = batch.ItemIds.ToList();
        var events = await db.PlayEvents
            .Where(e => e.ItemId != null && ids.Contains(e.ItemId.Value) && (e.Origin == PlayOrigin.Session || e.Origin == PlayOrigin.Manual))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var states = await db.UserItemStates.Where(s => ids.Contains(s.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (events > 0)
            counters["history.playEvents"] = events;
        if (states > 0)
            counters["history.userItemStates"] = states;
        return counters;
    }
}

/// <summary>
/// Zusammenführen nach D67 (M2 Welle 0a): Events wandern ans Ziel, <c>UserItemState</c> wird je User zusammengeführt
/// (Review <c>2026-11-21-m2-plans</c> M-2): <c>Favorite</c> = eines von beiden, <c>Rating</c> vom Ziel, sonst von der
/// Quelle, <c>Watched</c>/<c>WatchedChangedAt</c> von der Zeile mit dem späteren <c>WatchedChangedAt</c> (ohne Wert
/// gewinnt gesehen), <c>PositionTicks</c> von der Zeile mit dem späteren <c>LastPlayedAt</c>, <c>LastResumedAt</c> das
/// Maximum. <c>PlayCount</c>/<c>LastPlayedAt</c> danach über <see cref="IPlayCountRebuilder"/>. Lehnt nie ab.
/// </summary>
public sealed class HistoryMergeParticipant(IPlayCountRebuilder rebuilder) : IItemMergeParticipant
{
    public string Module => "history";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long movedEvents = 0;
        long mergedStates = 0;
        var targets = new HashSet<Guid>();
        foreach (var pair in merge.Pairs)
        {
            movedEvents += await db.PlayEvents.Where(e => e.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);

            var from = await db.UserItemStates.Where(s => s.ItemId == pair.FromItemId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (from.Count == 0)
            {
                targets.Add(pair.IntoItemId);
                continue;
            }
            var users = from.Select(s => s.UserId).ToList();
            var into = await db.UserItemStates.Where(s => s.ItemId == pair.IntoItemId && users.Contains(s.UserId))
                .ToDictionaryAsync(s => s.UserId, cancellationToken).ConfigureAwait(false);
            foreach (var source in from)
            {
                if (into.TryGetValue(source.UserId, out var target))
                    Combine(source, target);
                else
                    db.UserItemStates.Add(CopyTo(source, pair.IntoItemId));
                db.UserItemStates.Remove(source);
                mergedStates++;
            }
            targets.Add(pair.IntoItemId);
        }

        if (targets.Count > 0)
            await rebuilder.RebuildAsync(db, null, targets, cancellationToken).ConfigureAwait(false);
        if (movedEvents > 0)
            counters["history.playEvents"] = movedEvents;
        if (mergedStates > 0)
            counters["history.userItemStates"] = mergedStates;
        return counters;
    }

    private static UserItemState CopyTo(UserItemState source, Guid itemId) => new()
    {
        UserId = source.UserId,
        ItemId = itemId,
        PositionTicks = source.PositionTicks,
        LastPlayedAt = source.LastPlayedAt,
        LastResumedAt = source.LastResumedAt,
        Watched = source.Watched,
        WatchedChangedAt = source.WatchedChangedAt,
        Rating = source.Rating,
        Favorite = source.Favorite,
        WatchlistAddedAt = source.WatchlistAddedAt,
    };

    private static void Combine(UserItemState source, UserItemState target)
    {
        target.Favorite |= source.Favorite;
        if (source.WatchlistAddedAt is { } added && (target.WatchlistAddedAt is null || added < target.WatchlistAddedAt))
            target.WatchlistAddedAt = added;
        target.Rating ??= source.Rating;
        if (SourceWinsWatched(source, target))
        {
            target.Watched = source.Watched;
            target.WatchedChangedAt = source.WatchedChangedAt;
        }
        if (source.LastPlayedAt is { } sourcePlayed && (target.LastPlayedAt is null || sourcePlayed > target.LastPlayedAt))
            target.PositionTicks = source.PositionTicks;
        if (source.LastResumedAt is { } sourceResumed && (target.LastResumedAt is null || sourceResumed > target.LastResumedAt))
            target.LastResumedAt = sourceResumed;
    }

    private static bool SourceWinsWatched(UserItemState source, UserItemState target) =>
        (source.WatchedChangedAt, target.WatchedChangedAt) switch
        {
            ({ } s, { } t) => s > t,
            ({ }, null) => true,
            (null, { }) => false,
            _ => source.Watched && !target.Watched,
        };
}

/// <summary>
/// Löschtabelle (ARCHITECTURE §7, D37): <c>UserItemState</c> löschen, <c>PlayEvent</c> an den Systemuser <c>deleted</c>
/// (anonymisieren, Import-Events mit <c>{SourceKey}#{Pseudonym}</c>) oder mit <c>purgeHistory=true</c> löschen, geparkte
/// Import-Events immer löschen.
/// </summary>
internal sealed class HistoryUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["PlayEvent", "UserItemState"];

    public int Order => 40;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        await db.UserItemStates.Where(s => s.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var events = db.PlayEvents.Where(e => e.UserId == context.UserId);
        // Geparkte Import-Events zählen nirgends, sie fallen immer weg (§7).
        await events.Where(e => e.ItemId == null).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (context.PurgeHistory)
        {
            await events.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        // Import-Events behalten ihren Schlüssel mit Pseudonym, damit (Quelle, deleted, SourceKey) eindeutig bleibt, wenn
        // mehrere gelöschte User denselben Eintrag der Quelle hatten (§7).
        var suffix = "#" + context.Pseudonymizer.Pseudonymize(PseudonymPurpose.PlayEvent, context.UserId);
        await events.Where(e => e.SourceKey != null)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.SourceKey, e => e.SourceKey + suffix), cancellationToken).ConfigureAwait(false);
        await events.ExecuteUpdateAsync(u => u.SetProperty(e => e.UserId, SystemUsers.DeletedId), cancellationToken).ConfigureAwait(false);
    }
}
