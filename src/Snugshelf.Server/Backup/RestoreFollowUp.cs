using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Jobs;

namespace Snugshelf.Server.Backup;

/// <summary>
/// Startschritt 9, Nachlauf einer Restore-Marke <c>Ready</c> (ARCHITECTURE §9, D52): in einer Transaktion alle
/// <c>TokenGeneration</c>s erhöhen (außer <c>--keep-logins</c>), <c>AccessChangedAt</c> aller User auf jetzt (D157 (4), Zahl im
/// Audit unter <c>syncResetUsers</c>), Sicherheits-Audit <c>DatabaseRestored</c>, alle Jobs in
/// <c>Queued</c> und <c>Running</c> auf <c>Interrupted</c> mit <c>db.restored</c>, Marke löschen. Nach dem Commit den
/// Cache leeren und die <c>AdminNotice</c> anlegen. Fachliche Teile (Sessions schließen M3, Löschläufe anhalten M4)
/// tragen Module als <see cref="IRestoreFollowUpStep"/> bei (D63): im selben Kontext und derselben Transaktion, nach den
/// eigenen Teilen, vor dem Löschen der Marke, ihr Zähler im Audit unter <c>steps</c>. Läuft vor Schritt 10, also auch
/// vor dem Scheduler (Schritt 15).
/// After the module steps: the steps of the addons loaded in step 8a (<see cref="IAddonRestoreStepSource"/>); every other
/// addon gets <c>RestorePending</c> (count in the audit under <c>restorePendingAddons</c>).
/// </summary>
public sealed partial class RestoreFollowUp(
    IDatabaseProvider provider,
    IDbContextFactory<SnugshelfDbContext> contexts,
    AuthRevocation revocation,
    IAdminNotices notices,
    IEnumerable<IRestoreFollowUpStep> steps,
    IEnumerable<IAddonRestoreStepSource> addonSteps,
    ISessionRegistry sessions,
    TimeProvider time,
    ILogger<RestoreFollowUp> logger)
{
    /// <summary>Gibt <c>true</c> zurück, wenn eine Marke abgearbeitet wurde.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var backup = provider.CreateBackup();
        var marker = await backup.ReadMarkerAsync(cancellationToken).ConfigureAwait(false);
        if (marker is null)
            return false;
        if (marker.State != RestoreMarkerState.Ready)
            throw new InvalidOperationException("Restore marker InProgress reached step 9, step 7 should have stopped the start.");

        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        AllUsersChange? revoked = null;
        int interrupted;
        List<string> deleting;
        var afterCommit = new List<IAfterCommit>();
        IReadOnlyList<SessionEnding> endings;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            // Ohne IGenerationRaisedStep: Sessions schließt der eigene Schritt immer, auch mit --keep-logins (D81, M-2).
            if (!marker.KeepLogins)
                revoked = await revocation.RaiseAllGenerationsAsync(db, runSteps: false, cancellationToken).ConfigureAwait(false);

            interrupted = await db.Jobs.Where(j => j.State == JobState.Queued || j.State == JobState.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.State, JobState.Interrupted)
                    .SetProperty(j => j.Error, JobErrors.DbRestored)
                    .SetProperty(j => j.FinishedAt, now), cancellationToken).ConfigureAwait(false);

            // A restore rewinds data behind every client's sync point (D157 (4)).
            var syncReset = await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.AccessChangedAt, now), cancellationToken).ConfigureAwait(false);

            deleting = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt != null)
                .OrderBy(l => l.Name).Select(l => l.Name).ToListAsync(cancellationToken).ConfigureAwait(false);

            var stepCounts = new JsonObject();
            var context = new RestoreFollowUpContext(marker.ArchivedAt, marker.KeepLogins, now);
            foreach (var step in steps.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                var result = await step.RunAsync(db, context, cancellationToken).ConfigureAwait(false);
                stepCounts[step.Name] = result.Affected;
                if (result.AfterCommit is { } effect)
                    afterCommit.Add(effect);
            }

            var loadedAddons = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in addonSteps)
            {
                loadedAddons.UnionWith(source.LoadedAddonIds);
                foreach (var step in source.Steps)
                {
                    var result = await step.RunAsync(db, context, cancellationToken).ConfigureAwait(false);
                    stepCounts[step.Name] = result.Affected;
                    if (result.AfterCommit is { } effect)
                        afterCommit.Add(effect);
                }
            }
            var pendingAddons = await db.AddonStates.Where(a => !loadedAddons.Contains(a.AddonId))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.RestorePending, true), cancellationToken).ConfigureAwait(false);

            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.DatabaseRestored, new JsonObject
            {
                ["archivedAt"] = marker.ArchivedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["keepLogins"] = marker.KeepLogins,
                ["preRestoreArchive"] = marker.PreRestoreArchive,
                ["revokedUsers"] = revoked?.Users ?? 0,
                ["interruptedJobs"] = interrupted,
                ["syncResetUsers"] = syncReset,
                ["restorePendingAddons"] = pendingAddons,
                ["steps"] = stepCounts,
            }), now);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            await backup.DeleteMarkerAsync(db, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            endings = db.SessionEndings.Drain();
        }

        revoked?.Committed();
        sessions.ApplyEnded(endings);
        foreach (var effect in afterCommit)
            effect.Committed();
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, BackupErrors.Restored, string.Empty,
            NoticeMessage(marker, deleting), cancellationToken).ConfigureAwait(false);
        LogDone(logger, marker.ArchivedAt, marker.KeepLogins, interrupted);
        return true;
    }

    /// <summary>Text der <c>AdminNotice</c> (D52, D53, E-5).</summary>
    public static string NoticeMessage(RestoreMarker marker, IReadOnlyList<string> deletingLibraries)
    {
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(deletingLibraries);
        var text = new System.Text.StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"The database was restored from an archive as of {marker.ArchivedAt:u}. ");
        text.Append(marker.KeepLogins
            ? "Sign-ins were kept (--keep-logins). "
            : "All sign-ins and API keys were revoked, everyone signs in again. ");
        text.Append("Locks, sign-outs and deleted API keys since then are undone: review users and API keys. ");
        text.Append(marker.PreRestoreArchive is { } archive
            ? $"The state before the restore, including the security audit of that time, is in the pre-restore archive {archive}. It can only be restored with an image that knows its schema. "
            : "There is no pre-restore archive (the target database was empty, or --no-safety-backup was used). ");
        text.Append("Jobs that were queued or running in the archive were interrupted and are not restarted. ");
        text.Append("Files deleted since the archive time are still known to the database: expect a scan to stop because of the mass-loss protection.");
        if (deletingLibraries.Count > 0)
        {
            text.Append(" Libraries marked for deletion in the archive: ").Append(string.Join(", ", deletingLibraries.Take(20)));
            if (deletingLibraries.Count > 20)
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $" and {deletingLibraries.Count - 20} more");
            text.Append(". Continue with DELETE again or take them back with cancel-delete.");
        }
        return text.ToString();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restore follow-up done: archive as of {ArchivedAt}, keep logins {KeepLogins}, {Interrupted} job(s) interrupted")]
    private static partial void LogDone(ILogger logger, DateTimeOffset archivedAt, bool keepLogins, int interrupted);
}
