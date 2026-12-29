using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Jobs;

namespace Snugshelf.Server.Addons.DataDeletion;

/// <summary>
/// Job <c>addon-delete-data</c> (work package scope item 13), target = the <c>AddonState</c> row. Holds only
/// <c>addon-install:{id}</c> (taken = <c>addon.busy</c>) and checks the preconditions again. Step 1 deletes each service
/// of the addon through <see cref="ExternalServiceChanges"/> on its own context (a refused call's queued changes go with
/// it): its pending actions, the row, and its <c>Sent</c> requests become <c>Failed</c> with <c>addon.data_deleted</c>;
/// a refusal or a held participant lock fails the job with <c>addon.deletion_running</c> and leaves the rest for a rerun.
/// Step 2 rewrites the notification switches per user, then deletes the remaining rows in one transaction (queued jobs
/// of the addon end <c>Interrupted</c> with <c>addon.job_data_deleted</c>) and audits <c>AddonDataDeleted</c>. Files are
/// touched only for a retired first-party addon: its <c>/config/addons/&lt;id&gt;/</c> is deleted before step 2's
/// transaction, so a failed folder deletion leaves every row of step 2 for a rerun.
/// </summary>
public sealed partial class AddonDeleteDataJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    AddonDataDeletion checks,
    ExternalServiceChanges changes,
    IJobLock locks,
    INotificationKinds notificationKinds,
    IEventBus events,
    TimeProvider time,
    ILogger<AddonDeleteDataJob> logger) : IJobHandler
{
    private const int PrefsAttempts = 5;

    private static readonly IReadOnlyList<ContentKind> EveryContentKind = Enum.GetValues<ContentKind>();

    public string Kind => JobKinds.AddonDeleteData;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var stateId = context.TargetId ?? throw new JobFailedException(JobErrors.InvalidParameters, "The job needs the addon state row as target.");
        var userId = context.ReadParameters<AddonDeleteDataJobParameters>().UserId;
        var addonId = await AddonIdAsync(stateId, cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(AddonErrors.NotFound, $"The addon state {stateId} does not exist.");

        await using var held = await locks.TryAcquireAsync(JobLockKeys.AddonInstall(addonId), cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(AddonInstallErrors.Busy, $"Another change to the addon {addonId} is running.");
        await CheckAsync(stateId, addonId, cancellationToken).ConfigureAwait(false);

        var counts = new Counts();
        try
        {
            await DeleteServicesAsync(addonId, counts, cancellationToken).ConfigureAwait(false);
            await RewritePrefsAsync(addonId, counts, cancellationToken).ConfigureAwait(false);
            DeleteFirstPartyFolder(addonId);
            await DeleteRestAsync(stateId, addonId, userId, counts, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (counts.Services > 0 && !counts.Complete)
        {
            await AuditIncompleteAsync(addonId, userId, counts).ConfigureAwait(false);
            throw;
        }
        finally
        {
            context.SetResult(counts.Result());
        }
        LogDeleted(logger, addonId, counts.Services, counts.AddonData);
    }

    private async Task<string?> AddonIdAsync(Guid stateId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.AddonStates.AsNoTracking().Where(a => a.Id == stateId).Select(a => a.AddonId).SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task CheckAsync(Guid stateId, string addonId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.Id == stateId, cancellationToken).ConfigureAwait(false);
        var problem = row is null ? AddonDataDeletion.NotFound(addonId) : await checks.RefusalAsync(db, row, cancellationToken).ConfigureAwait(false);
        if (problem is not null)
            throw new JobFailedException(problem.Code, problem.Message);
    }

    /// <summary>The checks under the held lock let only a retired first-party row keep its folder; the id test is a second guard.</summary>
    private void DeleteFirstPartyFolder(string addonId)
    {
        var folder = checks.Folder(addonId);
        if (FirstPartyBundleContents.IsFirstPartyId(addonId) && Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    /// <summary>Step 1: one service per protocol call, each on a fresh context, oldest first.</summary>
    private async Task DeleteServicesAsync(string addonId, Counts counts, CancellationToken cancellationToken)
    {
        List<(Guid Id, DateTimeOffset CreatedAt)> services;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            services = [.. (await db.ExternalServices.AsNoTracking().Where(s => s.AddonId == addonId).Select(s => new { s.Id, s.CreatedAt })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(s => (s.Id, s.CreatedAt))];
        foreach (var (id, _) in services.OrderBy(s => s.CreatedAt).ThenBy(s => s.Id))
            await DeleteServiceAsync(id, counts, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteServiceAsync(Guid id, Counts counts, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var service = await db.ExternalServices.SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (service is null)
            return;
        var change = new ExternalServiceChange(ExternalServiceChangeKind.Deleted, service.Id, service.AddonId, service.Kind,
            ExternalServiceChange.PointsOf(service.Points), EveryContentKind);
        var pending = 0;
        List<MediaRequest> failed = [];
        var outcome = await changes.CommitAsync(db, change, context =>
        {
            pending = context.ExternalPendingActions.Where(a => a.ServiceId == id).ExecuteDelete();
            failed = [.. context.MediaRequests.Where(r => r.ServiceId == id && r.Status == MediaRequestStatus.Sent)];
            foreach (var request in failed)
            {
                request.Status = MediaRequestStatus.Failed;
                request.FailureCode = RequestErrors.DataDeleted;
            }
            context.ExternalServices.Remove(service);
        }, cancellationToken).ConfigureAwait(false);
        if (!outcome.IsCommitted)
        {
            throw new JobFailedException(AddonInstallErrors.DeletionRunning,
                $"A deletion run holds the service {id} ({(outcome.Locked ? "locked" : outcome.RefusedCode)}); retry after it finished.");
        }
        counts.Services++;
        counts.PendingActions += pending;
        counts.RequestsFailed += failed.Count;
        foreach (var request in failed)
            events.Publish(new RequestChangedClientEvent(request.UserId, request.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Failed)));
    }

    /// <summary>
    /// Drops the switched-off kinds <c>&lt;addonId&gt;:*</c> per user (a stale <c>Version</c> reads again). Before the
    /// transaction of step 2 because it is idempotent and a rerun repeats it.
    /// </summary>
    private async Task RewritePrefsAsync(string addonId, Counts counts, CancellationToken cancellationToken)
    {
        var prefix = addonId + ":";
        List<Guid> users;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            users = await db.Users.AsNoTracking().Where(u => u.NotificationPrefs != null && u.NotificationPrefs.Contains(prefix)).Select(u => u.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (users.Count == 0)
            return;
        var registered = await notificationKinds.RegisteredAsync(cancellationToken).ConfigureAwait(false);
        foreach (var userId in users)
        {
            if (await RewritePrefsAsync(userId, prefix, cancellationToken).ConfigureAwait(false) is not { } off)
                continue;
            counts.NotificationPrefs++;
            events.Publish(new NotificationPrefsClientEvent(userId, [.. registered.Where(off.Contains)]));
        }
    }

    /// <summary>The user's remaining switched-off kinds after the rewrite, <c>null</c> when nothing changed.</summary>
    private async Task<IReadOnlySet<string>?> RewritePrefsAsync(Guid userId, string prefix, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
            if (user is null)
                return null;
            var stored = NotificationPrefsJson.Stored(user.NotificationPrefs);
            var kept = stored.Where(k => !k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (kept.Count == stored.Count)
                return null;
            user.NotificationPrefs = NotificationPrefsJson.Serialize(kept);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return kept.ToHashSet(StringComparer.Ordinal);
            }
            catch (DbUpdateConcurrencyException) when (attempt < PrefsAttempts)
            {
            }
        }
    }

    /// <summary>Step 2: every other row of the addon in one transaction: its store, then under <see cref="AddonRowLock"/> the rest, foreign keys first, then the audit.</summary>
    private async Task DeleteRestAsync(Guid stateId, string addonId, Guid? userId, Counts counts, CancellationToken cancellationToken)
    {
        var prefix = addonId + ":";
        var codePrefix = addonId + ".";
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        counts.AddonData = await db.AddonData.Where(d => d.AddonId == addonId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await AddonRowLock.TakeAsync(db, addonId, cancellationToken).ConfigureAwait(false);
        counts.FeedFollows = await db.FeedFollows.Where(f => db.FeedSources.Any(s => s.Id == f.FeedSourceId && s.AddonId == addonId))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.FeedSources = await db.FeedSources.Where(s => s.AddonId == addonId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.FeedEntryStates = await db.FeedEntryStates.Where(s => s.SourceKind == addonId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.Notifications = await db.UserNotifications.Where(n => n.Kind.StartsWith(prefix)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.ItemThemes = await db.ItemThemes.Where(t => t.SourceName.StartsWith(prefix)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.AdminNotices = await db.AdminNotices.Where(n => n.Scope == addonId || n.Code.StartsWith(codePrefix))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        counts.JobsCancelled = await db.Jobs.Where(j => j.State == JobState.Queued && j.Kind.StartsWith(prefix))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.State, JobState.Interrupted)
                .SetProperty(j => j.Error, AddonInstallErrors.JobDataDeleted)
                .SetProperty(j => j.FinishedAt, now), cancellationToken).ConfigureAwait(false);
        counts.AddonState = await db.AddonStates.Where(a => a.Id == stateId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await AddAuditAsync(db, addonId, userId, counts, complete: true, now, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        counts.Complete = true;
    }

    /// <summary>The audit of a run that failed after step 1 deleted services, in its own context.</summary>
    private async Task AuditIncompleteAsync(string addonId, Guid? userId, Counts counts)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            await AddAuditAsync(db, addonId, userId, counts, complete: false, time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The job fails with its own error; a failed audit write must not replace it.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogAuditFailed(logger, e, addonId);
        }
    }

    private static async Task AddAuditAsync(SnugshelfDbContext db, string addonId, Guid? userId, Counts counts, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var actor = userId is { } id && await db.Users.AnyAsync(u => u.Id == id, cancellationToken).ConfigureAwait(false) ? userId : null;
        var detail = new JsonObject { ["addonId"] = addonId, ["complete"] = complete };
        var result = new JsonObject();
        foreach (var (key, value) in counts.Result())
            result[key] = value;
        detail["counts"] = result;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonDataDeleted, detail, ActorId: actor), now);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted the data of addon {AddonId}: {Services} services, {AddonData} store rows")]
    private static partial void LogDeleted(ILogger logger, string addonId, int services, int addonData);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not audit the incomplete data deletion of addon {AddonId}")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception, string addonId);

    /// <summary>What one run deleted or changed, for <c>Job.Result</c> and the audit.</summary>
    private sealed class Counts
    {
        public int Services { get; set; }

        public int PendingActions { get; set; }

        public int RequestsFailed { get; set; }

        public int NotificationPrefs { get; set; }

        public int FeedFollows { get; set; }

        public int FeedSources { get; set; }

        public int FeedEntryStates { get; set; }

        public int Notifications { get; set; }

        public int ItemThemes { get; set; }

        public int AdminNotices { get; set; }

        public int JobsCancelled { get; set; }

        public int AddonData { get; set; }

        public int AddonState { get; set; }

        public bool Complete { get; set; }

        public IReadOnlyDictionary<string, long> Result() => new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["services"] = Services,
            ["pending-actions"] = PendingActions,
            ["requests-failed"] = RequestsFailed,
            ["notification-prefs"] = NotificationPrefs,
            ["feed-follows"] = FeedFollows,
            ["feed-sources"] = FeedSources,
            ["feed-entry-states"] = FeedEntryStates,
            ["user-notifications"] = Notifications,
            ["item-themes"] = ItemThemes,
            ["admin-notices"] = AdminNotices,
            ["jobs-cancelled"] = JobsCancelled,
            ["addon-data"] = AddonData,
            ["addon-state"] = AddonState,
        };
    }
}
