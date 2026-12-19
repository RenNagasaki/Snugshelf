using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Notices;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// Der Job <c>cleanup-run</c> (Plan <c>m4-candidates</c>, DELETION_RULES „Lebenszyklus“, D21, D105, D106), registriert nach
/// dem Gerüst <see cref="CleanupRunJobHandler"/> (der zuletzt registrierte gewinnt). Verzweigt nach dem Ziel, nicht nach dem
/// Auslöser (Review M-8):
/// <list type="bullet">
/// <item><c>CleanupTrigger</c>: <c>UnmonitorOnly</c> nur die offenen Unmonitors, <c>Resume</c> zusätzlich alle <c>Executing</c>.</item>
/// <item><c>CleanupRule</c> ohne <c>RunId</c>: neuer Lauf. Mit angehaltenem Lauf der Regel nur die Unmonitors.</item>
/// <item><c>CleanupRule</c> mit <c>RunId</c>: freigegebener Lauf. <c>Limits</c> führt die bei <c>StartedAt</c> fälligen ohne
/// Limits aus, <c>Restore</c> wertet neu aus.</item>
/// </list>
/// Alles unter dem Lauf-Lock, den der Lauf nur für den Abgleich der Quellen (D21) und zwischen zwei Kandidaten freigibt.
/// Liest <c>db.Items</c> nur für die Art der Kandidaten (Scope der Ausführung, Zeile in <c>ItemVisibilityTests</c>).
/// </summary>
public sealed partial class CleanupRunner(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    ICleanupUnmonitors unmonitors,
    ICleanupMatcher matcher,
    ICleanupCandidates candidates,
    IKeepExceptions keeps,
    CleanupActionRegistry actions,
    CleanupStepLoop loop,
    IHistorySync historySync,
    IActiveSessions sessions,
    IAdminNotices notices,
    ILibraryVolumes volumes,
    IEventBus events,
    TimeProvider time,
    IItemKinds kinds,
    ILogger<CleanupRunner> logger) : IJobHandler
{
    public string Kind => JobKinds.CleanupRun;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<CleanupRunJobParameters>();
        var counters = new Dictionary<string, long>(StringComparer.Ordinal);
        var cache = new CleanupRunCache();
        try
        {
            if (context.TargetType == JobTargetTypes.CleanupRule && parameters.Trigger == CleanupRunTrigger.Schedule)
            {
                // D57: ein laufendes Backup abwarten, den Lock nur zum Warten holen.
                await (await locks.AcquireAsync(JobLockKeys.Backup, cancellationToken).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
            }
            await using var held = await RunLock.AcquireAsync(locks, cancellationToken).ConfigureAwait(false);
            var outcome = await unmonitors.ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
            counters["cleanup.unmonitored"] = outcome.Done;
            counters["cleanup.unmonitor-open"] = outcome.Remaining;
            if (context.TargetType == JobTargetTypes.CleanupRule && context.TargetId is { } ruleId)
                await RunRuleAsync(context, ruleId, parameters, held, cache, counters, cancellationToken).ConfigureAwait(false);
            else
                await RunTriggerAsync(context, parameters.Trigger, held, cache, counters, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.SetResult(counters);
        }
    }

    /// <summary><c>UnmonitorOnly</c> endet nach den Unmonitors, <c>Resume</c> setzt alle <c>Executing</c> fort (Startschritt 12).</summary>
    private async Task RunTriggerAsync(IJobContext context, CleanupRunTrigger trigger, RunLock held, CleanupRunCache cache, Dictionary<string, long> counters,
        CancellationToken cancellationToken)
    {
        var run = await StartRunAsync(context, null, trigger, false, cancellationToken).ConfigureAwait(false);
        await FinishOnErrorAsync(run, async () =>
        {
            if (trigger == CleanupRunTrigger.Resume)
                await ResumeExecutingAsync(null, run.Id, held, cache, counters, cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
        await FinishRunAsync(run.Id, CleanupRunState.Succeeded).ConfigureAwait(false);
    }

    private async Task RunRuleAsync(IJobContext context, Guid ruleId, CleanupRunJobParameters parameters, RunLock held, CleanupRunCache cache,
        Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        CleanupRule? rule;
        CleanupRun run;
        var approvedLimits = false;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            rule = await db.CleanupRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == ruleId, cancellationToken).ConfigureAwait(false);
            if (rule is null)
                throw new JobFailedException(CleanupErrors.RuleNotFound, $"Cleanup rule {ruleId} does not exist.");
            if (parameters.RunId is { } runId)
            {
                var paused = await db.CleanupRuns.SingleOrDefaultAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
                if (paused is null || paused.RuleId != ruleId || paused.State != CleanupRunState.Paused)
                    throw new JobFailedException(CleanupErrors.RunNotPaused, $"Cleanup run {runId} is not paused.");
                approvedLimits = paused.PausedReason == CleanupPausedReason.Limits;
                paused.State = CleanupRunState.Running;
                paused.PausedReason = null;
                paused.JobId = context.JobId;
                paused.DryRun = rule.DryRun;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                run = paused;
                Publish(run);
            }
            else if (await db.CleanupRuns.AnyAsync(r => r.RuleId == ruleId && r.State == CleanupRunState.Paused, cancellationToken).ConfigureAwait(false))
            {
                // D106 (1): Ein angehaltener Lauf hält seine Regel an; nur die Unmonitors oben liefen.
                counters["cleanup.paused"] = 1;
                return;
            }
            else
            {
                run = await StartRunAsync(context, ruleId, parameters.Trigger, rule.DryRun, cancellationToken).ConfigureAwait(false);
            }
        }

        var parked = false;
        await FinishOnErrorAsync(run, async () =>
        {
            parked = await RunRuleCoreAsync(context, rule, run, approvedLimits, parameters.Trigger, held, cache, counters, cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
        if (!parked)
            await FinishRunAsync(run.Id, CleanupRunState.Succeeded).ConfigureAwait(false);
    }

    /// <summary>Auswertung und Ausführung einer Regel. <c>true</c> = der Lauf hat sich angehalten (Limits).</summary>
    private async Task<bool> RunRuleCoreAsync(IJobContext context, CleanupRule rule, CleanupRun run, bool approvedLimits, CleanupRunTrigger trigger,
        RunLock held, CleanupRunCache cache, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (rule.UserSet == CleanupUserSet.Explicit && !rule.DryRun)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var tracked = await db.CleanupRules.SingleAsync(r => r.Id == rule.Id, cancellationToken).ConfigureAwait(false);
            if (await CleanupRuleTransitions.CheckUserSetAsync(db, tracked, now, cancellationToken).ConfigureAwait(false))
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                rule = await ReloadRuleAsync(rule.Id, cancellationToken).ConfigureAwait(false) ?? rule;
            }
        }
        await CheckMountsAsync(rule, run.Id, cancellationToken).ConfigureAwait(false);
        if (!rule.Enabled)
        {
            counters["cleanup.disabled"] = 1;
            return false;
        }

        if (!approvedLimits)
        {
            var matches = await matcher.MatchAsync(rule, null, cancellationToken).ConfigureAwait(false);
            counters["cleanup.matched"] = matches.Count;
            if (rule.DryRun)
            {
                await RecordDryRunAsync(run.Id, matches, cancellationToken).ConfigureAwait(false);
                return false;
            }
            await MergeCandidatesAsync(rule, run.Id, matches, now, counters, cancellationToken).ConfigureAwait(false);
        }
        else if (rule.DryRun)
        {
            return false;
        }

        return await ExecuteDueAsync(context, rule, run, approvedLimits ? run.StartedAt : now, !approvedLimits, trigger, held, cache, counters, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Mount-Check (Review M-14): Ein Bibliotheksordner der Regel fehlt oder ist leer → Lauf <c>Failed</c>, Hinweis
    /// <c>cleanup.mount_missing</c> je Bibliothek mit den Ordnern, Job scheitert. Ein neuer leerer Ordner blockiert gewollt.
    /// </summary>
    private async Task CheckMountsAsync(CleanupRule rule, Guid runId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folders = await (from link in db.CleanupRuleLibraries
                             join library in db.Libraries on link.LibraryId equals library.Id
                             join folder in db.LibraryFolders on library.Id equals folder.LibraryId
                             where link.RuleId == rule.Id && library.DeletingAt == null
                             select new { library.Id, library.Name, folder.Path })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var missing = folders.Where(f => !volumes.HasEntries(f.Path)).ToList();
        if (missing.Count == 0)
            return;
        var now = time.GetUtcNow();
        foreach (var library in missing.GroupBy(f => (f.Id, f.Name)))
        {
            var paths = string.Join(", ", library.Select(f => f.Path).Order(StringComparer.Ordinal));
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Error, CleanupErrors.MountMissing, "cleanup-mount:" + library.Key.Id.ToString("D"),
                $"Cleanup rule '{rule.Name}' stopped: folder(s) of library '{library.Key.Name}' are missing or empty: {paths}.", now, cancellationToken)
                .ConfigureAwait(false);
        }
        var run = await db.CleanupRuns.SingleAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
        run.State = CleanupRunState.Failed;
        run.FinishedAt = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Publish(run);
        throw new JobFailedException(CleanupErrors.MountMissing, $"{missing.Count} library folder(s) of rule {rule.Id} are missing or empty.");
    }

    /// <summary>DryRun (D106 (2)): nur Zähler und <c>CleanupRunItem</c>, keine Kandidaten.</summary>
    private async Task RecordDryRunAsync(Guid runId, IReadOnlyList<CleanupMatch> matches, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var run = await db.CleanupRuns.SingleAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
        var rule = run.RuleId is { } id ? await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false) : null;
        foreach (var match in matches.DistinctBy(m => (m.ItemId, m.MediaVersionId)))
        {
            db.CleanupRunItems.Add(new CleanupRunItem
            {
                RunId = runId, ItemId = match.ItemId, MediaVersionId = match.MediaVersionId,
                Title = match.Title.Length > CleanupRunItem.MaxTitleLength ? match.Title[..CleanupRunItem.MaxTitleLength] : match.Title,
                Bytes = match.Bytes, Action = rule?.Action ?? CleanupAction.NotifyOnly,
            });
        }
        run.Matched = matches.Count;
        run.Items = matches.Count;
        run.Bytes = matches.Sum(m => m.Bytes);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Scharfe Regel: Treffer → <c>CreateOrMergeAsync</c>, Kandidaten der Regel ohne Treffer → <c>DetachRuleAsync</c> (H-9).
    /// Treffer an Items mit einem <c>Failed</c>-Kandidaten, der schon Dateien gelöscht hat oder noch wiederholt wird, fallen
    /// vorher heraus (R-M3): dort geht es nur über <c>RetryAsync</c> weiter. Ebenso Items mit wirksamer Markierung (<c>IKeepExceptions</c>).
    /// <paramref name="now"/> ist der Zeitpunkt des Laufs, derselbe wie für die Fälligkeit danach: Schonfrist 0 wird im selben Lauf fällig.
    /// </summary>
    private async Task MergeCandidatesAsync(CleanupRule rule, Guid runId, IReadOnlyList<CleanupMatch> matches, DateTimeOffset now,
        Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        CandidateChange created, detached;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var itemIds = matches.Select(m => m.ItemId).Distinct().ToList();
            var failed = await db.CleanupCandidates.AsNoTracking()
                .Where(c => itemIds.Contains(c.ItemId) && c.State == CleanupCandidateState.Failed)
                .Select(c => new { c.ItemId, c.MediaVersionId, c.FilesDeleted, c.LastError, c.Attempts })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var blocked = failed.Where(f => f.FilesDeleted != "[]" || (CleanupRetryPolicy.IsRetryable(f.LastError) && f.Attempts < CleanupRetryPolicy.MaxAttempts))
                .Select(f => (f.ItemId, f.MediaVersionId)).ToHashSet();
            var usable = matches.Where(m => !blocked.Contains((m.ItemId, m.MediaVersionId))).ToList();
            counters["cleanup.blocked-by-failed"] = matches.Count - usable.Count;
            // Ausnahmen schlagen Regeln: auch wenn der Matcher eine Markierung übersähe, entsteht neben ihr kein Kandidat.
            var exceptions = await keeps.FindAsync(db, itemIds, now, cancellationToken).ConfigureAwait(false);
            var keptCount = usable.RemoveAll(m => exceptions.ContainsKey(m.ItemId));
            counters["cleanup.kept-skipped"] = keptCount;
            created = await candidates.CreateOrMergeAsync(db, rule, usable, now, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var hits = matches.Select(m => (m.ItemId, m.MediaVersionId)).ToHashSet();
            var linked = await (from link in db.CleanupCandidateRules
                                join candidate in db.CleanupCandidates on link.CandidateId equals candidate.Id
                                where link.RuleId == rule.Id && candidate.State == CleanupCandidateState.Pending
                                select new { candidate.Id, candidate.ItemId, candidate.MediaVersionId })
                .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var stale = linked.Where(c => !hits.Contains((c.ItemId, c.MediaVersionId))).Select(c => c.Id).ToList();
            detached = await candidates.DetachRuleAsync(db, rule.Id, stale, now, cancellationToken).ConfigureAwait(false);
            var run = await db.CleanupRuns.SingleAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
            run.Matched = matches.Count;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        created.Committed();
        detached.Committed();
        counters["cleanup.candidates"] = created.Count;
        counters["cleanup.detached"] = detached.Count;
        if (rule.Action == CleanupAction.NotifyOnly && created.Created > 0)
        {
            // R-N10: Eine meldende Regel löscht nie, der Hinweis ist ihr einziger Ausgang neben der Kandidatenliste.
            await notices.RaiseAsync(AdminNoticeSeverity.Info, CleanupErrors.NotifyCandidates, "cleanup-notify:" + rule.Id.ToString("D"),
                $"Cleanup rule '{rule.Name}' reported {created.Created} new candidate(s); nothing is deleted.", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Fällige ausführen: erst Wiederholungen (R-M3 (1)) und eigene liegengebliebene <c>Executing</c> (R-M3 (2)), dann die
    /// <c>Pending</c> mit <c>DeleteAt &lt;= cutoff</c> und löschender Aktion (NotifyOnly wird nie fällig, H-3): D21 einmal je
    /// Lauf, erneute Prüfung, Plan, Limits, Ausführung über <see cref="CleanupStepLoop"/>. <c>true</c> = angehalten.
    /// </summary>
    private async Task<bool> ExecuteDueAsync(IJobContext context, CleanupRule rule, CleanupRun run, DateTimeOffset cutoff, bool applyLimits,
        CleanupRunTrigger trigger, RunLock held, CleanupRunCache cache, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        await RetryFailedAsync(rule.Id, counters, cancellationToken).ConfigureAwait(false);
        await ResumeExecutingAsync(rule.Id, run.Id, held, cache, counters, cancellationToken).ConfigureAwait(false);

        var due = await DueAsync(rule.Id, cutoff, null, cancellationToken).ConfigureAwait(false);
        counters["cleanup.due"] = due.Count;
        if (due.Count == 0)
            return false;

        var sync = await SyncSourcesAsync(due, held, cancellationToken).ConfigureAwait(false);

        // Frisch lesen: Die Regel kann inzwischen DryRun oder gelöscht sein, ein Kandidat behalten oder zusammengeführt.
        var fresh = await ReloadRuleAsync(rule.Id, cancellationToken).ConfigureAwait(false);
        if (fresh is null || fresh.DryRun || !fresh.Enabled)
            return false;
        rule = fresh;
        due = await DueAsync(rule.Id, cutoff, [.. due.Select(c => c.Id)], cancellationToken).ConfigureAwait(false);
        var heldBack = await HeldBackBySourcesAsync(due, sync, cancellationToken).ConfigureAwait(false);
        counters["cleanup.held-back"] = heldBack.Count;
        due = [.. due.Where(c => !heldBack.Contains(c.Id))];

        await RecheckRulesAsync(due, counters, cancellationToken).ConfigureAwait(false);
        due = await DueAsync(rule.Id, cutoff, [.. due.Select(c => c.Id)], cancellationToken).ConfigureAwait(false);
        if (due.Count == 0)
            return false;

        var scopes = await ScopesAsync(due, cancellationToken).ConfigureAwait(false);
        var planned = new List<(CleanupCandidate Candidate, ICleanupAction Action, CleanupPlan Plan)>();
        foreach (var candidate in due.Where(c => !Inert(c, scopes)))
        {
            var action = actions.For(candidate.Action);
            var plan = await action.PrepareAsync(Execution(candidate, scopes, cache), cancellationToken).ConfigureAwait(false);
            if (plan.FailedCode is { } code)
            {
                // R-H2: Plan-Fehler vor den Limits, der Kandidat ist noch Pending.
                await InTransactionAsync(db => candidates.FailPendingAsync(db, candidate.Id, code, plan.Message ?? code, time.GetUtcNow(), cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                Count(counters, "cleanup.failed");
                continue;
            }
            planned.Add((candidate, action, plan));
        }

        var bytes = planned.Sum(p => p.Plan.Bytes);
        if (applyLimits && CleanupRunLimits.Exceeds(rule, planned.Count, bytes))
        {
            await PauseAsync(context, rule, run.Id, trigger, planned.Count, bytes, cancellationToken).ConfigureAwait(false);
            return true;
        }

        var items = 0;
        long deletedBytes = 0;
        foreach (var (candidate, action, plan) in planned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var execution = await BeginAsync(candidate, run.Id, scopes, cache, counters, cancellationToken).ConfigureAwait(false);
            if (execution is null)
                continue;
            var result = await ExecuteOneAsync(action, execution, plan, counters, cancellationToken).ConfigureAwait(false);
            if (result is { Succeeded: true })
            {
                items++;
                deletedBytes += result.FilesDeleted.Sum(f => f.Size);
            }
            // Zwischen zwei Kandidaten darf eine wartende Änderung (Regel, Bibliothek) durch.
            await held.YieldAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            var tracked = await db.CleanupRuns.SingleAsync(r => r.Id == run.Id, CancellationToken.None).ConfigureAwait(false);
            tracked.Items += items;
            tracked.Bytes += deletedBytes;
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>R-M3 (1): eigene <c>Failed</c> mit wiederholbarem Code, deren <c>NextAttemptAt</c> erreicht ist → <c>Pending</c>.</summary>
    private async Task RetryFailedAsync(Guid ruleId, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        List<Guid> ids;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            ids = await (from link in db.CleanupCandidateRules
                         join candidate in db.CleanupCandidates on link.CandidateId equals candidate.Id
                         where link.RuleId == ruleId && candidate.State == CleanupCandidateState.Failed && candidate.NextAttemptAt != null
                             && candidate.NextAttemptAt <= now && candidate.Attempts < CleanupRetryPolicy.MaxAttempts
                         select candidate.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var id in ids)
        {
            var change = await InTransactionAsync(db => candidates.RetryAsync(db, id, now, cancellationToken), cancellationToken).ConfigureAwait(false);
            counters["cleanup.retried"] = counters.GetValueOrDefault("cleanup.retried") + change.Count;
        }
    }

    /// <summary>
    /// Liegengebliebene <c>Executing</c> fortsetzen (Startschritt 12 über <c>Resume</c>, R-M3 (2) im Lauf einer Regel) beim
    /// gespeicherten Schritt. Eine Regel mit angehaltenem Lauf → der Kandidat bleibt stehen. D108: Nur wer noch nichts gelöscht hat
    /// (<see cref="Untouched"/>), wird erneut geprüft (Review M-2): D21 wie im Lauf (Quelle nicht abgeglichen oder Wiedergabe →
    /// bleibt stehen), Markierung → <c>Kept</c>, keine Regel trifft mehr → <c>Released</c>. Ein halb gelöschter Kandidat läuft ohne
    /// Prüfung zu Ende; der Teil-Scan kann sein Item schon entfernt haben, die Regel träfe dann nicht mehr.
    /// </summary>
    private async Task ResumeExecutingAsync(Guid? ruleId, Guid runId, RunLock held, CleanupRunCache cache, Dictionary<string, long> counters,
        CancellationToken cancellationToken)
    {
        List<CleanupCandidate> executing;
        Dictionary<Guid, List<Guid>> rulesOf;
        HashSet<Guid> pausedRules;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var query = db.CleanupCandidates.AsNoTracking()
                .Where(c => c.State == CleanupCandidateState.Executing && (c.RunId == null || c.RunId != runId) && c.Attempts <= CleanupRetryPolicy.MaxAttempts);
            if (ruleId is { } id)
                query = query.Where(c => db.CleanupCandidateRules.Any(l => l.CandidateId == c.Id && l.RuleId == id));
            executing = await query.OrderBy(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (executing.Count == 0)
                return;
            var ids = executing.Select(c => c.Id).ToList();
            rulesOf = (await db.CleanupCandidateRules.AsNoTracking().Where(l => ids.Contains(l.CandidateId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                .GroupBy(l => l.CandidateId).ToDictionary(g => g.Key, g => g.Select(l => l.RuleId).ToList());
            pausedRules = [.. await db.CleanupRuns.AsNoTracking().Where(r => r.State == CleanupRunState.Paused && r.RuleId != null)
                .Select(r => r.RuleId!.Value).ToListAsync(cancellationToken).ConfigureAwait(false)];
        }

        var resumable = new List<CleanupCandidate>();
        foreach (var candidate in executing)
        {
            if ((rulesOf.GetValueOrDefault(candidate.Id) ?? []).Any(pausedRules.Contains))
                Count(counters, "cleanup.resume-paused");
            else
                resumable.Add(candidate);
        }
        var heldBack = await HeldBackOnResumeAsync([.. resumable.Where(Untouched)], held, cancellationToken).ConfigureAwait(false);

        var scopes = await ScopesAsync(resumable, cancellationToken).ConfigureAwait(false);
        foreach (var candidate in resumable.Where(c => !Inert(c, scopes)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heldBack.Contains(candidate.Id))
            {
                Count(counters, "cleanup.resume-held-back");
                continue;
            }
            if (Untouched(candidate))
            {
                var now = time.GetUtcNow();
                var kept = await KeepExceptionAsync(candidate.ItemId, cancellationToken).ConfigureAwait(false);
                if (kept is not null || !await AnyRuleMatchesAsync(candidate, rulesOf.GetValueOrDefault(candidate.Id) ?? [], cancellationToken).ConfigureAwait(false))
                {
                    var state = kept is not null ? CleanupCandidateState.Kept : CleanupCandidateState.Released;
                    await InTransactionAsync(db => candidates.AbortExecutingAsync(db, candidate.Id, state, CleanupReleaseReasons.Rule, now, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                    Count(counters, state == CleanupCandidateState.Kept ? "cleanup.kept" : "cleanup.released");
                    continue;
                }
            }
            var execution = Execution(candidate, scopes, cache);
            var action = actions.For(candidate.Action);
            var plan = await action.PrepareAsync(execution, cancellationToken).ConfigureAwait(false);
            await ExecuteOneAsync(action, execution, plan, counters, cancellationToken).ConfigureAwait(false);
            Count(counters, "cleanup.resumed");
        }
    }

    /// <summary>D108: noch keine Datei gelöscht und vor <c>FilesDeleting</c> (ab dort kann ein <c>DELETE</c> schon unterwegs gewesen sein, R-H3).</summary>
    private static bool Untouched(CleanupCandidate candidate) =>
        CleanupSteps.IsBefore(candidate.Step, CleanupStep.FilesDeleting) && CleanupFiles.Read(candidate.FilesDeleted).Count == 0;

    /// <summary>D21 beim Fortsetzen wie im Lauf: Abgleich ohne Lauf-Lock, zurückgehalten wie in <see cref="HeldBackBySourcesAsync"/>.</summary>
    private async Task<HashSet<Guid>> HeldBackOnResumeAsync(IReadOnlyList<CleanupCandidate> untouched, RunLock held, CancellationToken cancellationToken)
    {
        if (untouched.Count == 0)
            return [];
        var sync = await SyncSourcesAsync(untouched, held, cancellationToken).ConfigureAwait(false);
        return await HeldBackBySourcesAsync(untouched, sync, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>D21: Den Lock der Quelle holt <c>IHistorySync</c> selbst und wartet bis zu 30 min, der Lauf-Lock ist so lange frei (D106 (8)).</summary>
    private async Task<IReadOnlyList<HistorySyncResult>> SyncSourcesAsync(IReadOnlyList<CleanupCandidate> list, RunLock held, CancellationToken cancellationToken)
    {
        await held.ReleaseAsync().ConfigureAwait(false);
        try
        {
            return await historySync.SyncItemsAsync([.. list.Select(c => c.ItemId).Distinct()], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await held.ReacquireAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> AnyRuleMatchesAsync(CleanupCandidate candidate, IReadOnlyCollection<Guid> ruleIds, CancellationToken cancellationToken)
    {
        foreach (var rule in await ArmedRulesAsync(ruleIds, cancellationToken).ConfigureAwait(false))
        {
            var matches = await matcher.MatchAsync(rule, [candidate.ItemId], cancellationToken).ConfigureAwait(false);
            if (matches.Any(m => m.ItemId == candidate.ItemId && m.MediaVersionId == candidate.MediaVersionId))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Erneute Prüfung vor dem Löschen: je Regel eines Kandidaten <c>MatchAsync(rule, items)</c>; Regeln, die nicht mehr
    /// treffen, verlieren den Kandidaten (<c>DetachRuleAsync</c>, ohne übrige scharfe Regel <c>Released</c>; wird die Aktion
    /// härter, rückt <c>DeleteAt</c> hinaus, nie härter als angekündigt).
    /// </summary>
    private async Task RecheckRulesAsync(IReadOnlyList<CleanupCandidate> due, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        if (due.Count == 0)
            return;
        var ids = due.Select(c => c.Id).ToList();
        List<CleanupCandidateRule> links;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            links = await db.CleanupCandidateRules.AsNoTracking().Where(l => ids.Contains(l.CandidateId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = due.ToDictionary(c => c.Id);
        var armed = await ArmedRulesAsync([.. links.Select(l => l.RuleId).Distinct()], cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        foreach (var rule in armed)
        {
            var mine = links.Where(l => l.RuleId == rule.Id).Select(l => byId[l.CandidateId]).ToList();
            var matches = await matcher.MatchAsync(rule, [.. mine.Select(c => c.ItemId).Distinct()], cancellationToken).ConfigureAwait(false);
            var hits = matches.Select(m => (m.ItemId, m.MediaVersionId)).ToHashSet();
            var stale = mine.Where(c => !hits.Contains((c.ItemId, c.MediaVersionId))).Select(c => c.Id).ToList();
            if (stale.Count == 0)
                continue;
            var change = await InTransactionAsync(db => candidates.DetachRuleAsync(db, rule.Id, stale, now, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            counters["cleanup.detached"] = counters.GetValueOrDefault("cleanup.detached") + change.Count;
        }
        // Gleich gebliebene Regel-Zeilen von Regeln, die nicht mehr scharf sind, zählen in DetachRuleAsync nicht mit.
        var notArmed = links.Select(l => l.RuleId).Distinct().Except(armed.Select(r => r.Id)).ToList();
        foreach (var ruleId in notArmed)
        {
            var stale = links.Where(l => l.RuleId == ruleId).Select(l => l.CandidateId).ToList();
            await InTransactionAsync(db => candidates.DetachRuleAsync(db, ruleId, stale, now, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// D21: Quellen, die nicht <c>Current</c> melden, halten die Kandidaten ihrer Bibliotheken auf (Hinweis
    /// <c>cleanup.source_unreachable</c> je Quelle), laufende Wiedergaben der Quellen und aktive Sessions (D30) das Item und
    /// seine Vorfahren. Gibt die zurückgehaltenen Kandidaten zurück, die <c>Pending</c> bleiben.
    /// </summary>
    private async Task<HashSet<Guid>> HeldBackBySourcesAsync(IReadOnlyList<CleanupCandidate> due, IReadOnlyList<HistorySyncResult> sync,
        CancellationToken cancellationToken)
    {
        var held = new HashSet<Guid>();
        if (due.Count == 0)
            return held;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var failing = sync.Where(s => s.Outcome != HistorySyncOutcome.Current).ToList();
        if (failing.Count > 0)
        {
            var sourceIds = failing.Select(s => s.ImportSourceId).Distinct().ToList();
            var mapped = await db.ImportSourceLibraries.AsNoTracking().Where(l => sourceIds.Contains(l.ImportSourceId))
                .Select(l => new { l.ImportSourceId, l.LibraryId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var source in failing)
            {
                var libraries = mapped.Where(m => m.ImportSourceId == source.ImportSourceId).Select(m => m.LibraryId).ToHashSet();
                var affected = due.Where(c => libraries.Count == 0 || libraries.Contains(c.LibraryId)).ToList();
                held.UnionWith(affected.Select(c => c.Id));
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.SourceUnreachable, "cleanup-source:" + source.ImportSourceId.ToString("D"),
                    $"Import source {source.ImportSourceId} could not be checked before deleting ({source.Outcome}); {affected.Count} cleanup candidate(s) stay pending.",
                    cancellationToken).ConfigureAwait(false);
            }
        }
        var active = sync.SelectMany(s => s.Active).Select(a => a.ItemId)
            .Concat(sessions.Snapshot().Where(s => s.State == SessionState.Active).Select(s => s.ItemId))
            .ToHashSet();
        if (active.Count > 0)
        {
            var tree = await ItemHierarchy.LoadAsync(db, [.. due.Select(c => c.ItemId).Distinct()], cancellationToken).ConfigureAwait(false);
            foreach (var candidate in due.Where(c => active.Contains(c.ItemId) || tree.Descendants(c.ItemId).Any(active.Contains)))
                held.Add(candidate.Id);
        }
        return held;
    }

    /// <summary>
    /// Limits (Review H-5): Lauf <c>Paused</c>/<c>Limits</c> mit Zahl und Größe aller fälligen, eigene Job-Zeile per bedingtem
    /// Update <c>Running</c> → <c>WaitingForApproval</c> mit <c>RunId</c> im selben Commit (H-6), Hinweis <c>cleanup.run_paused</c>.
    /// </summary>
    private async Task PauseAsync(IJobContext context, CleanupRule rule, Guid runId, CleanupRunTrigger trigger, int count, long bytes,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var parameters = CleanupRunJobParameters.ForRule(rule.Id, trigger, runId).Parameters;
        CleanupRun run;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            run = await db.CleanupRuns.SingleAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
            run.State = CleanupRunState.Paused;
            run.PausedReason = CleanupPausedReason.Limits;
            run.Matched = count;
            run.Bytes = bytes;
            var jobId = context.JobId;
            await db.Jobs.Where(j => j.Id == jobId && j.State == JobState.Running).ExecuteUpdateAsync(u => u
                .SetProperty(j => j.State, JobState.WaitingForApproval)
                .SetProperty(j => j.Parameters, parameters), cancellationToken).ConfigureAwait(false);
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, CleanupErrors.RunPaused, "cleanup-run:" + runId.ToString("D"),
                $"Cleanup rule '{rule.Name}' would delete {count} item(s) ({bytes} bytes), more than its limits allow. Approve or discard the run.",
                now, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        Publish(run);
    }

    /// <summary>
    /// <c>Pending</c> → <c>Executing</c> in eigener Transaktion, direkt davor die Ausnahmen (eine Markierung → <c>Kept</c>).
    /// Gleichzeitiges Behalten (Review M-2) → <c>DbUpdateConcurrencyException</c> → überspringen, der nächste Lauf liest neu.
    /// </summary>
    private async Task<CleanupExecution?> BeginAsync(CleanupCandidate candidate, Guid runId, IReadOnlyDictionary<Guid, CleanupScope?> scopes,
        CleanupRunCache cache, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        CandidateChange change;
        CleanupCandidate? current;
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var exceptions = await keeps.FindAsync(db, [candidate.ItemId], now, cancellationToken).ConfigureAwait(false);
            if (exceptions.TryGetValue(candidate.ItemId, out var keep))
            {
                change = await candidates.KeepAsync(db, [candidate.ItemId], keep.UserIds[0], now, cancellationToken).ConfigureAwait(false);
                current = null;
            }
            else
            {
                change = await candidates.BeginExecutingAsync(db, candidate.Id, runId, now, cancellationToken).ConfigureAwait(false);
                current = change.Count == 0 ? null : await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == candidate.Id, cancellationToken)
                    .ConfigureAwait(false);
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            Count(counters, "cleanup.skipped");
            return null;
        }
        change.Committed();
        if (current is null)
        {
            Count(counters, change.Count > 0 ? "cleanup.kept" : "cleanup.skipped");
            return null;
        }
        // Schritt und Dateien aus dem frisch gelesenen Stand (ein Retry setzt beim gespeicherten Schritt fort).
        return Execution(current, scopes, cache);
    }

    /// <summary>
    /// Ein Kandidat über die Schritt-Schleife. Eine Ausnahme der Aktion lässt ihn <c>Executing</c> (der nächste Lauf setzt fort),
    /// Audit <c>Crashed</c>; beim <see cref="CleanupRetryPolicy.MaxCrashes"/>-ten → <c>Failed</c> mit <c>cleanup.candidate_failed</c> (D109).
    /// </summary>
    private async Task<CleanupStepLoopResult?> ExecuteOneAsync(ICleanupAction action, CleanupExecution execution, CleanupPlan plan,
        Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        try
        {
            var result = await loop.ExecuteAsync(action, execution, plan, cancellationToken).ConfigureAwait(false);
            Count(counters, result.Succeeded ? "cleanup.deleted" : "cleanup.failed");
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogCandidateFailed(logger, e, execution.CandidateId);
            Count(counters, "cleanup.errors");
            if (await RecordCrashAsync(execution, e).ConfigureAwait(false))
                Count(counters, "cleanup.failed");
            return null;
        }
    }

    /// <summary>Audit <c>Crashed</c>, ab <see cref="CleanupRetryPolicy.MaxCrashes"/> Abstürzen <c>Failed</c>. <c>true</c> = gescheitert.</summary>
    private async Task<bool> RecordCrashAsync(CleanupExecution execution, Exception error)
    {
        var ct = CancellationToken.None;
        var id = execution.CandidateId;
        try
        {
            CandidateChange? change = null;
            await using (var db = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false))
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                var candidate = await db.CleanupCandidates.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
                if (candidate is not { State: CleanupCandidateState.Executing })
                    return false;
                var now = time.GetUtcNow();
                var crashes = 1 + await db.CleanupAuditEntries.CountAsync(a => a.CandidateId == id && a.Action == CleanupAuditAction.Crashed, ct).ConfigureAwait(false);
                CleanupAudit.Add(db, CleanupAuditAction.Crashed, candidate, null, now, new JsonObject { ["error"] = error.GetType().Name });
                if (crashes >= CleanupRetryPolicy.MaxCrashes)
                {
                    change = await candidates.FailAsync(db, id, CleanupErrors.CandidateFailed,
                        $"The {CleanupActions.StoredName(candidate.Action)} action stopped with an error {crashes} times ({error.GetType().Name}: {error.Message}).", now, ct).ConfigureAwait(false);
                }
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            change?.Committed();
            return change is not null;
        }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
        {
            LogCrashNotRecorded(logger, e, id);
            return false;
        }
    }

    private async Task<KeepException?> KeepExceptionAsync(Guid itemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = await keeps.FindAsync(db, [itemId], time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return found.GetValueOrDefault(itemId);
    }

    /// <summary>Fällige <c>Pending</c> der Regel (optional nur <paramref name="only"/>), ohne <c>NotifyOnly</c>, mit erreichtem <c>NextAttemptAt</c>.</summary>
    private async Task<List<CleanupCandidate>> DueAsync(Guid ruleId, DateTimeOffset cutoff, IReadOnlyCollection<Guid>? only, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = from candidate in db.CleanupCandidates.AsNoTracking()
                    where candidate.State == CleanupCandidateState.Pending && candidate.Action != CleanupAction.NotifyOnly && candidate.DeleteAt <= cutoff
                        && (candidate.NextAttemptAt == null || candidate.NextAttemptAt <= now)
                        && db.CleanupCandidateRules.Any(l => l.CandidateId == candidate.Id && l.RuleId == ruleId)
                    select candidate;
        if (only is not null)
        {
            var ids = only.ToList();
            query = query.Where(c => ids.Contains(c.Id));
        }
        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        // SQLite sortiert DateTimeOffset nicht serverseitig.
        return [.. rows.OrderBy(c => c.DeleteAt).ThenBy(c => c.Id)];
    }

    private async Task<List<CleanupRule>> ArmedRulesAsync(IReadOnlyCollection<Guid> ruleIds, CancellationToken cancellationToken)
    {
        var ids = ruleIds.ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.CleanupRules.AsNoTracking().Where(r => ids.Contains(r.Id) && !r.DryRun && r.Enabled).OrderBy(r => r.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<CleanupRule?> ReloadRuleAsync(Guid ruleId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.CleanupRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == ruleId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Scope der Ausführung aus der Rolle des Items (Version → <c>MediaVersion</c>, <see cref="CleanupScopeKinds.ScopeOf"/>), Direktleser
    /// von <c>db.Items</c>. <c>null</c> = a kind no item scope chooses (unregistered, D165): the runner skips the candidate.
    /// </summary>
    private async Task<Dictionary<Guid, CleanupScope?>> ScopesAsync(IReadOnlyCollection<CleanupCandidate> list, CancellationToken cancellationToken)
    {
        var ids = list.Select(c => c.ItemId).Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Kind })
            .ToDictionaryAsync(i => i.Id, i => i.Kind, cancellationToken).ConfigureAwait(false);
        return found.ToDictionary(k => k.Key, k => kinds.ScopeOf(k.Value));
    }

    /// <summary>An item-level candidate whose item kind maps to no scope (D165: unregistered kinds are inert).</summary>
    private static bool Inert(CleanupCandidate candidate, IReadOnlyDictionary<Guid, CleanupScope?> scopes) =>
        candidate.MediaVersionId is null && scopes.TryGetValue(candidate.ItemId, out var scope) && scope is null;

    private static CleanupExecution Execution(CleanupCandidate candidate, IReadOnlyDictionary<Guid, CleanupScope?> scopes, CleanupRunCache cache) =>
        new(candidate.Id, candidate.ItemId, candidate.MediaVersionId, candidate.LibraryId,
            candidate.MediaVersionId is not null ? CleanupScope.MediaVersion : scopes.GetValueOrDefault(candidate.ItemId) ?? CleanupScope.Movie,
            candidate.Step, CleanupFiles.Read(candidate.FilesDeleted), cache);

    private async Task<CandidateChange> InTransactionAsync(Func<SnugshelfDbContext, Task<CandidateChange>> transition, CancellationToken cancellationToken)
    {
        CandidateChange change;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            change = await transition(db).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        change.Committed();
        return change;
    }

    private async Task<CleanupRun> StartRunAsync(IJobContext context, Guid? ruleId, CleanupRunTrigger trigger, bool dryRun, CancellationToken cancellationToken)
    {
        var run = new CleanupRun
        {
            RuleId = ruleId, JobId = context.JobId, Trigger = trigger, DryRun = dryRun, State = CleanupRunState.Running, StartedAt = time.GetUtcNow(),
        };
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.CleanupRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Publish(run);
        return run;
    }

    /// <summary>Endzustand nur aus <c>Running</c> (ein angehaltener oder schon gescheiterter Lauf bleibt), ohne Abbruch-Token.</summary>
    private async Task FinishRunAsync(Guid runId, CleanupRunState state)
    {
        CleanupRun? run;
        await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            run = await db.CleanupRuns.SingleOrDefaultAsync(r => r.Id == runId, CancellationToken.None).ConfigureAwait(false);
            if (run is null || run.State != CleanupRunState.Running)
                return;
            run.State = state;
            run.FinishedAt = time.GetUtcNow();
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        Publish(run);
    }

    private async Task FinishOnErrorAsync(CleanupRun run, Func<Task> body)
    {
        try
        {
            await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await FinishRunAsync(run.Id, CleanupRunState.Interrupted).ConfigureAwait(false);
            throw;
        }
        catch
        {
            await FinishRunAsync(run.Id, CleanupRunState.Failed).ConfigureAwait(false);
            throw;
        }
    }

    private void Publish(CleanupRun run) => events.Publish(new CleanupRunChanged(run.Id, run.RuleId, run.State, run.PausedReason, run.Items, run.Bytes));

    private static void Count(Dictionary<string, long> counters, string key) => counters[key] = counters.GetValueOrDefault(key) + 1;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup candidate {CandidateId} stopped with an error; it resumes in the next run until the crash limit")]
    private static partial void LogCandidateFailed(ILogger logger, Exception exception, Guid candidateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The crash of cleanup candidate {CandidateId} could not be recorded")]
    private static partial void LogCrashNotRecorded(ILogger logger, Exception exception, Guid candidateId);
}

/// <summary>Limits eines Laufs (Review H-5): leer oder 0 = unbegrenzt, eine Version zählt als ein Kandidat.</summary>
public static class CleanupRunLimits
{
    public static bool Exceeds(CleanupRule rule, int count, long bytes)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return (rule.MaxItemsPerRun is > 0 and var items && count > items) || (rule.MaxBytesPerRun is > 0 and var max && bytes > max);
    }
}

/// <summary>
/// Der Lauf-Lock, den der Lauf für den Abgleich der Quellen (D21) und zwischen zwei Kandidaten kurz freigibt und wieder holt.
/// </summary>
internal sealed class RunLock(IJobLock locks) : IAsyncDisposable
{
    private IAsyncDisposable? _held;

    public static async Task<RunLock> AcquireAsync(IJobLock locks, CancellationToken cancellationToken)
    {
        var held = new RunLock(locks);
        await held.ReacquireAsync(cancellationToken).ConfigureAwait(false);
        return held;
    }

    public async Task ReleaseAsync()
    {
        if (_held is { } held)
        {
            _held = null;
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task ReacquireAsync(CancellationToken cancellationToken) =>
        _held ??= await locks.AcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);

    /// <summary>Freigeben und sofort wieder anstellen: Wer schon wartet (Semaphore der Reihe nach), kommt dazwischen.</summary>
    public async Task YieldAsync(CancellationToken cancellationToken)
    {
        await ReleaseAsync().ConfigureAwait(false);
        await ReacquireAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => new(ReleaseAsync());
}
