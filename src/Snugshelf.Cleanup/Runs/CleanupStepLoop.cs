using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.DeleteViaManager;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Runs;

/// <summary>Ausgang von <see cref="CleanupStepLoop.ExecuteAsync"/>: <c>Deleted</c> oder <c>Failed</c> samt Code und allen gelöschten Dateien.</summary>
public sealed record CleanupStepLoopResult(bool Succeeded, string? FailedCode, IReadOnlyList<CleanupDeletedFile> FilesDeleted);

/// <summary>
/// Die Schritt-Schleife eines Kandidaten (M4 Welle 0b, Review B-2), eine Stelle für den Lauf (<c>m4-candidates</c>) und die
/// Tests der Aktionen (<c>m4-actions</c>, <c>m4-arr-delete</c>). Der Kandidat ist schon <c>Executing</c>
/// (<c>BeginExecutingAsync</c> samt erneuter Prüfung macht der Lauf), der Aufrufer hält den Lauf-Lock.
/// <para>
/// Je Schritt unter den <see cref="ICleanupAction.StepLockKeys"/> der Aktion (Re-Review R-H5, z. B. <c>trash</c>, über Schritt
/// und Commit): <see cref="ICleanupAction.ExecuteStepAsync"/> ab dem gespeicherten <c>Step</c>, dann in einer Transaktion
/// <c>ICleanupFileRemovals.RecordAsync</c> (gelöschte Dateien und Unmonitor-Pflichten je Instanz), für
/// <see cref="CleanupStepResult.UnmonitoredInstances"/> deren Pflicht löschen samt Audit <c>Unmonitored</c> (R-B2, D145),
/// <see cref="CleanupStepResult.TrashEntries"/>, <c>AdvanceAsync</c> bzw. am Ende <c>CompleteAsync</c> (Bytes = Summe aller
/// <c>FilesDeleted</c>, R-M2) oder <c>FailAsync</c>. Nach dem Commit die Client-Events und der Teil-Scan über
/// <see cref="CleanupScanRequests"/> mit den Dateien dieses Schritts.
/// </para>
/// <para>
/// Nach dem Seiteneffekt wird nie abgebrochen (R-B1): Das Speichern läuft mit <see cref="CancellationToken.None"/> wie der
/// Endzustand im <c>JobScheduler</c>, der Token wird erst vor dem nächsten Schritt geprüft.
/// </para>
/// Ein Abbruch vor dem Speichern (Absturz, <see cref="OperationCanceledException"/>, Fehler der Aktion) lässt den Kandidaten beim
/// zuletzt gespeicherten Schritt stehen, <c>Resume</c> setzt dort fort; jeder Schritt einer Aktion ist deshalb idempotent. Ein
/// Schritt muss vorankommen (späterer <c>Step</c> oder neue gelöschte Dateien, R-M1), sonst wirft die Schleife, statt endlos zu laufen.
/// </summary>
public sealed class CleanupStepLoop(
    IDbContextFactory<SnugshelfDbContext> contexts, ICleanupCandidates candidates, ICleanupFileRemovals removals, CleanupScanRequests scans,
    IJobLock locks, IMediaManagers managers, TimeProvider time)
{
    public async Task<CleanupStepLoopResult> ExecuteAsync(ICleanupAction action, CleanupExecution execution, CleanupPlan plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(plan);
        var files = execution.FilesDeleted.ToList();
        if (plan.FailedCode is { } planned)
        {
            var deleted = await FinishAsync(execution, execution.Step, CleanupStepResult.Fail(planned, plan.Message ?? planned), files).ConfigureAwait(false);
            return deleted ? new CleanupStepLoopResult(true, null, files) : new CleanupStepLoopResult(false, planned, files);
        }

        var step = execution.Step;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CleanupStepResult result;
            await using (await HoldAsync(action.StepLockKeys, cancellationToken).ConfigureAwait(false))
            {
                var current = execution with { Step = step, FilesDeleted = files.ToList() };
                result = await action.ExecuteStepAsync(current, plan, cancellationToken).ConfigureAwait(false);
                var added = result.Deleted.Where(d => files.All(f => f.MediaFileId != d.MediaFileId)).DistinctBy(d => d.MediaFileId).ToList();
                if (result.FailedCode is null && result.NextStep != CleanupStep.Done && !CleanupSteps.IsBefore(step, result.NextStep) && added.Count == 0)
                    throw new InvalidOperationException($"Action {action.Action} did not advance candidate {execution.CandidateId} past {step}.");
                if (added.Count > 0 && !CleanupFiles.Fits([.. files, .. added]))
                {
                    result = result with
                    {
                        NextStep = CleanupStep.None, Deleted = [], FailedCode = CleanupErrors.ArrMismatch,
                        Message = $"The deleted files of this candidate would exceed {CleanupCandidate.MaxFilesDeletedLength} characters; finish it by hand.",
                    };
                    added = [];
                }
                files.AddRange(added);
                if (await FinishAsync(execution, step, result, files).ConfigureAwait(false))
                    return new CleanupStepLoopResult(true, null, files);
            }
            if (result.FailedCode is { } code)
                return new CleanupStepLoopResult(false, code, files);
            if (result.NextStep == CleanupStep.Done)
                return new CleanupStepLoopResult(true, null, files);
            if (CleanupSteps.IsBefore(step, result.NextStep))
                step = result.NextStep;
        }
    }

    private async Task<IAsyncDisposable> HoldAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) =>
        keys.Count == 0 ? NoLock.Instance : await locks.AcquireAllAsync(keys, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Schreibt das Ergebnis eines Schritts in einer Transaktion, danach Events und Teil-Scan. Ohne Abbruch-Token: Der Seiteneffekt
    /// ist schon geschehen, ein Abbruch hier verlöre <c>FilesDeleted</c>, die Unmonitor-Pflicht oder die Papierkorb-Zeile.
    /// D110: Scheitert nach dem Löschen aller Dateien nur der Unmonitor (Schritt <c>FilesDeleted</c>, <c>arr_unavailable</c>) und
    /// liegt die Pflicht in <c>ExternalPendingAction</c>, endet der Kandidat <c>Deleted</c>; die Pflicht erledigt der nächste Lauf.
    /// <c>true</c> = so als gelöscht abgeschlossen.
    /// </summary>
    private async Task<bool> FinishAsync(CleanupExecution execution, CleanupStep step, CleanupStepResult result, IReadOnlyList<CleanupDeletedFile> allFiles)
    {
        var ct = CancellationToken.None;
        var id = execution.CandidateId;
        var now = time.GetUtcNow();
        CandidateChange? change = null;
        var deletedWithDuty = false;
        await using (var db = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            if (result.Deleted.Count > 0 || result.Unmonitor.Count > 0)
                await removals.RecordAsync(db, id, result.Deleted, result.Unmonitor, now, ct).ConfigureAwait(false);
            var unmonitored = result.UnmonitoredInstances.Count > 0
                ? await UnmonitoredAsync(db, execution, result.UnmonitoredInstances, now).ConfigureAwait(false)
                : [];
            foreach (var entry in result.TrashEntries)
            {
                entry.CandidateId ??= id;
                entry.ItemId ??= execution.ItemId;
                db.TrashEntries.Add(entry);
            }
            if (result.FailedCode is { } failed && step == CleanupStep.FilesDeleted && failed == CleanupErrors.ArrUnavailable
                && (db.ExternalPendingActions.Local.Any(a => a.CandidateId == id)
                    || await db.ExternalPendingActions.AnyAsync(a => a.CandidateId == id && !unmonitored.Contains(a.Id), ct).ConfigureAwait(false)))
            {
                deletedWithDuty = true;
                change = await candidates.CompleteAsync(db, id, allFiles.Sum(f => f.Size), now, ct).ConfigureAwait(false);
            }
            else if (result.FailedCode is { } code)
                change = await candidates.FailAsync(db, id, code, result.Message ?? code, now, ct).ConfigureAwait(false);
            else if (result.NextStep == CleanupStep.Done)
                change = await candidates.CompleteAsync(db, id, allFiles.Sum(f => f.Size), now, ct).ConfigureAwait(false);
            else
                await candidates.AdvanceAsync(db, id, result.NextStep, now, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        change?.Committed();
        if (result.Deleted.Count > 0)
            await scans.EnqueueAsync(execution.LibraryId, result.Deleted.Select(d => (d.MediaFileId, d.Path)).ToList(), ct).ConfigureAwait(false);
        return deletedWithDuty;
    }

    /// <summary>
    /// Unmonitor of these instances done: their duties of the candidate go, one audit <c>Unmonitored</c> per duty with
    /// <c>arrInstanceId</c> and <c>kind</c> (dieselbe Form wie der Prozessor offener Pflichten; <c>kind</c> is the audit detail
    /// name of the service's manager). An instance without a row (duty never created) still gets an entry with <c>kind</c>
    /// from the candidate's scope. Returns the removed row ids.
    /// </summary>
    private async Task<List<Guid>> UnmonitoredAsync(SnugshelfDbContext db, CleanupExecution execution, IReadOnlyList<Guid> instances,
        DateTimeOffset now)
    {
        var id = execution.CandidateId;
        var wanted = instances.Distinct().ToList();
        // Im Change Tracker: RecordAsync kann die Pflicht im selben Schritt gerade erst angelegt haben.
        var duties = db.ExternalPendingActions.Local.Where(a => a.CandidateId == id && wanted.Contains(a.ServiceId)).ToList();
        duties.AddRange(await db.ExternalPendingActions.Where(a => a.CandidateId == id && wanted.Contains(a.ServiceId))
            .ToListAsync(CancellationToken.None).ConfigureAwait(false));
        duties = [.. duties.DistinctBy(a => a.Id)];
        var runId = await db.CleanupCandidates.Where(c => c.Id == id).Select(c => c.RunId).SingleAsync(CancellationToken.None).ConfigureAwait(false);
        var owners = await db.ExternalServices.AsNoTracking().Where(s => wanted.Contains(s.Id)).Select(s => new { s.Id, s.AddonId, s.Kind })
            .ToDictionaryAsync(s => s.Id, s => (s.AddonId, s.Kind), CancellationToken.None).ConfigureAwait(false);
        foreach (var instance in wanted)
        {
            var mine = duties.Where(d => d.ServiceId == instance).ToList();
            foreach (var duty in mine)
            {
                CleanupAudit.Add(db, CleanupAuditAction.Unmonitored, execution.ItemId, id, runId, null, now,
                    new JsonObject { ["arrInstanceId"] = duty.ServiceId.ToString("D"), ["kind"] = DetailName(owners, duty) });
                db.ExternalPendingActions.Remove(duty);
            }
            if (mine.Count == 0)
            {
                CleanupAudit.Add(db, CleanupAuditAction.Unmonitored, execution.ItemId, id, runId, null, now,
                    new JsonObject { ["arrInstanceId"] = instance.ToString("D"), ["kind"] = execution.Scope.ToString() });
            }
        }
        return [.. duties.Select(d => d.Id)];
    }

    private string DetailName(Dictionary<Guid, (string AddonId, string Kind)> owners, ExternalPendingAction duty) =>
        ManagerActions.DetailName(owners.TryGetValue(duty.ServiceId, out var owner) ? managers.For(owner.AddonId, owner.Kind) : null, duty.ActionKind);

    private sealed class NoLock : IAsyncDisposable
    {
        public static NoLock Instance { get; } = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
