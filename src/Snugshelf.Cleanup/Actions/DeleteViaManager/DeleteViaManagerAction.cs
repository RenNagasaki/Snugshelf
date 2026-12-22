using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.DeleteViaManager;

/// <summary>
/// <c>DeleteViaArr</c> (stored name; <see cref="CleanupAction.DeleteViaManager"/>) as a resumable state machine
/// (DELETION_RULES "Additionally for <c>DeleteViaArr</c>" 1 to 5, D12, D20, D106 (3), D145, plan
/// <c>m8-ext-requests-managers</c> decisions 8 and 10). Files are deleted only through the media manager service that owns
/// them and only file by file, never with a fallback to direct deletion.
/// <para>
/// Owners (D145): before <c>FilesDeleted</c> they come from a <see cref="ManagerOwnershipSnapshot"/> per run and content kind
/// (<see cref="CleanupExecution.Cache"/>), which must be complete. <c>Unknown</c> -> <c>cleanup.arr_unavailable</c>,
/// <c>None</c>/<c>Ambiguous</c> -> <c>cleanup.arr_mismatch</c>, all files of one version share one owner. The local files are
/// split into deletion targets (service, entry key, owned files), handled in snapshot service order, each verified only
/// against its own service. From <c>FilesDeleted</c> on, owners are never resolved again: services and entries come from the
/// <c>serviceId</c>/<c>entryKey</c> of <c>FilesDeleted</c> and the open duties.
/// </para>
/// <para>
/// Steps (each one transaction of the step loop): <c>None</c> -> <c>Verified</c> (the comparison ran in
/// <see cref="PrepareAsync"/>) -> <c>FilesDeleting</c> (stored before the first file is deleted; re-review R-H3) -> one file
/// per step through its service, freshly compared before -> <c>FilesDeleted</c> (no service has open files) -> every open
/// duty through its manager -> <c>Unmonitored</c> -> optionally the entry per service (the manager decides by the service's
/// settings, movie or series scope only) -> <c>EntryRemoved</c> -> <c>Done</c>.
/// </para>
/// <para>
/// Every step with deleted files reports its service's duty for the whole scope (R-M4), the loop creates at most one per
/// service. After the delete call the step no longer reacts to the token (R-B1). From <c>FilesDeleting</c> on, a
/// <c>MediaFile</c> the manager no longer reports and that is missing at its path counts as deleted by us (R-H3). Reads
/// <c>Item</c> directly (row in <c>ItemVisibilityTests</c>). A service whose manager is not available fails the step with
/// <c>cleanup.arr_unavailable</c>.
/// </para>
/// </summary>
public sealed class DeleteViaManagerAction(
    IDbContextFactory<SnugshelfDbContext> contexts, ManagerOwnership ownership, ILibraryPathGuard guard, IItemKinds kinds)
    : ICleanupAction
{
    private const string ServicesCacheKey = "manager-services";

    public CleanupAction Action => CleanupAction.DeleteViaManager;

    /// <summary>
    /// Every library of the rule must be managed (D145: a service of its content kind covers one of its folders); read-only
    /// mounts are fine (the manager deletes). Codes: <see cref="ManagerOwnership.CheckArmAsync(IReadOnlyList{Library}, IReadOnlyList{LibraryFolder}, CancellationToken)"/>.
    /// </summary>
    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ownership.CheckArmAsync(context.Libraries, context.Folders, cancellationToken);
    }

    public async Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        if (Unattributed(execution) is { } legacy)
            return CleanupPlan.Fail(CleanupErrors.ArrMismatch, legacy);
        // After the deletion there is nothing left to compare; a newly downloaded file must not block the unmonitor.
        if (!CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleted))
            return new CleanupPlan([], 0);
        var owners = await OwnersAsync(execution, cancellationToken).ConfigureAwait(false);
        if (owners.Failure is { } failure)
            return failure;
        var planned = new List<CleanupPlannedFile>();
        foreach (var target in owners.Targets)
        {
            var loaded = await LoadAsync(owners.Subject, target, cancellationToken).ConfigureAwait(false);
            if (loaded.Failure is { } unavailable)
                return unavailable;
            var verified = await VerifyAsync(execution, loaded, cancellationToken).ConfigureAwait(false);
            if (verified.FailedCode is not null)
                return verified;
            planned.AddRange(verified.Files);
        }
        if (planned.Count == 0 && execution.FilesDeleted.Count == 0)
            return CleanupPlan.Fail(CleanupErrors.ArrMismatch, "Neither the media manager nor the disk has a file of this item to delete.");
        return new CleanupPlan(planned, planned.Where(p => p.FileKey is not null).Sum(p => p.Size));
    }

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(plan);
        if (execution.Step is CleanupStep.FilesDeleting or CleanupStep.FilesDeleted or CleanupStep.Unmonitored && Unattributed(execution) is { } legacy)
            return Task.FromResult(CleanupStepResult.Fail(CleanupErrors.ArrMismatch, legacy));
        return execution.Step switch
        {
            CleanupStep.None => Task.FromResult(new CleanupStepResult(CleanupStep.Verified, [])),
            CleanupStep.Verified => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [])),
            CleanupStep.FilesDeleting => DeleteNextAsync(execution, plan, cancellationToken),
            CleanupStep.FilesDeleted => UnmonitorAsync(execution, cancellationToken),
            CleanupStep.Unmonitored => RemoveEntriesAsync(execution, cancellationToken),
            _ => Task.FromResult(CleanupStepResult.Done),
        };
    }

    /// <summary>
    /// A file recorded without its service (before D145, a row the migration could not rewrite), with the names from before
    /// <c>ManagerEntryKeys</c> or with keys outside the contract's key rule: its owner is unknown, so the candidate fails and
    /// the admin finishes it in the media manager by hand.
    /// </summary>
    private static string? Unattributed(CleanupExecution execution)
    {
        foreach (var file in execution.FilesDeleted)
        {
            if (file.LegacyKeys)
                return $"{file.Path} was recorded with the *arr keys of an older version; finish this candidate in the media manager by hand.";
            if (file.ServiceId is null)
                return $"{file.Path} was deleted without a recorded media manager service; finish this candidate in the media manager by hand.";
            if ((file.FileKey is not null && !ServiceRules.IsValidKey(file.FileKey)) || (file.EntryKey is not null && !ServiceRules.IsValidKey(file.EntryKey)))
                return $"{file.Path} was recorded with keys no media manager writes; finish this candidate in the media manager by hand.";
        }
        return null;
    }

    /// <summary>
    /// Delete one file: the first deletion target (snapshot service order) with remaining files, freshly verified against
    /// only its service, then the manager's delete. <c>EntryNotFound</c> -> compare once more, never continue blindly.
    /// </summary>
    private async Task<CleanupStepResult> DeleteNextAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owners = await OwnersAsync(execution, cancellationToken).ConfigureAwait(false);
            if (owners.Failure is { } failure)
                return Failed(failure);
            var retry = false;
            for (var index = 0; index < owners.Targets.Count && !retry; index++)
            {
                var target = await LoadAsync(owners.Subject, owners.Targets[index], cancellationToken).ConfigureAwait(false);
                if (target.Failure is { } unavailable)
                    return Failed(unavailable);
                var fresh = await VerifyAsync(execution, target, cancellationToken).ConfigureAwait(false);
                if (fresh.FailedCode is not null)
                    return Failed(fresh);

                var gone = fresh.Files.Where(f => f.FileKey is null).ToList();
                if (gone.Count > 0)
                    return new CleanupStepResult(CleanupStep.FilesDeleting, [.. gone.Select(Deleted)]) { Unmonitor = target.Duties() };
                var open = fresh.Files.Where(f => f.FileKey is not null).ToList();
                if (open.Count == 0)
                    continue;
                var next = open[0];
                if (plan.Files.All(p => p.MediaFileId != next.MediaFileId))
                    return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"The media manager reports file {next.Path} that was not in the verified plan.");
                if (!FitsRecord(execution, plan, fresh))
                {
                    return CleanupStepResult.Fail(CleanupErrors.ArrMismatch,
                        $"The deleted files of this candidate would exceed {CleanupCandidate.MaxFilesDeletedLength} characters; finish it by hand.");
                }

                var result = await target.Service!.Manager.DeleteFileAsync(target.Service.Record, target.EntryKey, next.FileKey!, cancellationToken)
                    .ConfigureAwait(false);
                if (result.IsOk)
                {
                    // From here on no abort (R-B1): file and duty go to the loop.
                    var last = open.Count == 1 && index == owners.Targets.Count - 1;
                    return new CleanupStepResult(last ? CleanupStep.FilesDeleted : CleanupStep.FilesDeleting, [Deleted(next)]) { Unmonitor = target.Duties() };
                }
                if (result.Status != ManagerCallStatus.EntryNotFound)
                    return Unavailable(result);
                retry = true;
            }
            if (!retry)
                return new CleanupStepResult(CleanupStep.FilesDeleted, []);
        }
        return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "The media manager answered 'not found' for a verified file twice.");
    }

    /// <summary>Whether every file this candidate may still record fits <c>FilesDeleted</c>, checked before anything of the step is deleted.</summary>
    private static bool FitsRecord(CleanupExecution execution, CleanupPlan plan, CleanupPlan fresh)
    {
        var all = execution.FilesDeleted.ToList();
        foreach (var file in plan.Files.Concat(fresh.Files))
        {
            if (all.All(f => f.MediaFileId != file.MediaFileId))
                all.Add(Deleted(file));
        }
        return CleanupFiles.Fits(all);
    }

    /// <summary>
    /// Run every open duty of the candidate through its service's manager (one per service, the promised payload), in
    /// service-id order. A duty the processor already finished is gone. An action kind the manager does not declare fails
    /// with <c>cleanup.arr_mismatch</c>, a service whose manager is not available with <c>cleanup.arr_unavailable</c>. One
    /// failing service leaves exactly its duty open; the others are reported as
    /// <see cref="CleanupStepResult.UnmonitoredInstances"/> even then (D110 completes the candidate).
    /// </summary>
    private async Task<CleanupStepResult> UnmonitorAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        List<ExternalPendingAction> duties;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            duties = await db.ExternalPendingActions.AsNoTracking().Where(a => a.CandidateId == execution.CandidateId).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        var services = duties.Count > 0 ? await ServicesAsync(execution, cancellationToken).ConfigureAwait(false) : null;
        var done = new List<Guid>();
        CleanupStepResult? failed = null;
        foreach (var duty in duties.OrderBy(d => d.ServiceId).ThenBy(d => d.CreatedAt))
        {
            if (services!.Find(duty.ServiceId) is not { } service)
            {
                failed ??= CleanupStepResult.Fail(CleanupErrors.ArrUnavailable, $"The media manager of service {duty.ServiceId} is not available.");
                continue;
            }
            if (!ManagerActions.Declares(service.Manager, duty.ActionKind))
            {
                failed ??= CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"Duty {duty.Id} has the action kind '{duty.ActionKind}' its media manager does not declare.");
                continue;
            }
            var result = await service.Manager.RunActionAsync(service.Record, duty.ActionKind, duty.Payload, cancellationToken).ConfigureAwait(false);
            if (ManagerActions.IsDone(result))
                done.Add(duty.ServiceId);
            else
                failed ??= Unavailable(result);
        }
        return (failed ?? new CleanupStepResult(CleanupStep.Unmonitored, [])) with { UnmonitoredInstances = done };
    }

    /// <summary>
    /// DELETION_RULES point 4, per service of <c>FilesDeleted</c> in service-id order and only for movie or series scope:
    /// the manager removes the entry when the service's settings ask for it and it reports no file of the entry any more.
    /// A service whose row is gone is skipped. A service with no recorded entry key (a row from before D145) fails the step
    /// with <c>cleanup.arr_mismatch</c> whatever its settings: the contract has no lookup by external ids, so the admin checks
    /// the entry by hand.
    /// </summary>
    private async Task<CleanupStepResult> RemoveEntriesAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        if (execution.Scope is not (CleanupScope.Movie or CleanupScope.Show) || execution.FilesDeleted.Count == 0)
            return CleanupStepResult.Done;
        var serviceIds = execution.FilesDeleted.Select(f => f.ServiceId!.Value).Distinct().Order().ToList();
        var services = await ServicesAsync(execution, cancellationToken).ConfigureAwait(false);

        var removed = false;
        foreach (var serviceId in serviceIds)
        {
            var entryKey = execution.FilesDeleted.Where(f => f.ServiceId == serviceId).Select(f => f.EntryKey).FirstOrDefault(e => e is not null);
            if (services.Find(serviceId) is not { } service)
            {
                if (!services.Names.ContainsKey(serviceId))
                    continue;
                return CleanupStepResult.Fail(CleanupErrors.ArrUnavailable, $"The media manager of service {serviceId} is not available.");
            }
            if (entryKey is null)
            {
                return CleanupStepResult.Fail(CleanupErrors.ArrMismatch,
                    $"The files of media manager service {services.Names.GetValueOrDefault(serviceId) ?? serviceId.ToString("D")} were recorded without their entry; check by hand whether its entry must be removed.");
            }
            var outcome = await service.Manager.RemoveEntryAfterDeleteAsync(service.Record, entryKey, cancellationToken).ConfigureAwait(false);
            if (outcome.Status == ManagerCallStatus.EntryNotFound)
                continue;
            if (!outcome.IsOk)
                return Unavailable(outcome);
            removed |= outcome.Value == ManagerEntryRemoval.Removed;
        }
        return removed ? new CleanupStepResult(CleanupStep.EntryRemoved, []) : CleanupStepResult.Done;
    }

    private static CleanupStepResult Failed(CleanupPlan plan) => CleanupStepResult.Fail(plan.FailedCode!, plan.Message ?? plan.FailedCode!);

    /// <summary>A manager answer <c>cleanup.arr_mismatch</c> stays a mismatch (unusable payload or keys), anything else is unavailable.</summary>
    private static CleanupStepResult Unavailable<T>(ManagerCallResult<T> result) =>
        result.Code == CleanupErrors.ArrMismatch
            ? CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "The media manager cannot use the keys or the payload of this candidate.")
            : CleanupStepResult.Fail(CleanupErrors.ArrUnavailable, $"The media manager service failed with {result.Status} ({result.Code}).");

    private static CleanupDeletedFile Deleted(CleanupPlannedFile file) =>
        new(file.MediaFileId, file.Path, file.Size, file.FileKey, file.ServiceId, file.EntryKey);

    /// <summary>
    /// Comparison (point 1) of one deletion target: every manager file of the scope in this service must match exactly one
    /// not yet deleted <c>MediaFile</c> this service owns (path through the service's mapping, below a library folder, and
    /// size). With scope <c>MediaVersion</c> only the manager files with a path of the version count. An own
    /// <c>MediaFile</c> the manager does not know is a mismatch while it is on disk; missing there, it counts from
    /// <c>FilesDeleting</c> on as deleted by us (<c>FileKey</c> empty, R-H3), before that it is skipped. Bytes = the
    /// manager's size (point 5).
    /// </summary>
    private async Task<CleanupPlan> VerifyAsync(CleanupExecution execution, DeletionTarget target, CancellationToken cancellationToken)
    {
        var deletedPaths = execution.FilesDeleted.Select(f => LocalPaths.NormalizeLocal(f.Path)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var byPath = new Dictionary<string, LocalFile>(StringComparer.Ordinal);
        foreach (var file in target.Files)
        {
            if (LocalPaths.NormalizeLocal(file.Path) is { } normalized)
                byPath[normalized] = file;
        }

        var planned = new List<CleanupPlannedFile>();
        var matched = new HashSet<Guid>();
        var versionOnly = execution.Scope == CleanupScope.MediaVersion;
        foreach (var file in target.ManagerFiles)
        {
            if (file.LocalPath is null)
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Media manager file {file.FileKey} has no path mapping to this server.");
            var local = await guard.ResolveAsync(execution.LibraryId, file.LocalPath, cancellationToken).ConfigureAwait(false);
            if (local is null)
            {
                if (versionOnly)
                    continue;
                return CleanupPlan.Fail(CleanupErrors.PathOutside, $"Media manager file {file.FileKey} maps to {file.LocalPath}, outside the library folders.");
            }
            if (deletedPaths.Contains(local))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"The media manager still reports {local}, which was already deleted.");
            if (!byPath.TryGetValue(local, out var media))
            {
                if (versionOnly)
                    continue;
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Media manager file {local} is no file of this item.");
            }
            if (!matched.Add(media.Id))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"The media manager reports {local} more than once.");
            if (media.Size != file.Size)
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Size of {local} differs: media manager {file.Size}, server {media.Size}.");
            planned.Add(new CleanupPlannedFile(media.Id, local, file.Size, file.FileKey, target.ServiceId, target.EntryKey));
        }

        var deleting = !CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleting);
        foreach (var media in target.Files.Where(m => !matched.Contains(m.Id)))
        {
            var local = await guard.ResolveAsync(execution.LibraryId, media.Path, cancellationToken).ConfigureAwait(false);
            if (local is null)
                return CleanupPlan.Fail(CleanupErrors.PathOutside, $"{media.Path} is outside the library folders.");
            if (File.Exists(local))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"{local} is on disk, but the media manager does not know it.");
            if (deleting)
                planned.Add(new CleanupPlannedFile(media.Id, local, media.Size, null, target.ServiceId, target.EntryKey));
        }
        return new CleanupPlan(planned, 0);
    }

    /// <summary>
    /// The deletion targets of the remaining local files (D145): one composite ownership snapshot per run and content kind,
    /// which must be complete. A file on disk must resolve <c>Owned</c>; a file missing on disk that no service owns is
    /// skipped before <c>FilesDeleting</c> and, from there on, attributed to the owner of its version (or the only owner) as
    /// deleted by us.
    /// </summary>
    private async Task<Owners> OwnersAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        var subject = await SubjectAsync(execution, cancellationToken).ConfigureAwait(false);
        if (subject.Failure is { } invalid)
            return new Owners(subject, [], invalid);
        var deletedIds = execution.FilesDeleted.Select(f => f.MediaFileId).ToHashSet();
        var remaining = subject.Files.Where(f => !deletedIds.Contains(f.Id)).ToList();
        if (remaining.Count == 0)
            return new Owners(subject, []);

        var services = await ServicesAsync(execution, cancellationToken).ConfigureAwait(false);
        var snapshot = await SnapshotAsync(execution, services, subject.ContentKind, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Complete)
        {
            var down = string.Join(", ", snapshot.Services.Where(s => !s.Answered).Select(s => $"{snapshot.NameOf(s.ServiceId)} ({s.Code})"));
            return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"Not every {subject.ContentKind} media manager service answered: {down}."));
        }
        var results = await snapshot.ResolveAsync([.. remaining.Select(f => new OwnershipQuery(f.Path, subject.ExternalIds))], cancellationToken)
            .ConfigureAwait(false);

        var deleting = !CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleting);
        var owned = new Dictionary<Guid, (Guid Service, string Entry)>();
        var orphans = new List<LocalFile>();
        var unclear = new List<(string Path, OwnershipStatus Status)>();
        for (var i = 0; i < remaining.Count; i++)
        {
            var file = remaining[i];
            if (results[i] is { Status: OwnershipStatus.Owned, ServiceId: { } service, EntryKey: { } entry })
            {
                owned[file.Id] = (service, entry);
                continue;
            }
            var local = await guard.ResolveAsync(execution.LibraryId, file.Path, cancellationToken).ConfigureAwait(false);
            if (local is null)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.PathOutside, $"{file.Path} is outside the library folders."));
            if (File.Exists(local))
                unclear.Add((local, results[i].Status));
            else if (deleting)
                orphans.Add(file);
        }
        if (unclear.Count > 0)
        {
            var detail = string.Join(", ", unclear.Select(u => $"{u.Path} ({u.Status})"));
            return new Owners(subject, [], unclear.Any(u => u.Status == OwnershipStatus.Unknown)
                ? CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"The media manager owner of some files cannot be told now: {detail}.")
                : CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"No single media manager service owns: {detail}."));
        }

        var versionOf = subject.Files.ToDictionary(f => f.Id, f => f.VersionId);
        var recorded = execution.FilesDeleted.Where(f => f is { ServiceId: not null, EntryKey: not null })
            .Select(f => (Version: versionOf.GetValueOrDefault(f.MediaFileId), Owner: (f.ServiceId!.Value, f.EntryKey!))).ToList();
        foreach (var version in owned.GroupBy(o => versionOf[o.Key]))
        {
            if (version.Select(o => o.Value).Distinct().Count() > 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"The files of version {version.Key} belong to different media manager services."));
        }
        foreach (var orphan in orphans)
        {
            var siblings = owned.Where(o => versionOf[o.Key] == orphan.VersionId).Select(o => o.Value)
                .Concat(recorded.Where(r => r.Version == orphan.VersionId).Select(r => r.Owner)).Distinct().ToList();
            if (siblings.Count == 0)
                siblings = [.. owned.Values.Concat(recorded.Select(r => r.Owner)).Distinct()];
            if (siblings.Count != 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"{orphan.Path} is gone, but no single media manager service owned it."));
            owned[orphan.Id] = siblings[0];
        }

        var order = snapshot.Services.Select((service, index) => (service.ServiceId, index)).DistinctBy(x => x.ServiceId)
            .ToDictionary(x => x.ServiceId, x => x.index);
        var targets = new List<DeletionTarget>();
        foreach (var service in owned.GroupBy(o => o.Value.Service).OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue)).ThenBy(g => g.Key))
        {
            var entries = service.Select(o => o.Value.Entry).Distinct(StringComparer.Ordinal).ToList();
            if (entries.Count > 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Files of this item belong to several entries of media manager service {service.Key}."));
            var ids = service.Select(o => o.Key).ToHashSet();
            targets.Add(new DeletionTarget(service.Key, entries[0], [.. remaining.Where(f => ids.Contains(f.Id))]) { Service = services.Find(service.Key) });
        }
        return new Owners(subject, targets);
    }

    private Task<ManagerServiceSet> ServicesAsync(CleanupExecution execution, CancellationToken cancellationToken) =>
        execution.Cache is { } cache
            ? cache.GetOrAddAsync(ServicesCacheKey, () => ownership.LoadServicesAsync(cancellationToken))
            : ownership.LoadServicesAsync(cancellationToken);

    private static Task<ManagerOwnershipSnapshot> SnapshotAsync(CleanupExecution execution, ManagerServiceSet services, string contentKind,
        CancellationToken cancellationToken) =>
        execution.Cache is { } cache
            ? cache.GetOrAddAsync("manager-ownership:" + contentKind, () => ManagerOwnership.LoadSnapshotAsync(services, contentKind, cancellationToken))
            : ManagerOwnership.LoadSnapshotAsync(services, contentKind, cancellationToken);

    /// <summary>The manager files of the scope and the duty for one deletion target, read from its service only.</summary>
    private static async Task<DeletionTarget> LoadAsync(Subject subject, DeletionTarget target, CancellationToken cancellationToken)
    {
        if (target.Service is not { } service)
            return target with { Failure = CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"The media manager of service {target.ServiceId} is not available.") };
        var result = await service.Manager.GetEntryFilesAsync(service.Record, target.EntryKey, subject.Scope, cancellationToken).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return target with
            {
                Failure = result.Status == ManagerCallStatus.EntryNotFound
                    ? CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Media manager service {target.ServiceId} does not know entry {target.EntryKey} ({subject.Scope.Level}) any more.")
                    : CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"The media manager service failed with {result.Status} ({result.Code})."),
            };
        }
        return target with { ManagerFiles = result.Value!.Files, PendingAction = result.Value.PendingAction };
    }

    /// <summary>The candidate in manager terms: content kind, scope, external ids of the top item, its files.</summary>
    private async Task<Subject> SubjectAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await ItemAsync(db, execution.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return Subject.Fail(CleanupErrors.ArrMismatch, $"Item {execution.ItemId} does not exist.");
        var levelOf = LevelOf(item.Kind);
        var level = execution.Scope == CleanupScope.MediaVersion
            ? levelOf is EntryLevel.Movie or EntryLevel.Episode ? levelOf : null
            : kinds.ScopeOf(item.Kind) == execution.Scope ? levelOf : null;
        if (level is not { } chosen)
            return Subject.Fail(CleanupErrors.ArrMismatch, $"Scope {execution.Scope} does not fit a {item.Kind}.");

        // The movie or series carries the external ids; season and episode through their parents.
        int? season = null, episode = null;
        var owner = item;
        var role = kinds.RoleOf(item.Kind);
        if (role == ItemKindRole.SeriesGroup)
        {
            season = item.IndexNumber;
            owner = item.ParentId is { } p ? await ItemAsync(db, p, cancellationToken).ConfigureAwait(false) : null;
        }
        else if (role == ItemKindRole.SeriesEntry)
        {
            episode = item.IndexNumber;
            var parent = item.ParentId is { } p ? await ItemAsync(db, p, cancellationToken).ConfigureAwait(false) : null;
            season = parent?.IndexNumber ?? item.ParentIndexNumber;
            owner = parent?.ParentId is { } g ? await ItemAsync(db, g, cancellationToken).ConfigureAwait(false) : null;
        }
        if (owner is null || (role is ItemKindRole.SeriesGroup or ItemKindRole.SeriesEntry && (season is null || (role == ItemKindRole.SeriesEntry && episode is null))))
            return Subject.Fail(CleanupErrors.ArrMismatch, $"Item {item.Id} lacks its series, season or episode number.");

        var externalIds = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == owner.Id).ToDictionaryAsync(e => e.Provider, e => e.Value, cancellationToken)
            .ConfigureAwait(false);
        var files = await FilesAsync(db, execution, item, role is { } r && r.IsContainer(), cancellationToken).ConfigureAwait(false);
        var scope = chosen switch
        {
            EntryLevel.Season => ManagerScope.Season(season!.Value),
            EntryLevel.Episode => ManagerScope.Episode(season!.Value, episode!.Value),
            _ => ManagerScope.Entry,
        };
        var contentKind = chosen == EntryLevel.Movie ? ExternalContentKinds.Movie : ExternalContentKinds.Series;
        return new Subject(contentKind, scope, externalIds, files);
    }

    /// <summary>
    /// The managed level of a kind from content kind and role (D165): a <c>Standalone</c> movie and a <c>Series</c> series by
    /// content kind, season and episode by role; <c>null</c> = nothing a media manager manages.
    /// </summary>
    private EntryLevel? LevelOf(ItemKind kind) => kinds.Describe(kind) switch
    {
        { Role: ItemKindRole.Standalone, ContentKind: ContentKind.Movie } => EntryLevel.Movie,
        { Role: ItemKindRole.Series, ContentKind: ContentKind.Series } => EntryLevel.Series,
        { Role: ItemKindRole.SeriesGroup } => EntryLevel.Season,
        { Role: ItemKindRole.SeriesEntry } => EntryLevel.Episode,
        _ => null,
    };

    private static Task<ItemRow?> ItemAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new ItemRow(i.Id, i.Kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>The candidate's files: the version, or every version of the item and its descendants (series, season, episode).</summary>
    private static async Task<IReadOnlyList<LocalFile>> FilesAsync(SnugshelfDbContext db, CleanupExecution execution, ItemRow item, bool container,
        CancellationToken cancellationToken)
    {
        List<Guid> versions;
        if (execution.Scope == CleanupScope.MediaVersion)
        {
            versions = await db.MediaVersions.AsNoTracking().Where(v => v.Id == execution.MediaVersionId && v.ItemId == item.Id).Select(v => v.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var items = new List<Guid> { item.Id };
            if (container)
                items.AddRange((await ItemHierarchy.LoadAsync(db, [item.Id], cancellationToken).ConfigureAwait(false)).Descendants(item.Id));
            versions = await db.MediaVersions.AsNoTracking().Where(v => items.Contains(v.ItemId)).Select(v => v.Id).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        return await db.MediaFiles.AsNoTracking().Where(f => versions.Contains(f.MediaVersionId)).OrderBy(f => f.Path)
            .Select(f => new LocalFile(f.Id, f.MediaVersionId, f.Path, f.Size)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private enum EntryLevel
    {
        Movie,
        Series,
        Season,
        Episode,
    }

    private sealed record ItemRow(Guid Id, ItemKind Kind, Guid? ParentId, int? IndexNumber, int? ParentIndexNumber);

    private sealed record LocalFile(Guid Id, Guid VersionId, string Path, long Size);

    /// <summary>The candidate in manager terms; <see cref="Failure"/> = it cannot be deleted through a media manager.</summary>
    private sealed record Subject(
        string ContentKind, ManagerScope Scope, IReadOnlyDictionary<string, string> ExternalIds, IReadOnlyList<LocalFile> Files, CleanupPlan? Failure = null)
    {
        public static Subject Fail(string code, string message) =>
            new(ExternalContentKinds.Movie, ManagerScope.Entry, new Dictionary<string, string>(), [], CleanupPlan.Fail(code, message));
    }

    private sealed record Owners(Subject Subject, IReadOnlyList<DeletionTarget> Targets, CleanupPlan? Failure = null);

    /// <summary>
    /// One deletion target: a service, its owning entry and the remaining local files it owns; after
    /// <see cref="LoadAsync"/> also its manager files of the scope and the duty. <see cref="Failure"/> = plan error.
    /// </summary>
    private sealed record DeletionTarget(Guid ServiceId, string EntryKey, IReadOnlyList<LocalFile> Files)
    {
        public ManagerService? Service { get; init; }

        public IReadOnlyList<ManagerFile> ManagerFiles { get; init; } = [];

        public ManagerPendingAction? PendingAction { get; init; }

        public CleanupPlan? Failure { get; init; }

        public IReadOnlyList<ExternalPendingAction> Duties() =>
            PendingAction is { } action ? [new ExternalPendingAction { ServiceId = ServiceId, ActionKind = action.Kind, Payload = action.PayloadJson }] : [];
    }
}
