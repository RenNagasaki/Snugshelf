using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data.Security;
using Snugshelf.Core.Problems;

namespace Snugshelf.Data.Items;

/// <summary>
/// Harte Löschung (D53, D60, D61). Löscht von den Blättern zur Wurzel, ruft je Batch alle
/// <see cref="IItemPurgeParticipant"/>s in derselben Transaktion und löscht die Bilddateien erst nach dem Commit.
/// Ebenfalls nach dem Commit je Batch: beendete und gelöschte Sessions ans Register (D81, B-4).
/// Also after each commit: domain event <see cref="ItemPurged"/> per batch with items, and <see cref="LibraryDeleted"/>
/// after the final <c>library-delete</c> batch.
/// Bestandteile (externe IDs, Bilder, Metadaten-Zuordnungen, Versionen, Dateien, Spuren) gehen per FK <c>CASCADE</c> mit.
/// <para>Locks: <c>scan:{lib}</c> und <c>cleanup-run</c>, bei <c>library-delete</c> dazu <c>trash</c>, über alle Batches.
/// Dazu die Schlüssel der Teilnehmer (<see cref="IItemPurgeParticipant.LockKeysAsync"/>, ab M3.5 <c>import-source:{id}</c>).</para>
/// </summary>
public sealed partial class ItemPurger(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IEnumerable<IItemPurgeParticipant> participants,
    IJobLock locks,
    IImageFiles images,
    ISessionRegistry sessions,
    IChannelScheduleRequests channelRequests,
    IEventBus events,
    ILogger<ItemPurger> logger,
    TimeProvider time) : IItemPurger
{
    /// <summary>
    /// Items je Batch von <c>library-delete</c> (A-1). Gemessen mit 50.000 Items je Provider (DATA_MODEL „Harte Löschung“):
    /// kurze Transaktionen, damit SQLite parallele Leser nicht lange sperrt, und wenig Rundreisen.
    /// </summary>
    public const int LibraryBatchSize = 500;

    public const string LibraryNotFoundCode = "library.not_found";
    public const string LibraryDeletingCode = "library.deleting";
    public const string LibraryNotDeletingCode = "library.not_deleting";

    private readonly IReadOnlyList<IItemPurgeParticipant> _participants = [.. participants];

    public async Task<PurgeRefusal?> CheckItemAsync(Guid itemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.AsNoTracking().Where(i => i.Id == itemId)
            .Select(i => new { i.LibraryId, i.RemovedAt }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return new PurgeRefusal(ItemErrors.NotFound, "Item not found.");
        if (await db.Libraries.AnyAsync(l => l.Id == item.LibraryId && l.DeletingAt != null, cancellationToken).ConfigureAwait(false))
            return new PurgeRefusal(LibraryDeletingCode, "The library is being deleted.", ProblemText.Of("problems.library.deleting.items_purge"));
        if (item.RemovedAt is null)
            return new PurgeRefusal(ItemErrors.NotRemoved, "Only removed items can be purged.");
        var levels = await LevelsAsync(db, itemId, cancellationToken).ConfigureAwait(false);
        return await CheckParticipantsAsync(db, new PurgeBatch(PurgeReason.ItemPurge, item.LibraryId, Flatten(levels), null, IsFinal: true), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PurgeRefusal?> CheckLibraryAsync(Guid libraryId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Libraries.AnyAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false))
            return new PurgeRefusal(LibraryNotFoundCode, "Library not found.");
        return await CheckParticipantsAsync(db, new PurgeBatch(PurgeReason.LibraryDelete, libraryId, [], null, IsFinal: true), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PurgeResult> PurgeItemAsync(Guid itemId, Guid actorId, CancellationToken cancellationToken)
    {
        Guid libraryId;
        await using (var lookup = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var found = await lookup.Items.AsNoTracking().Where(i => i.Id == itemId).Select(i => (Guid?)i.LibraryId)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (found is null)
                return Refused(ItemErrors.NotFound, "Item not found.");
            libraryId = found.Value;
        }

        var keys = await ParticipantLockKeysAsync(PurgeReason.ItemPurge, libraryId, cancellationToken).ConfigureAwait(false);
        await using var held = await locks.AcquireAllAsync([JobLockKeys.Scan(libraryId), JobLockKeys.CleanupRun, .. keys], cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Erneut prüfen: Während des Wartens auf die Locks kann ein Scan das Item reaktiviert haben (DATA_MODEL).
        var item = await db.Items.AsNoTracking().Where(i => i.Id == itemId)
            .Select(i => new { i.Title, i.RemovedAt }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return Refused(ItemErrors.NotFound, "Item not found.");
        if (item.RemovedAt is null)
            return Refused(ItemErrors.NotRemoved, "Only removed items can be purged.");
        if (await db.Libraries.AnyAsync(l => l.Id == libraryId && l.DeletingAt != null, cancellationToken).ConfigureAwait(false))
            return Refused(LibraryDeletingCode, "The library is being deleted.");

        var levels = await LevelsAsync(db, itemId, cancellationToken).ConfigureAwait(false);
        var batch = new PurgeBatch(PurgeReason.ItemPurge, libraryId, Flatten(levels), null, IsFinal: true);
        if (await CheckParticipantsAsync(db, batch, cancellationToken).ConfigureAwait(false) is { } refusal)
            return new PurgeResult(refusal, new PurgeCounters());

        var counters = await ApplyParticipantsAsync(db, batch, cancellationToken).ConfigureAwait(false);
        var paths = await ImagePathsAsync(db, batch.ItemIds, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        for (var depth = levels.Count - 1; depth > 0; depth--)
        {
            var level = levels[depth];
            await db.Items.Where(i => level.Contains(i.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (await db.Items.Where(i => i.Id == itemId && i.RemovedAt != null).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
            return Refused(ItemErrors.NotRemoved, "Only removed items can be purged.");

        var detail = new JsonObject { ["itemId"] = itemId.ToString(), ["title"] = item.Title, ["items"] = batch.ItemIds.Count };
        foreach (var (key, value) in counters.OrderBy(c => c.Key, StringComparer.Ordinal))
            detail[key] = value;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ItemPurged, detail, ActorId: actorId), time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        sessions.ApplyEnded(db.SessionEndings.Drain());
        await RequestChannelRebuildsAsync(db).ConfigureAwait(false);
        images.Delete(paths);
        events.Publish(new ItemPurged(batch.ItemIds, libraryId));
        return new PurgeResult(null, counters);
    }

    /// <summary>
    /// Locks der Teilnehmer (ab M3.5 die Quellen des Imports), vor dem Warten gelesen. Eine Quelle, die erst während des
    /// Wartens dazukommt, scheitert danach am FK (<c>RESTRICT</c>) statt still mitgelöscht zu werden, der Job endet dann mit <c>Failed</c>.
    /// </summary>
    private async Task<List<string>> ParticipantLockKeysAsync(PurgeReason reason, Guid libraryId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var keys = new List<string>();
        foreach (var participant in _participants)
            keys.AddRange(await participant.LockKeysAsync(db, reason, libraryId, cancellationToken).ConfigureAwait(false));
        return keys;
    }

    public async Task<PurgeResult> DeleteLibraryAsync(Guid libraryId, Action<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var keys = await ParticipantLockKeysAsync(PurgeReason.LibraryDelete, libraryId, cancellationToken).ConfigureAwait(false);
        await using var held = await locks.AcquireAllAsync(
            [JobLockKeys.Scan(libraryId), JobLockKeys.CleanupRun, JobLockKeys.Trash, .. keys], cancellationToken).ConfigureAwait(false);

        int total;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var library = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId)
                .Select(l => new { l.DeletingAt }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            // Schon gelöscht (z. B. Abbruch nach dem letzten Commit): nichts mehr zu tun.
            if (library is null)
                return new PurgeResult(null, new PurgeCounters());
            if (library.DeletingAt is null)
                return Refused(LibraryNotDeletingCode, "The library is not marked for deletion.");
            total = await db.Items.CountAsync(i => i.LibraryId == libraryId, cancellationToken).ConfigureAwait(false);
        }

        var counters = new PurgeCounters();
        var deleted = 0;
        while (true)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            // Blätter zuerst: Items ohne Kinder. So stehen Kinder immer vor ihren Eltern (Item.ParentId ist RESTRICT).
            var ids = await db.Items.AsNoTracking()
                .Where(i => i.LibraryId == libraryId && !db.Items.Any(c => c.ParentId == i.Id))
                .OrderBy(i => i.Id).Select(i => i.Id).Take(LibraryBatchSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var batch = new PurgeBatch(PurgeReason.LibraryDelete, libraryId, ids, null, IsFinal: ids.Count == 0);
            counters.Add(await ApplyParticipantsAsync(db, batch, cancellationToken).ConfigureAwait(false));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                await db.Libraries.Where(l => l.Id == libraryId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                sessions.ApplyEnded(db.SessionEndings.Drain());
                await RequestChannelRebuildsAsync(db).ConfigureAwait(false);
                events.Publish(new LibraryDeleted(libraryId));
                progress(1d);
                return new PurgeResult(null, counters);
            }

            var paths = await ImagePathsAsync(db, ids, cancellationToken).ConfigureAwait(false);
            await db.Items.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            sessions.ApplyEnded(db.SessionEndings.Drain());
            await RequestChannelRebuildsAsync(db).ConfigureAwait(false);
            images.Delete(paths);
            events.Publish(new ItemPurged(ids, libraryId));
            deleted += ids.Count;
            progress(total == 0 ? 1d : Math.Min(0.99, (double)deleted / total));
        }
    }

    /// <summary>
    /// After a commit only: hands the rebuilds the participants recorded to <see cref="IChannelScheduleRequests"/> (D136).
    /// The deletion is already committed, so a failure is logged and never reaches the caller.
    /// </summary>
    private async Task RequestChannelRebuildsAsync(SnugshelfDbContext db)
    {
        var requests = db.ChannelRebuilds.Drain();
        if (requests.Count == 0)
            return;
        try
        {
            await channelRequests.RequestAsync(requests, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The purge is committed; a missed rebuild is caught up by the next schedule operation.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogRebuildRequestFailed(logger, e, requests.Count);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not request the rebuild of {Count} channels after a hard deletion")]
    private static partial void LogRebuildRequestFailed(ILogger logger, Exception exception, int count);

    private static PurgeResult Refused(string code, string message) => new(new PurgeRefusal(code, message), new PurgeCounters());

    private async Task<PurgeRefusal?> CheckParticipantsAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        foreach (var participant in _participants)
        {
            if (await participant.CheckAsync(db, batch, cancellationToken).ConfigureAwait(false) is { } refusal)
                return refusal;
        }
        return null;
    }

    private async Task<PurgeCounters> ApplyParticipantsAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        var counters = new PurgeCounters();
        foreach (var participant in _participants)
            counters.Add(await participant.ApplyAsync(db, batch, cancellationToken).ConfigureAwait(false));
        return counters;
    }

    /// <summary>Das Item (Ebene 0) und seine Nachkommen je Ebene.</summary>
    private static async Task<List<List<Guid>>> LevelsAsync(SnugshelfDbContext db, Guid rootId, CancellationToken cancellationToken)
    {
        var levels = new List<List<Guid>> { new() { rootId } };
        while (true)
        {
            var parents = levels[^1];
            var children = await db.Items.AsNoTracking().Where(i => i.ParentId != null && parents.Contains(i.ParentId.Value))
                .Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (children.Count == 0)
                return levels;
            levels.Add(children);
        }
    }

    /// <summary>Kinder vor Eltern.</summary>
    private static List<Guid> Flatten(List<List<Guid>> levels) => [.. Enumerable.Reverse(levels).SelectMany(l => l)];

    private static Task<List<string>> ImagePathsAsync(SnugshelfDbContext db, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken) =>
        db.ItemImages.AsNoTracking().Where(i => itemIds.Contains(i.ItemId)).Select(i => i.Path).ToListAsync(cancellationToken);
}
