using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Playback;

/// <summary>Fehlercodes der Teilnehmer <c>streaming</c> (Texte in <c>metadata.json</c>).</summary>
public static class PlaybackDataErrors
{
    /// <summary>Offene Session an einem der Items (409).</summary>
    public const string ItemInUse = "item.in_use";
}

/// <summary>
/// Harte Löschung (D53, D80): <see cref="CheckAsync"/> lehnt bei offener Session ab, nur bei <see cref="PurgeReason.ItemPurge"/>
/// und in der Route von <see cref="PurgeReason.LibraryDelete"/> (Batch ohne Items = ganze Bibliothek). Im Job beendet
/// <see cref="ApplyAsync"/> offene Sessions der Items mit <see cref="SessionEndReason.Revoked"/> und löscht alle ihre
/// Sessions, <c>PlayEvent.PlaybackSessionId</c> wird per FK <c>null</c>. So läuft <c>library-delete</c> durch.
/// <para>Open sessions of a channel (<c>ChannelId</c> set) never refuse (D136); they end and go like any other.</para>
/// </summary>
public sealed class PlaybackPurgeParticipant(TimeProvider time) : IItemPurgeParticipant
{
    public string Module => "streaming";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var open = db.PlaybackSessions.Where(s => s.EndedAt == null && s.ChannelId == null);
        bool inUse;
        if (batch.Reason == PurgeReason.ItemPurge)
        {
            var ids = batch.ItemIds.ToList();
            inUse = await open.AnyAsync(s => ids.Contains(s.ItemId), cancellationToken).ConfigureAwait(false);
        }
        else if (batch.ItemIds.Count == 0)
        {
            var items = db.Items.Where(i => i.LibraryId == batch.LibraryId).Select(i => i.Id);
            inUse = await open.AnyAsync(s => items.Contains(s.ItemId), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return null;
        }
        return inUse ? new PurgeRefusal(PlaybackDataErrors.ItemInUse, "An open playback session uses this item.") : null;
    }

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.ItemIds.Count == 0)
            return counters;
        var ids = batch.ItemIds.ToList();
        var sessions = db.PlaybackSessions.Where(s => ids.Contains(s.ItemId));
        var ended = await PlaybackSessionCleanup.CloseOpenAsync(db, sessions, SessionEndReason.Revoked, time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        var deleted = await PlaybackSessionCleanup.DeleteAsync(db, sessions, cancellationToken).ConfigureAwait(false);
        if (ended > 0)
            counters["streaming.revokedSessions"] = ended;
        if (deleted > 0)
            counters["streaming.sessions"] = deleted;
        return counters;
    }
}

/// <summary>
/// Zusammenführen nach D67 (D80): Sessions, auch offene, wandern ans Ziel (Version, Token und URLs bleiben gültig), lehnt
/// nie ab. <c>UserShowPrefs</c> des Quell-Items: die Zeile am Ziel gewinnt, sonst wandert sie mit.
/// </summary>
public sealed class PlaybackMergeParticipant : IItemMergeParticipant
{
    public string Module => "streaming";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long sessions = 0;
        long prefs = 0;
        foreach (var pair in merge.Pairs)
        {
            var moved = await db.PlaybackSessions.Where(s => s.ItemId == pair.FromItemId).Select(s => s.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (moved.Count > 0)
            {
                sessions += await db.PlaybackSessions.Where(s => moved.Contains(s.Id))
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);
                // Offene Sessions laufen weiter, das Register hängt sie nach dem Commit ebenfalls um (B-4, H-5).
                foreach (var id in moved)
                    db.SessionEndings.Moved(id, pair.IntoItemId);
            }

            var from = await db.UserShowPrefs.Where(p => p.ShowId == pair.FromItemId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (from.Count == 0)
                continue;
            var users = from.Select(p => p.UserId).ToList();
            var taken = await db.UserShowPrefs.Where(p => p.ShowId == pair.IntoItemId && users.Contains(p.UserId))
                .Select(p => p.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var source in from)
            {
                if (!taken.Contains(source.UserId))
                {
                    db.UserShowPrefs.Add(new UserShowPrefs
                    {
                        UserId = source.UserId,
                        ShowId = pair.IntoItemId,
                        AudioLang = source.AudioLang,
                        SubtitleMode = source.SubtitleMode,
                        SubtitleLang = source.SubtitleLang,
                    });
                }
                db.UserShowPrefs.Remove(source);
                prefs++;
            }
        }
        if (sessions > 0)
            counters["streaming.sessions"] = sessions;
        if (prefs > 0)
            counters["streaming.showPrefs"] = prefs;
        return counters;
    }
}

/// <summary>
/// Löschtabelle (ARCHITECTURE §7, D37, D80): offene Sessions mit <see cref="SessionEndReason.Revoked"/> beenden, dann alle
/// Sessions und <c>UserShowPrefs</c> des Users löschen. <see cref="Order"/> 10, vor den Devices (FK <c>RESTRICT</c>).
/// </summary>
internal sealed class PlaybackUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["PlaybackSession", "UserShowPrefs"];

    public int Order => 10;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var sessions = db.PlaybackSessions.Where(s => s.UserId == context.UserId);
        await PlaybackSessionCleanup.RevokeOpenAsync(db, sessions, cancellationToken).ConfigureAwait(false);
        await PlaybackSessionCleanup.DeleteAsync(db, sessions, cancellationToken).ConfigureAwait(false);
        await db.UserShowPrefs.Where(p => p.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Gemeinsames Beenden und Löschen von Sessions der Teilnehmer und Schritte. Jede betroffene Session landet in
/// <see cref="SnugshelfDbContext.SessionEndings"/> (D81, B-4), der Aufrufer meldet sie nach dem Commit ans Register.
/// </summary>
public static class PlaybackSessionCleanup
{
    /// <summary>
    /// Beendet offene Sessions per bedingtem Update (der erste Grund gewinnt, PLAYBACK „Session ohne Stop“).
    /// </summary>
    public static async Task<int> CloseOpenAsync(SnugshelfDbContext db, IQueryable<PlaybackSession> sessions, SessionEndReason reason,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(sessions);
        var ids = await sessions.Where(s => s.EndedAt == null).Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
            return 0;
        var at = SnugshelfDbContext.TruncateToMicroseconds(now);
        var closed = await db.PlaybackSessions.Where(s => ids.Contains(s.Id) && s.EndedAt == null).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.EndedAt, at)
            .SetProperty(s => s.EndReason, reason)
            .SetProperty(s => s.Version, s => s.Version + 1), cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
            db.SessionEndings.Ended(id, reason);
        return closed;
    }

    /// <summary>Beendet offene Sessions mit <see cref="SessionEndReason.Revoked"/>.</summary>
    public static Task<int> RevokeOpenAsync(SnugshelfDbContext db, IQueryable<PlaybackSession> sessions, CancellationToken cancellationToken) =>
        CloseOpenAsync(db, sessions, SessionEndReason.Revoked, DateTimeOffset.UtcNow, cancellationToken);

    /// <summary>
    /// Löscht Sessions. <c>PlayEvent.PlaybackSessionId</c> setzt der Kontext vorher selbst auf <c>null</c>, weil
    /// <c>ExecuteDelete</c> am Change Tracker vorbeigeht (das <c>ON DELETE SET NULL</c> der DB bleibt die Absicherung).
    /// </summary>
    public static async Task<int> DeleteAsync(SnugshelfDbContext db, IQueryable<PlaybackSession> sessions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(sessions);
        var ids = await sessions.Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
            return 0;
        var nullable = ids.Select(id => (Guid?)id).ToList();
        await db.PlayEvents.Where(e => nullable.Contains(e.PlaybackSessionId))
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.PlaybackSessionId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        var deleted = await db.PlaybackSessions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
            db.SessionEndings.Deleted(id);
        return deleted;
    }
}
