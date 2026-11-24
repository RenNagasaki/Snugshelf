using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Data;
using Snugshelf.Data.History;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Schreibt Quell-Items, Records, Import-Events und Benutzerstatus eines Batches in einer Transaktion (IMPORT „Zusammenführen“,
/// D28, D31, D47, D90, D91, D97). Gemeinsamer Baustein für Lauf, <c>IHistorySync</c> und <c>m35-rematch</c>: Abbild und
/// Match-Ergebnis aus <see cref="SourceItemPlan"/>, Events per Upsert über EF (vorhandene Schlüssel lesen, dann
/// Insert/Update, kein Raw SQL), alle Events eines Quell-Items ziehen mit seinem Ziel (auch geparkte, die der Lauf nicht neu
/// liest), Offsets je Record neu, <c>PlayCount</c> über <see cref="IPlayCountRebuilder"/>. Ein DryRun rollt die Transaktion
/// zurück und liefert dieselben Zähler. Kollisionen (Unique-Index, <c>Version</c>) wiederholen den Batch bis zu 3×.
/// Liest nie <c>db.Items</c> (<c>ItemVisibilityTests</c>).
/// </summary>
public sealed class ImportRecordUpdater(IDbContextFactory<SnugshelfDbContext> contexts, IPlayCountRebuilder rebuilder, TimeProvider time)
{
    public const int MaxAttempts = 3;

    /// <summary>Höchstzahl der Werte in einem <c>IN (…)</c>.</summary>
    private const int Chunk = 500;

    public async Task<WriteOutcome> WriteAsync(Guid sourceId, IReadOnlyList<SourceItemWork> work, KnownPlayKeys known, bool dryRun, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(known);
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var outcome = await WriteBatchAsync(db, sourceId, work, known, cancellationToken).ConfigureAwait(false);
                if (dryRun)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var (user, key) in outcome.NewPlayKeys)
                        known.Add(user, key);
                }
                return outcome;
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// D91 (2): Quell-Items, die ein vollständiger Lauf in ihrer Quell-Bibliothek nicht mehr gefunden hat, bekommen
    /// <c>MissingSince</c>, ihre Offsets gehen auf 0. Gibt die Zahl der markierten zurück (beim DryRun nur gezählt).
    /// </summary>
    public async Task<(int Marked, IReadOnlyCollection<Guid> Items)> MarkMissingAsync(
        Guid sourceId, IReadOnlyCollection<string> readLibraries, IReadOnlySet<string> readKeys, bool dryRun, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(readLibraries);
        ArgumentNullException.ThrowIfNull(readKeys);
        var libraries = readLibraries.ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidates = await db.ImportSourceItems.AsNoTracking()
            .Where(s => s.ImportSourceId == sourceId && s.MissingSince == null && libraries.Contains(s.SourceLibraryKey))
            .Select(s => new { s.Id, s.SourceItemKey, s.ItemId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var missing = candidates.Where(c => !readKeys.Contains(c.SourceItemKey)).ToList();
        var items = missing.Where(m => m.ItemId is not null).Select(m => m.ItemId!.Value).ToHashSet();
        if (dryRun || missing.Count == 0)
            return (missing.Count, items);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in missing.Select(m => m.Id).Chunk(Chunk))
        {
            var ids = chunk.ToList();
            await db.ImportSourceItems.Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(u => u.SetProperty(s => s.MissingSince, now), cancellationToken).ConfigureAwait(false);
            await db.ImportRecords.Where(r => ids.Contains(r.ImportSourceItemId)).ExecuteUpdateAsync(u => u.SetProperty(r => r.ImportedPlayOffset, 0), cancellationToken).ConfigureAwait(false);
        }
        await rebuilder.RebuildAsync(db, null, items, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (missing.Count, items);
    }

    /// <summary>Hash eines Records über die gespeicherte Form (<see cref="ImportedSourceState"/>).</summary>
    public static string StateHash(ImportedSourceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state.ToJson())));
    }

    private async Task<WriteOutcome> WriteBatchAsync(SnugshelfDbContext db, Guid sourceId, IReadOnlyList<SourceItemWork> work, KnownPlayKeys known, CancellationToken cancellationToken)
    {
        var outcome = new WriteOutcome();
        var now = time.GetUtcNow();
        var keys = work.Select(w => w.Plan.SourceItemKey).Distinct(StringComparer.Ordinal).ToList();

        // 1. Quell-Items (Abbild, Suchschlüssel, Match-Ergebnis).
        var rows = new Dictionary<string, ImportSourceItem>(StringComparer.Ordinal);
        foreach (var chunk in keys.Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var row in await db.ImportSourceItems.Where(s => s.ImportSourceId == sourceId && list.Contains(s.SourceItemKey)).ToListAsync(cancellationToken).ConfigureAwait(false))
                rows[row.SourceItemKey] = row;
        }
        var rowIds = rows.Values.Select(r => r.Id).ToList();
        var storedKeys = new List<ImportSourceItemKey>();
        var records = new List<ImportRecord>();
        foreach (var chunk in rowIds.Chunk(Chunk))
        {
            var list = chunk.ToList();
            storedKeys.AddRange(await db.ImportSourceItemKeys.Where(k => list.Contains(k.ImportSourceItemId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            records.AddRange(await db.ImportRecords.Where(r => list.Contains(r.ImportSourceItemId)).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var plans = new Dictionary<string, SourceItemPlan>(StringComparer.Ordinal);
        var moved = new List<(ImportSourceItem Row, Guid OldItem)>();
        foreach (var entry in work)
        {
            var plan = entry.Plan;
            plans[plan.SourceItemKey] = plan;
            if (!rows.TryGetValue(plan.SourceItemKey, out var row))
            {
                if (plan.Snapshot is null || plan.Item is null)
                    continue;
                row = new ImportSourceItem
                {
                    ImportSourceId = sourceId,
                    SourceItemKey = plan.SourceItemKey,
                    SourceLibraryKey = plan.Item.LibraryKey,
                    IdentityHash = plan.IdentityHash ?? plan.Snapshot.IdentityHash(),
                };
                db.ImportSourceItems.Add(row);
                rows[plan.SourceItemKey] = row;
            }
            var before = row.ItemId;
            if (plan.Snapshot is { } snapshot && plan.Item is { } item)
            {
                row.SourceLibraryKey = item.LibraryKey;
                row.Kind = item.Kind;
                row.SourceExternalIds = snapshot.ExternalIdsJson();
                row.SourcePath = snapshot.SourcePath;
                row.Title = item.Title;
                row.Year = item.Year;
                // Manuell zugeordnet: der Hash bleibt der beim Zuordnen, die Liste zeigt so „Quelle geändert“ (D49).
                if (row.MatchedBy != ImportMatchedBy.Manual)
                    row.IdentityHash = plan.IdentityHash ?? snapshot.IdentityHash();
                row.MissingSince = null;
                SyncKeys(db, row, snapshot, storedKeys);
            }
            if (plan.MatchedBy is { } matchedBy)
            {
                row.MatchedBy = matchedBy;
                row.IdentityHash = StoredHash(row);
            }
            if (plan.MatchedBy is not null || row.MatchedBy != ImportMatchedBy.Manual)
            {
                row.Status = plan.Status;
                row.ItemId = plan.Status == ImportMatchStatus.Matched ? plan.ItemId : null;
            }
            if (before != row.ItemId)
            {
                // Anderes Item: Zustand am neuen Item erneut zusammenführen (D47), auch für User ohne Zustand in diesem Lauf.
                foreach (var record in records.Where(r => r.ImportSourceItemId == row.Id))
                    record.Hash = null;
                if (before is { } old)
                {
                    outcome.AffectedItems.Add(old);
                    moved.Add((row, old));
                }
            }
            if (row.ItemId is { } current)
                outcome.AffectedItems.Add(current);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 2. Einzelne Wiedergaben: Upsert auf (ImportSourceId, UserId, SourceKey), dedupliziert (D28).
        var plays = new Dictionary<(Guid UserId, string Key), (SourcePlay Play, SourceItemPlan Plan)>();
        foreach (var entry in work)
        {
            foreach (var state in entry.States)
            {
                foreach (var play in state.State.Plays)
                    plays.TryAdd((state.UserId, play.SourceKey), (play, entry.Plan));
            }
        }
        var existing = new Dictionary<(Guid UserId, string Key), PlayEvent>();
        var lookup = plays.Keys.Where(k => known.Contains(k.UserId, k.Key)).ToList();
        foreach (var chunk in lookup.Chunk(Chunk))
        {
            var users = chunk.Select(k => k.UserId).Distinct().ToList();
            var sourceKeys = chunk.Select(k => (string?)k.Key).Distinct().ToList();
            var found = await db.PlayEvents.Where(e => e.ImportSourceId == sourceId && users.Contains(e.UserId) && sourceKeys.Contains(e.SourceKey))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var e in found)
                existing[(e.UserId, e.SourceKey!)] = e;
        }
        foreach (var ((userId, key), (play, plan)) in plays)
        {
            var target = plan.Target;
            var counters = outcome.For(userId);
            if (existing.TryGetValue((userId, key), out var e))
            {
                if (e.ItemId != target || e.SourceItemKey != plan.SourceItemKey)
                {
                    if (e.ItemId is { } old)
                        outcome.AffectedItems.Add(old);
                    if (e.ItemId is null && target is not null)
                        counters.Plays++;
                    e.ItemId = target;
                    e.SourceItemKey = plan.SourceItemKey;
                }
                continue;
            }
            if (known.IsReset(userId, key, plan.SourceItemKey))
                outcome.SourceResetSuspected = true;
            db.PlayEvents.Add(new PlayEvent
            {
                UserId = userId,
                ItemId = target,
                PlayedAt = ImportedSourceState.Seconds(play.PlayedAt)!.Value,
                Origin = PlayOrigin.Import,
                ImportSourceId = sourceId,
                SourceKey = key,
                SourceItemKey = plan.SourceItemKey,
            });
            outcome.NewPlayKeys.Add((userId, key));
            if (target is null)
                counters.ParkedPlays++;
            else
                counters.Plays++;
            if (target is { } t)
                outcome.AddState(userId, t);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 3. Alle Events eines Quell-Items an sein Ziel, auch geparkte, die dieser Lauf nicht neu liest (D47, D91).
        foreach (var group in rows.Values.Where(r => plans.ContainsKey(r.SourceItemKey)).GroupBy(r => plans[r.SourceItemKey].Target))
        {
            var target = group.Key;
            foreach (var chunk in group.Select(r => (string?)r.SourceItemKey).Chunk(Chunk))
            {
                var list = chunk.ToList();
                var events = db.PlayEvents.Where(e => e.ImportSourceId == sourceId && e.Origin == PlayOrigin.Import && list.Contains(e.SourceItemKey));
                events = target is { } t ? events.Where(e => e.ItemId == null || e.ItemId != t) : events.Where(e => e.ItemId != null);
                await events.ExecuteUpdateAsync(u => u.SetProperty(e => e.ItemId, target), cancellationToken).ConfigureAwait(false);
            }
        }

        // 3b. Altwerte am vorigen Item (IMPORT „Neuabgleich“): was nur aus einem umgezogenen Record stammt, fällt weg.
        if (moved.Count > 0)
            await CleanUpPreviousItemsAsync(db, moved, records, outcome, cancellationToken).ConfigureAwait(false);

        // 4. Records und Benutzerstatus nach den Merge-Regeln.
        var targetItems = work.Select(w => w.Plan.Target).OfType<Guid>().Distinct().ToList();
        var stateUsers = work.SelectMany(w => w.States).Select(s => s.UserId).Distinct().ToList();
        if (targetItems.Count > 0 && stateUsers.Count > 0)
        {
            foreach (var chunk in targetItems.Chunk(Chunk))
            {
                var list = chunk.ToList();
                await db.UserItemStates.Where(s => list.Contains(s.ItemId) && stateUsers.Contains(s.UserId)).LoadAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        var recordByKey = records.ToDictionary(r => (r.ImportSourceItemId, r.UserId));
        foreach (var entry in work)
        {
            if (!rows.TryGetValue(entry.Plan.SourceItemKey, out var row))
                continue;
            foreach (var state in entry.States)
            {
                var counters = outcome.For(state.UserId);
                var imported = ImportedSourceState.From(state.State);
                var hash = StateHash(imported);
                if (!recordByKey.TryGetValue((row.Id, state.UserId), out var record))
                {
                    record = new ImportRecord { ImportSourceItemId = row.Id, UserId = state.UserId, ImportedAt = now };
                    db.ImportRecords.Add(record);
                    recordByKey[(row.Id, state.UserId)] = record;
                    records.Add(record);
                }
                // Ohne Ziel bleibt der Hash leer (unten), verglichen wird dann das gespeicherte Abbild: Sonst zählte jeder Lauf
                // einen Doppelfolgen-Teil (D97) erneut als übernommen und schriebe ImportedAt neu (Ausstiegskriterium M3.5).
                var hasTarget = entry.Plan.Target is { } target && row.ItemId == target;
                var json = imported.ToJson();
                var changed = hasTarget ? record.Hash != hash : record.SourceState != json;
                switch (row.Status)
                {
                    case ImportMatchStatus.Unmatched:
                        counters.Unmatched++;
                        break;
                    case ImportMatchStatus.Conflict:
                        counters.Conflicts++;
                        break;
                    default:
                        if (changed)
                            counters.Imported++;
                        else
                            counters.Unchanged++;
                        break;
                }
                if (!changed)
                {
                    if (!hasTarget)
                        record.Hash = null;
                    continue;
                }
                record.SourceState = json;
                record.LastPlayedAt = imported.LastPlayedAt;
                record.ImportedAt = now;
                // Ohne Ziel (ungematcht, Doppelfolgen-Teil) bleibt der Hash leer: Der nächste Lauf führt zusammen, sobald es ein Ziel gibt.
                if (!hasTarget)
                {
                    record.Hash = null;
                    continue;
                }
                var itemId = entry.Plan.Target!.Value;
                record.Hash = hash;
                var userState = db.UserItemStates.Local.FirstOrDefault(s => s.UserId == state.UserId && s.ItemId == itemId);
                if (userState is null)
                {
                    userState = new UserItemState { UserId = state.UserId, ItemId = itemId };
                    db.UserItemStates.Add(userState);
                }
                var merged = MergeRules.Apply(SnugshelfState.From(userState), imported);
                if (userState.Watched != merged.Watched)
                    userState.Watched = merged.Watched;
                if (userState.WatchedChangedAt != merged.WatchedChangedAt)
                    userState.WatchedChangedAt = merged.WatchedChangedAt;
                if (userState.PositionTicks != merged.PositionTicks)
                    userState.PositionTicks = merged.PositionTicks;
                if (userState.Rating != merged.Rating)
                    userState.Rating = merged.Rating;
                outcome.AddState(state.UserId, itemId);
            }
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 5. Offsets je Record (D31): Quell-PlayCount minus Import-Events dieses Quell-Items am Item.
        var counts = new Dictionary<(Guid UserId, string Key, Guid ItemId), int>();
        foreach (var chunk in rows.Keys.Select(k => (string?)k).Chunk(Chunk))
        {
            var list = chunk.ToList();
            var grouped = await db.PlayEvents.AsNoTracking()
                .Where(e => e.ImportSourceId == sourceId && e.Origin == PlayOrigin.Import && e.ItemId != null && list.Contains(e.SourceItemKey))
                .GroupBy(e => new { e.UserId, e.SourceItemKey, e.ItemId })
                .Select(g => new { g.Key.UserId, g.Key.SourceItemKey, g.Key.ItemId, Count = g.Count() })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var g in grouped)
                counts[(g.UserId, g.SourceItemKey!, g.ItemId!.Value)] = g.Count;
        }
        var rowById = rows.Values.ToDictionary(r => r.Id);
        foreach (var record in records)
        {
            if (!rowById.TryGetValue(record.ImportSourceItemId, out var row) || !plans.TryGetValue(row.SourceItemKey, out var plan))
                continue;
            var offset = 0;
            if (row.Status == ImportMatchStatus.Matched && row.MissingSince is null && !plan.Part && row.ItemId is { } itemId)
            {
                var sourceCount = ImportedSourceState.FromJson(record.SourceState)?.PlayCount ?? 0;
                offset = PlayOffsets.Compute(sourceCount, counts.GetValueOrDefault((record.UserId, row.SourceItemKey, itemId)));
            }
            if (record.ImportedPlayOffset != offset)
            {
                record.ImportedPlayOffset = offset;
                if (row.ItemId is { } changedItem)
                    outcome.AddState(record.UserId, changedItem);
            }
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 6. PlayCount und LastPlayedAt (einzige Stelle: IPlayCountRebuilder).
        await rebuilder.RebuildAsync(db, null, outcome.AffectedItems, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Hash über das gespeicherte Abbild des Quell-Items (Stand beim manuellen Zuordnen, D49).</summary>
    public static string StoredHash(ImportSourceItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Matching.SourceSnapshot.FromStored(row.SourceLibraryKey, row.Kind, row.SourceExternalIds, row.SourcePath).IdentityHash();
    }

    private static async Task CleanUpPreviousItemsAsync(SnugshelfDbContext db, List<(ImportSourceItem Row, Guid OldItem)> moved,
        List<ImportRecord> records, WriteOutcome outcome, CancellationToken cancellationToken)
    {
        var movedRows = moved.Select(m => m.Row.Id).ToHashSet();
        var oldItems = moved.Select(m => m.OldItem).Distinct().ToList();
        var users = records.Where(r => movedRows.Contains(r.ImportSourceItemId)).Select(r => r.UserId).Distinct().ToList();
        if (users.Count == 0)
            return;
        var states = new List<UserItemState>();
        var eventUsers = new HashSet<(Guid UserId, Guid ItemId)>();
        var others = new List<(Guid UserId, Guid ItemId, string State)>();
        foreach (var chunk in oldItems.Chunk(Chunk))
        {
            var list = chunk.ToList();
            states.AddRange(await db.UserItemStates.Where(s => list.Contains(s.ItemId) && users.Contains(s.UserId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var e in await db.PlayEvents.AsNoTracking().Where(e => e.ItemId != null && list.Contains(e.ItemId.Value) && users.Contains(e.UserId))
                .Select(e => new { e.UserId, e.ItemId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
                eventUsers.Add((e.UserId, e.ItemId!.Value));
            var rest = await (from r in db.ImportRecords.AsNoTracking()
                              join s in db.ImportSourceItems.AsNoTracking() on r.ImportSourceItemId equals s.Id
                              where s.ItemId != null && list.Contains(s.ItemId.Value) && s.Status == ImportMatchStatus.Matched && users.Contains(r.UserId)
                              select new { r.UserId, ItemId = s.ItemId!.Value, r.SourceState })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            others.AddRange(rest.Select(r => (r.UserId, r.ItemId, r.SourceState)));
        }
        foreach (var (row, oldItem) in moved)
        {
            foreach (var record in records.Where(r => r.ImportSourceItemId == row.Id))
            {
                if (ImportedSourceState.FromJson(record.SourceState) is not { } source)
                    continue;
                var state = states.FirstOrDefault(s => s.UserId == record.UserId && s.ItemId == oldItem);
                if (state is null)
                    continue;
                var remaining = others.Where(o => o.UserId == record.UserId && o.ItemId == oldItem)
                    .Select(o => ImportedSourceState.FromJson(o.State)).OfType<ImportedSourceState>().ToList();
                var support = new RemainingSupport(
                    eventUsers.Contains((record.UserId, oldItem)) || remaining.Any(o => o.Watched),
                    remaining.Any(o => o.Rating is not null && o.Rating == source.Rating));
                var next = MovedStateRule.Apply(SnugshelfState.From(state), source, support);
                if (next.Watched != state.Watched || next.WatchedChangedAt != state.WatchedChangedAt)
                {
                    state.Watched = next.Watched;
                    state.WatchedChangedAt = next.WatchedChangedAt;
                }
                if (next.PositionTicks != state.PositionTicks)
                    state.PositionTicks = next.PositionTicks;
                if (next.Rating != state.Rating)
                    state.Rating = next.Rating;
                outcome.AddState(record.UserId, oldItem);
            }
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void SyncKeys(SnugshelfDbContext db, ImportSourceItem row, Matching.SourceSnapshot snapshot, List<ImportSourceItemKey> stored)
    {
        var wanted = snapshot.SearchKeys().Select(k => (k.Provider, k.Value)).ToHashSet();
        var mine = stored.Where(k => k.ImportSourceItemId == row.Id).ToList();
        foreach (var key in mine.Where(k => !wanted.Contains((k.Provider, k.Value))))
            db.ImportSourceItemKeys.Remove(key);
        var have = mine.Select(k => (k.Provider, k.Value)).ToHashSet();
        foreach (var (provider, value) in wanted.Where(w => !have.Contains(w)))
            db.ImportSourceItemKeys.Add(new ImportSourceItemKey { ImportSourceItemId = row.Id, Provider = provider, Value = value });
    }
}
