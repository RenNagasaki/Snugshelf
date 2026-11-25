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
    public static Task<int> ToDryRunAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> ruleIds, string reason, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return ToDryRunAsync(db, ruleIds, reason, notify: true, now, cancellationToken);
    }

    /// <summary>
    /// Wie oben, für Admin-Aktionen (Review M-4, <c>m4-rules</c>): <paramref name="reason"/> darf leer sein (<c>disarm</c>),
    /// ohne <paramref name="notify"/> entsteht kein Admin-Hinweis (wer <c>disarm</c> oder <c>PUT</c> schickt, weiß es schon).
    /// Server-seitige Gründe nehmen die Überladung mit Hinweis.
    /// </summary>
    public static async Task<int> ToDryRunAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> ruleIds, string? reason, bool notify, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ruleIds);
        if (notify)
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
            if (!notify)
                continue;
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, reason!, NoticeScope(rule.Id),
                $"Cleanup rule '{rule.Name}' was switched back to dry run ({reason}). Check it and arm it again.", now, cancellationToken)
                .ConfigureAwait(false);
        }
        await CleanupCandidateRelease.ForRulesAsync(db, [.. rules.Select(r => r.Id)], now, cancellationToken).ConfigureAwait(false);
        return rules.Count;
    }

    /// <summary>
    /// Feste Auswahl prüfen (Review M-5a): Hat eine <c>Explicit</c>-Regel einen gesperrten User, geht sie in den DryRun
    /// (<c>cleanup.rule.user_set_changed</c>). Ruft der Lauf vor der Auswertung, nicht das Sperren. <c>true</c> = zurückgesetzt.
    /// </summary>
    public static async Task<bool> CheckUserSetAsync(SnugshelfDbContext db, CleanupRule rule, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.UserSet != CleanupUserSet.Explicit || rule.DryRun)
            return false;
        var disabled = await (from link in db.CleanupRuleUsers
                              join user in db.Users on link.UserId equals user.Id
                              where link.RuleId == rule.Id && user.Disabled
                              select link.UserId).AnyAsync(cancellationToken).ConfigureAwait(false);
        return disabled && await ToDryRunAsync(db, [rule.Id], CleanupDryRunReasons.UserSetChanged, now, cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// Löscht eine Regel (Re-Review R-H2): ihr angehaltener Lauf wird verworfen wie mit <c>discard</c>, ihre
    /// <c>Pending</c>-Kandidaten verlieren die Regel (<see cref="CleanupCandidateRelease"/>), dann fällt die Regel.
    /// <c>CleanupRun.RuleId</c> wird per FK <c>null</c>, das Lösch-Audit bleibt. Gibt die geänderten Kandidaten zurück.
    /// </summary>
    public static async Task<IReadOnlyList<CleanupCandidate>> DeleteRuleAsync(SnugshelfDbContext db, Guid ruleId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        foreach (var run in await db.CleanupRuns.Where(r => r.RuleId == ruleId && r.State == CleanupRunState.Paused).ToListAsync(cancellationToken).ConfigureAwait(false))
            await CleanupRunTransitions.DiscardAsync(db, run, now, cancellationToken).ConfigureAwait(false);
        var changed = await CleanupCandidateRelease.ForRulesAsync(db, [ruleId], now, cancellationToken).ConfigureAwait(false);
        if (await db.CleanupRules.FindAsync([ruleId], cancellationToken).ConfigureAwait(false) is { } rule)
            db.CleanupRules.Remove(rule);
        return changed;
    }

    /// <summary>Scope der Admin-Hinweise einer Regel.</summary>
    public static string NoticeScope(Guid ruleId) => "cleanup-rule:" + ruleId.ToString("D");
}

/// <summary>
/// Freigeben von Kandidaten, deren Regel wegfällt (DELETION_RULES „Regel geändert“, Review M-10): Die Zeile der Regel
/// verschwindet vom Kandidaten. Ein <c>Pending</c>-Kandidat ohne andere scharfe Regel wird <c>Released</c>, sonst gilt die
/// sanfteste Aktion der übrigen. <c>DeleteAt</c> bleibt (nie früher als angekündigt). <c>Executing</c> bleibt unberührt,
/// die erneute Prüfung vor dem Löschen hält ihn auf. Freigegebene bekommen das Lösch-Audit <c>Released</c>. Gibt alle
/// geänderten Kandidaten zurück; die Client-Events sendet <c>ICleanupCandidates.ReleaseForRuleAsync</c> nach dem Commit,
/// bei <see cref="CleanupRuleTransitions.ToDryRunAsync"/> (Teilnehmer, Löschschritt) entfallen sie.
/// </summary>
public static class CleanupCandidateRelease
{
    public static async Task<IReadOnlyList<CleanupCandidate>> ForRulesAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> ruleIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ruleIds);
        if (ruleIds.Count == 0)
            return [];
        var ids = ruleIds.ToList();
        var candidateIds = await db.CleanupCandidateRules.Where(r => ids.Contains(r.RuleId)).Select(r => r.CandidateId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (candidateIds.Count == 0)
            return [];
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
        foreach (var candidate in pending)
        {
            var actions = remaining.Where(r => r.CandidateId == candidate.Id).Select(r => r.Action).ToList();
            if (actions.Count == 0)
            {
                candidate.State = CleanupCandidateState.Released;
                candidate.ReleasedReason = CleanupReleaseReasons.Rule;
                CleanupAudit.Add(db, CleanupAuditAction.Released, candidate, null, now,
                    new System.Text.Json.Nodes.JsonObject { ["reason"] = CleanupReleaseReasons.Rule });
            }
            else
            {
                candidate.Action = CleanupActions.Gentlest(actions);
            }
            candidate.ChangedAt = now;
        }
        return pending;
    }
}

/// <summary>Übergänge eines Laufs, die mehrere Stellen brauchen (Route <c>discard</c>, Löschen einer Regel).</summary>
public static class CleanupRunTransitions
{
    /// <summary>
    /// Verwirft einen angehaltenen Lauf ohne Freigabe (D105 (3)): Lauf → <c>Discarded</c>, sein Job →
    /// <c>Interrupted</c> mit <c>cleanup.run_discarded</c>, die Kandidaten bleiben <c>Pending</c>. <c>false</c>, wenn er nicht angehalten war.
    /// </summary>
    public static async Task<bool> DiscardAsync(SnugshelfDbContext db, CleanupRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(run);
        if (run.State != CleanupRunState.Paused)
            return false;
        run.State = CleanupRunState.Discarded;
        run.FinishedAt = now;
        if (run.JobId is { } jobId)
        {
            await db.Jobs.Where(j => j.Id == jobId && j.State == JobState.WaitingForApproval).ExecuteUpdateAsync(u => u
                .SetProperty(j => j.State, JobState.Interrupted)
                .SetProperty(j => j.Error, Snugshelf.Core.Cleanup.CleanupErrors.RunDiscarded)
                .SetProperty(j => j.FinishedAt, now), cancellationToken).ConfigureAwait(false);
        }
        return true;
    }
}
