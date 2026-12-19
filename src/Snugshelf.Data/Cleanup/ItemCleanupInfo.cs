using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// <see cref="IItemCleanupInfo"/>: aktive Kandidaten (<c>Pending</c>/<c>Executing</c>) der Items und ihrer Versionen, die
/// eigenen Markierungen und den Admin-Schutz, Regelnamen nur für Admins. Je Aufruf ein Kontext und höchstens drei Abfragen.
/// Liest nur Kandidaten und Markierungen, keine Items (die Sicht prüft der Aufrufer).
/// </summary>
public sealed class ItemCleanupInfo(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IItemCleanupInfo
{
    public async Task<IReadOnlyDictionary<Guid, CleanupBadge>> GetAsync(ItemViewer viewer, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, CleanupBadge>();
        if (itemIds.Count == 0)
            return result;
        var ids = itemIds.Distinct().ToList();
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidates = await db.CleanupCandidates.AsNoTracking()
            .Where(c => ids.Contains(c.ItemId) && (c.State == CleanupCandidateState.Pending || c.State == CleanupCandidateState.Executing))
            .Select(c => new { c.Id, c.ItemId, c.DeleteAt, c.Action })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        var marks = await db.KeepMarks.AsNoTracking()
            .Where(m => ids.Contains(m.ItemId) && (m.Locked || (m.UserId == userId && (m.ExpiresAt == null || m.ExpiresAt > now))))
            .Select(m => new { m.ItemId, m.UserId, m.Locked, m.ExpiresAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        ILookup<Guid, string>? names = null;
        if (viewer.IsAdmin && candidates.Count > 0)
        {
            var candidateIds = candidates.Select(c => c.Id).ToList();
            var rows = await (from link in db.CleanupCandidateRules
                              join rule in db.CleanupRules on link.RuleId equals rule.Id
                              where candidateIds.Contains(link.CandidateId)
                              select new { link.CandidateId, rule.Name })
                .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var itemOf = candidates.ToDictionary(c => c.Id, c => c.ItemId);
            names = rows.ToLookup(r => itemOf[r.CandidateId], r => r.Name);
        }

        var byItem = candidates.ToLookup(c => c.ItemId);
        var marksByItem = marks.ToLookup(m => m.ItemId);
        foreach (var id in ids)
        {
            var first = byItem[id].OrderBy(c => c.DeleteAt).FirstOrDefault();
            var itemMarks = marksByItem[id].ToList();
            if (first is null && itemMarks.Count == 0)
                continue;
            // NotifyOnly wird nie fällig (m4-candidates, R-M8): Datum nur von einem löschenden Kandidaten.
            first = byItem[id].Where(c => c.Action != CleanupAction.NotifyOnly).OrderBy(c => c.DeleteAt).FirstOrDefault() ?? first;
            var own = itemMarks.FirstOrDefault(m => m.UserId == userId && !m.Locked);
            result[id] = new CleanupBadge(
                first is { Action: not CleanupAction.NotifyOnly } ? first.DeleteAt : null,
                first?.Action,
                own is not null,
                own?.ExpiresAt,
                itemMarks.Any(m => m.Locked),
                names is null ? (viewer.IsAdmin ? [] : null) : [.. names[id].Distinct().Order(StringComparer.Ordinal)]);
        }
        return result;
    }
}
