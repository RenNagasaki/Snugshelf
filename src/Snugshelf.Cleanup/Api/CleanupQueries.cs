using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Items;

namespace Snugshelf.Cleanup.Api;

/// <summary>Ausgang von <see cref="CleanupQueries.DiscardRunAsync"/>.</summary>
public enum CleanupDiscardOutcome
{
    Discarded,
    NotFound,
    NotPaused,
    Busy,
}

/// <summary>
/// Lesende Seite der Lösch-API (M4 Welle 0b-2) und <c>discard</c>. Titel für den User über <c>VisibleItemsFor</c>,
/// in der Admin-Sicht direkt aus <c>db.Items</c> (auch entfernte, <c>ItemVisibilityTests</c>). Die Pläne der Welle 1 bringen die schreibenden Dienste.
/// </summary>
public sealed class CleanupQueries(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IEventBus events,
    TimeProvider time)
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    public async Task<IReadOnlyList<CleanupRuleView>> ListRulesAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rules = await db.CleanupRules.AsNoTracking().OrderBy(r => r.NameKey).ToListAsync(cancellationToken).ConfigureAwait(false);
        return await RuleViewsAsync(db, rules, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CleanupRuleView?> GetRuleAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rule = await db.CleanupRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        return rule is null ? null : (await RuleViewsAsync(db, [rule], cancellationToken).ConfigureAwait(false))[0];
    }

    public async Task<IReadOnlyList<CleanupRunView>> ListRunsAsync(Guid? ruleId, int? limit, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var runs = db.CleanupRuns.AsNoTracking();
        if (ruleId is { } rule)
            runs = runs.Where(r => r.RuleId == rule);
        return await runs.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(Limit(limit))
            .Select(r => new CleanupRunView(r.Id, r.RuleId, r.JobId, r.Trigger, r.DryRun, r.State, r.PausedReason, r.Items, r.Bytes, r.Matched,
                r.StartedAt, r.FinishedAt, null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<CleanupRunView?> GetRunAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var run = await db.CleanupRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        if (run is null)
            return null;
        IReadOnlyList<CleanupRunItemView>? items = null;
        if (run.DryRun)
        {
            items = await db.CleanupRunItems.AsNoTracking().Where(i => i.RunId == id).OrderBy(i => i.Title).ThenBy(i => i.ItemId)
                .Select(i => new CleanupRunItemView(i.ItemId, i.MediaVersionId, i.Title, i.Bytes, i.Action))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        return ToView(run, items);
    }

    /// <summary>
    /// Verwirft einen angehaltenen Lauf (D105 (3), <see cref="CleanupRunTransitions.DiscardAsync"/>), unter <c>cleanup-run</c>
    /// per <c>TryAcquire</c> (belegt → <see cref="CleanupDiscardOutcome.Busy"/>, D62: kein Warten im Request).
    /// </summary>
    public async Task<(CleanupDiscardOutcome Outcome, CleanupRunView? Run)> DiscardRunAsync(Guid id, CancellationToken cancellationToken)
    {
        var held = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return (CleanupDiscardOutcome.Busy, null);
        await using (held.ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var run = await db.CleanupRuns.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
            if (run is null)
                return (CleanupDiscardOutcome.NotFound, null);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (!await CleanupRunTransitions.DiscardAsync(db, run, time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
                return (CleanupDiscardOutcome.NotPaused, null);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            events.Publish(new CleanupRunChanged(run.Id, run.RuleId, run.State, run.PausedReason, run.Items, run.Bytes));
            return (CleanupDiscardOutcome.Discarded, ToView(run, null));
        }
    }

    /// <summary>
    /// Kandidaten, neueste zuerst, Keyset über die ID (GUIDv7). <paramref name="cursor"/> ist die letzte ID der Vorseite;
    /// unlesbar → <c>null</c> (400 beim Aufrufer).
    /// </summary>
    public async Task<CleanupCandidatePage?> ListCandidatesAsync(
        CleanupCandidateState? state, Guid? libraryId, Guid? ruleId, Guid? itemId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!TryCursor(cursor, out var after))
            return null;
        var take = Limit(limit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.CleanupCandidates.AsNoTracking();
        if (state is { } s)
            query = query.Where(c => c.State == s);
        if (libraryId is { } library)
            query = query.Where(c => c.LibraryId == library);
        if (itemId is { } item)
            query = query.Where(c => c.ItemId == item);
        if (ruleId is { } rule)
            query = query.Where(c => db.CleanupCandidateRules.Any(r => r.CandidateId == c.Id && r.RuleId == rule));
        if (after is { } last)
            query = query.Where(c => c.Id.CompareTo(last) < 0);
        var (rows, next) = Trim(await query.OrderByDescending(c => c.Id).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false), take, c => c.Id);
        var views = await CandidateViewsAsync(db, rows, cancellationToken).ConfigureAwait(false);
        return new CleanupCandidatePage(views, next);
    }

    public async Task<CleanupCandidateView?> GetCandidateAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidate = await db.CleanupCandidates.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false);
        return candidate is null ? null : (await CandidateViewsAsync(db, [candidate], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Eigene Markierungen (ohne <c>Locked</c>, auch abgelaufene), nur an Items, die der User sieht, mit Notiz.</summary>
    public async Task<IReadOnlyList<KeepMarkView>> ListOwnKeepsAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        return await (from mark in db.KeepMarks.AsNoTracking()
                      join item in db.VisibleItemsFor(viewer) on mark.ItemId equals item.Id
                      where mark.UserId == userId && !mark.Locked
                      orderby mark.CreatedAt descending, mark.Id
                      select new KeepMarkView(mark.Id, mark.ItemId, item.Title, null, null, false, mark.Reason, mark.ExpiresAt, mark.CreatedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Admin-Übersicht aller Markierungen mit User, ohne Notiz, neueste zuerst, Keyset über die ID wie die Kandidaten. Cursor unlesbar → <c>null</c>.</summary>
    public async Task<KeepMarkPage?> ListAllKeepsAsync(Guid? itemId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!TryCursor(cursor, out var after))
            return null;
        var take = Limit(limit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var marks = db.KeepMarks.AsNoTracking();
        if (itemId is { } item)
            marks = marks.Where(m => m.ItemId == item);
        if (after is { } last)
            marks = marks.Where(m => m.Id.CompareTo(last) < 0);
        var (rows, next) = Trim(await (from mark in marks
                                       join user in db.Users on mark.UserId equals user.Id
                                       orderby mark.Id descending
                                       select new { mark, user.Name })
            .Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false), take, r => r.mark.Id);
        var titles = await TitlesAsync(db, [.. rows.Select(r => r.mark.ItemId)], cancellationToken).ConfigureAwait(false);
        return new KeepMarkPage([.. rows.Select(r => new KeepMarkView(r.mark.Id, r.mark.ItemId, titles.GetValueOrDefault(r.mark.ItemId), r.mark.UserId, r.Name,
            r.mark.Locked, null, r.mark.ExpiresAt, r.mark.CreatedAt))], next);
    }

    /// <summary>Papierkorb, neueste zuerst, Keyset über die ID; erledigte (zurückgeholt, geleert) nur mit <paramref name="includeDone"/>. Cursor unlesbar → <c>null</c>.</summary>
    public async Task<TrashEntryPage?> ListTrashAsync(bool includeDone, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!TryCursor(cursor, out var after))
            return null;
        var take = Limit(limit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entries = db.TrashEntries.AsNoTracking();
        if (!includeDone)
            entries = entries.Where(e => e.RestoredAt == null && e.PurgedAt == null);
        if (after is { } last)
            entries = entries.Where(e => e.Id.CompareTo(last) < 0);
        var (rows, next) = Trim(await entries.OrderByDescending(e => e.Id).Take(take + 1)
            .Select(e => new TrashEntryView(e.Id, e.LibraryFolderId, e.ItemId, e.MediaFileId, e.Title, e.OriginalPath, e.TrashPath, e.Size,
                e.DeletedAt, e.RestoredAt, e.PurgedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false), take, e => e.Id);
        return new TrashEntryPage(rows, next);
    }

    /// <summary>Cursor = letzte ID der Vorseite (GUIDv7, <c>N</c>). Leer = erste Seite, unlesbar = <c>false</c>.</summary>
    private static bool TryCursor(string? cursor, out Guid? after)
    {
        after = null;
        if (string.IsNullOrEmpty(cursor))
            return true;
        if (!Guid.TryParseExact(cursor, "N", out var parsed))
            return false;
        after = parsed;
        return true;
    }

    /// <summary>Eine Zeile mehr gelesen als <paramref name="take"/>: gibt es sie, nennt der Cursor die letzte behaltene.</summary>
    private static (List<T> Rows, string? Next) Trim<T>(List<T> rows, int take, Func<T, Guid> id)
    {
        if (rows.Count <= take)
            return (rows, null);
        rows.RemoveAt(rows.Count - 1);
        return (rows, id(rows[^1]).ToString("N"));
    }

    private static int Limit(int? limit) => Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

    private static CleanupRunView ToView(CleanupRun r, IReadOnlyList<CleanupRunItemView>? items) =>
        new(r.Id, r.RuleId, r.JobId, r.Trigger, r.DryRun, r.State, r.PausedReason, r.Items, r.Bytes, r.Matched, r.StartedAt, r.FinishedAt, items);

    private static async Task<List<CleanupRuleView>> RuleViewsAsync(SnugshelfDbContext db, List<CleanupRule> rules, CancellationToken cancellationToken)
    {
        var ids = rules.Select(r => r.Id).ToList();
        var libraries = (await db.CleanupRuleLibraries.AsNoTracking().Where(l => ids.Contains(l.RuleId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(l => l.RuleId, l => l.LibraryId);
        var users = (await db.CleanupRuleUsers.AsNoTracking().Where(u => ids.Contains(u.RuleId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(u => u.RuleId, u => new CleanupRuleUserView(u.UserId, u.Mode));
        var lastRuns = (await db.CleanupRuns.AsNoTracking().Where(r => r.RuleId != null && ids.Contains(r.RuleId.Value))
                .GroupBy(r => r.RuleId)
                .Select(g => g.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).First())
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(r => r.RuleId!.Value, r => ToView(r, null));
        return [.. rules.Select(r => new CleanupRuleView(r.Id, r.Name, r.Enabled, r.DryRun, r.DryRunReason, r.ArmedAt, r.UserSet, r.ExcludeGuests,
            r.ActivePlaybackDays, r.ExcludeContinuing, r.Scope, CleanupConditions.Parse(r.Conditions), r.Action, r.GraceDays, r.Schedule,
            r.MaxItemsPerRun, r.MaxBytesPerRun, [.. libraries[r.Id].Order()], [.. users[r.Id].OrderBy(u => u.UserId)], r.CreatedAt, r.ChangedAt, r.Version,
            lastRuns.GetValueOrDefault(r.Id)))];
    }

    private static async Task<List<CleanupCandidateView>> CandidateViewsAsync(SnugshelfDbContext db, List<CleanupCandidate> candidates, CancellationToken cancellationToken)
    {
        var ids = candidates.Select(c => c.Id).ToList();
        var rules = (await db.CleanupCandidateRules.AsNoTracking().Where(r => ids.Contains(r.CandidateId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(r => r.CandidateId, r => r.RuleId);
        var titles = await TitlesAsync(db, [.. candidates.Select(c => c.ItemId)], cancellationToken).ConfigureAwait(false);
        return [.. candidates.Select(c => new CleanupCandidateView(c.Id, c.ItemId, c.MediaVersionId, c.LibraryId, titles.GetValueOrDefault(c.ItemId),
            c.State, c.ReleasedReason, c.DeleteAt, c.Action, c.Step, c.Bytes, c.LastError, c.Attempts, c.RunId, [.. rules[c.Id].Order()],
            c.CreatedAt, c.ChangedAt, c.Version))];
    }

    /// <summary>
    /// Titel für Admins, auch entfernter Items und solcher in Bibliotheken im Löschen: Kandidaten im Zustand <c>Deleted</c> zeigen
    /// auf Items mit <c>RemovedAt</c>. Die Zeile bleibt, solange ein Kandidat oder eine Markierung auf sie zeigt (FK <c>RESTRICT</c>).
    /// </summary>
    private static async Task<Dictionary<Guid, string>> TitlesAsync(SnugshelfDbContext db, List<Guid> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];
        return await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.Title }).ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);
    }
}
