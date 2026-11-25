using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Notices;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Einzige Stelle, die eine Regel vom Server aus in den DryRun setzt (D53, D106): Teilnehmer der Bibliothekslöschung,
/// Löschschritt des Users, ab Welle 0b auch Regeländerung, *arr-Wechsel und gesperrte User der festen Auswahl. Arbeitet im
/// Kontext und in der Transaktion des Aufrufers, speichert die getrackten Änderungen nicht selbst.
/// </summary>
public static class CleanupRuleTransitions
{
    /// <summary>
    /// Setzt die scharfen Regeln unter <paramref name="ruleIds"/> in den DryRun mit <paramref name="reason"/>, gibt ihre
    /// <c>Pending</c>-Kandidaten frei (<see cref="CleanupCandidateRelease.ForRulesAsync"/>) und legt je Regel einen
    /// Admin-Hinweis an. Regeln schon im DryRun bleiben unverändert. Gibt die Zahl der zurückgesetzten Regeln zurück.
    /// </summary>
    public static async Task<int> ToDryRunAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> ruleIds, string reason, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ruleIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (ruleIds.Count == 0)
            return 0;
        var ids = ruleIds.Distinct().ToList();
        var rules = await db.CleanupRules.Where(r => ids.Contains(r.Id) && !r.DryRun).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rules.Count == 0)
            return 0;
        foreach (var rule in rules)
        {
            rule.DryRun = true;
            rule.DryRunReason = reason;
            rule.ArmedAt = null;
            rule.ChangedAt = now;
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, reason, NoticeScope(rule.Id),
                $"Cleanup rule '{rule.Name}' was switched back to dry run ({reason}). Check it and arm it again.", now, cancellationToken)
                .ConfigureAwait(false);
        }
        await CleanupCandidateRelease.ForRulesAsync(db, [.. rules.Select(r => r.Id)], now, cancellationToken).ConfigureAwait(false);
        return rules.Count;
    }

    /// <summary>Scope der Admin-Hinweise einer Regel.</summary>
    public static string NoticeScope(Guid ruleId) => "cleanup-rule:" + ruleId.ToString("D");
}

/// <summary>
/// Freigeben von Kandidaten, deren Regel wegfällt (DELETION_RULES „Regel geändert“, Review M-10): Die Zeile der Regel
/// verschwindet vom Kandidaten. Ein <c>Pending</c>-Kandidat ohne andere scharfe Regel wird <c>Released</c>, sonst gilt die
/// sanfteste Aktion der übrigen. <c>DeleteAt</c> bleibt (nie früher als angekündigt). <c>Executing</c> bleibt unberührt,
/// die erneute Prüfung vor dem Löschen hält ihn auf. Ab Welle 0b ruft <c>ICleanupCandidates.ReleaseForRuleAsync</c> dies auf.
/// </summary>
public static class CleanupCandidateRelease
{
    public static async Task<int> ForRulesAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> ruleIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ruleIds);
        if (ruleIds.Count == 0)
            return 0;
        var ids = ruleIds.ToList();
        var candidateIds = await db.CleanupCandidateRules.Where(r => ids.Contains(r.RuleId)).Select(r => r.CandidateId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (candidateIds.Count == 0)
            return 0;
        var pending = await db.CleanupCandidates.Where(c => candidateIds.Contains(c.Id) && c.State == CleanupCandidateState.Pending)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var pendingIds = pending.Select(c => c.Id).ToList();
        await db.CleanupCandidateRules.Where(r => pendingIds.Contains(r.CandidateId) && ids.Contains(r.RuleId))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var remaining = await (from link in db.CleanupCandidateRules
                               join rule in db.CleanupRules on link.RuleId equals rule.Id
                               where pendingIds.Contains(link.CandidateId) && !rule.DryRun && rule.Enabled
                               select new { link.CandidateId, rule.Action })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var released = 0;
        foreach (var candidate in pending)
        {
            var actions = remaining.Where(r => r.CandidateId == candidate.Id).Select(r => r.Action).ToList();
            if (actions.Count == 0)
            {
                candidate.State = CleanupCandidateState.Released;
                candidate.ReleasedReason = CleanupReleaseReasons.Rule;
                released++;
            }
            else
            {
                candidate.Action = CleanupActions.Gentlest(actions);
            }
            candidate.ChangedAt = now;
        }
        return released;
    }
}
