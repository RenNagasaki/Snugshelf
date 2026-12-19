using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.DeleteViaArr;

/// <summary>
/// Offene Unmonitor-Pflichten (<c>ExternalPendingAction</c>, D106 (3), Review B-1), unabhängig vom Kandidaten (auch <c>Released</c>
/// oder hart gelöscht). Je Zeile <see cref="ArrUnmonitor.RunAsync"/> mit den gespeicherten IDs: Erfolg → Zeile weg samt Audit
/// <c>Unmonitored</c> (<c>arrInstanceId</c>, <c>kind</c>, wie die Schritt-Schleife; Re-Review R-B2), Fehler → <c>Attempts</c> und
/// <c>LastError</c>, ab <see cref="NoticeAfter"/> Fehlversuchen Admin-Hinweis <c>cleanup.unmonitor_pending</c> (Scope = Instanz).
/// Der Aufrufer hält den Lauf-Lock.
/// </summary>
public sealed class ArrUnmonitorProcessor(IDbContextFactory<SnugshelfDbContext> contexts, IArrClient arr, IAdminNotices notices, TimeProvider time)
    : ICleanupUnmonitors
{
    public const int NoticeAfter = 3;

    public async Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        List<ExternalPendingAction> duties;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            duties = await db.ExternalPendingActions.AsNoTracking().Where(a => ArrActionKinds.All.Contains(a.ActionKind))
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        int done = 0, failed = 0;
        foreach (var duty in duties)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ids = ArrUnmonitorIds.Parse(duty.Payload);
            var result = ids is null || !ArrActionKinds.TryParse(duty.ActionKind, out var kind)
                ? ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, CleanupErrors.ArrMismatch)
                : await ArrUnmonitor.RunAsync(arr, duty.ServiceId, kind, ids, cancellationToken).ConfigureAwait(false);
            // Nach dem Aufruf an *arr ohne Abbruch speichern, sonst ginge ein gelungener Unmonitor als offen verloren.
            var attempts = await StoreAsync(duty, result, CancellationToken.None).ConfigureAwait(false);
            if (result.IsOk)
            {
                done++;
                continue;
            }
            failed++;
            if (attempts >= NoticeAfter)
            {
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.UnmonitorPending, duty.ServiceId.ToString("D"),
                    $"Unmonitoring {ArrActionKinds.DetailName(duty.ActionKind)} ({duty.Payload}) failed {attempts} times: {result.Code}. *arr may download the deleted files again.",
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        return new CleanupUnmonitorOutcome(done, failed, duties.Count - done);
    }

    /// <summary>Erfolg: Zeile löschen und Audit schreiben (Kandidat, Item und Lauf, soweit der Kandidat noch da ist). Fehler: Versuch zählen.</summary>
    private async Task<int> StoreAsync(ExternalPendingAction duty, ArrCallResult<bool> result, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.ExternalPendingActions.SingleOrDefaultAsync(a => a.Id == duty.Id, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return 0;
        if (!result.IsOk)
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
            new JsonObject { ["arrInstanceId"] = row.ServiceId.ToString("D"), ["kind"] = ArrActionKinds.DetailName(row.ActionKind) });
        db.ExternalPendingActions.Remove(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return row.Attempts;
    }
}
