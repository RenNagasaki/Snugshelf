using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.DeleteViaManager;

/// <summary>
/// Open follow-up actions (<c>ExternalPendingAction</c>, D106 (3), review B-1, decision 11), independent of the candidate
/// (also <c>Released</c> or hard deleted). Each row runs through <c>RunActionAsync</c> of its service's manager with the
/// stored payload: success (or an entry the manager no longer knows) -> row gone with audit <c>Unmonitored</c>
/// (<c>arrInstanceId</c>, <c>kind</c> = the manager's audit detail name, as the step loop; re-review R-B2); failure ->
/// <c>Attempts</c> and <c>LastError</c>, from <see cref="NoticeAfter"/> failed attempts admin notice
/// <c>cleanup.unmonitor_pending</c> (scope = service). An action kind the manager does not declare fails with
/// <c>cleanup.arr_mismatch</c>; a row whose manager is not available is skipped without counting an attempt. The caller
/// holds the run lock.
/// </summary>
public sealed class ManagerActionProcessor(IDbContextFactory<SnugshelfDbContext> contexts, ManagerOwnership ownership, IAdminNotices notices, TimeProvider time)
    : ICleanupUnmonitors
{
    public const int NoticeAfter = 3;

    public async Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        List<ExternalPendingAction> duties;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            duties = await db.ExternalPendingActions.AsNoTracking().OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        if (duties.Count == 0)
            return new CleanupUnmonitorOutcome(0, 0, 0);
        var services = await ownership.LoadServicesAsync(cancellationToken).ConfigureAwait(false);

        int done = 0, failed = 0;
        foreach (var duty in duties)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (services.Find(duty.ServiceId) is not { } service)
                continue;
            var result = ManagerActions.Declares(service.Manager, duty.ActionKind)
                ? await service.Manager.RunActionAsync(service.Record, duty.ActionKind, duty.Payload, cancellationToken).ConfigureAwait(false)
                : ManagerCallResult<bool>.Unavailable(CleanupErrors.ArrMismatch);
            var detail = ManagerActions.DetailName(service.Manager, duty.ActionKind);
            // Store without the token after calling the manager, or a successful action would be lost as open.
            var attempts = await StoreAsync(duty, result, detail, CancellationToken.None).ConfigureAwait(false);
            if (ManagerActions.IsDone(result))
            {
                done++;
                continue;
            }
            failed++;
            if (attempts >= NoticeAfter)
            {
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.UnmonitorPending, duty.ServiceId.ToString("D"),
                    $"Unmonitoring {detail} ({duty.Payload}) failed {attempts} times: {result.Code}. The media manager may download the deleted files again.",
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        return new CleanupUnmonitorOutcome(done, failed, duties.Count - done);
    }

    /// <summary>Success: delete the row and write the audit (candidate, item and run, as far as the candidate still exists). Failure: count the attempt.</summary>
    private async Task<int> StoreAsync(ExternalPendingAction duty, ManagerCallResult<bool> result, string detail, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.ExternalPendingActions.SingleOrDefaultAsync(a => a.Id == duty.Id, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return 0;
        if (!ManagerActions.IsDone(result))
        {
            row.Attempts++;
            row.LastError = result.Code;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return row.Attempts;
        }

        var candidate = row.CandidateId is { } id
            ? await db.CleanupCandidates.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Id, c.ItemId, c.RunId })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        CleanupAudit.Add(db, CleanupAuditAction.Unmonitored, candidate?.ItemId, candidate?.Id, candidate?.RunId, null, time.GetUtcNow(),
            new JsonObject { ["arrInstanceId"] = row.ServiceId.ToString("D"), ["kind"] = detail });
        db.ExternalPendingActions.Remove(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return row.Attempts;
    }
}
