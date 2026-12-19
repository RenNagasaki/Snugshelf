using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.DeleteViaArr;

/// <summary>
/// <c>DeleteViaArr</c> als fortsetzbarer Zustandsautomat (DELETION_RULES „Zusätzlich für <c>DeleteViaArr</c>“ 1 bis 5, D12, D20,
/// D106 (3), D145). Gelöscht wird nur über die Instanz, die eine Datei besitzt, und nur auf Dateiebene, nie mit Rückfall auf
/// direktes Löschen.
/// <para>
/// Owners (D145): before <c>FilesDeleted</c> they come from an <see cref="IArrOwnershipSnapshot"/> per run and kind
/// (<see cref="CleanupExecution.Cache"/>), which must be complete. <c>Unknown</c> → <c>cleanup.arr_unavailable</c>,
/// <c>None</c>/<c>Ambiguous</c> → <c>cleanup.arr_mismatch</c>, all files of one version share one owner. The local files are
/// split into deletion targets (instance, entry, owned files), handled in instance-id order, each verified only against its
/// own instance. From <c>FilesDeleted</c> on, owners are never resolved again: instances and entries come from the
/// <c>instanceId</c>/<c>arrEntryId</c> of <c>FilesDeleted</c> and the open duties.
/// </para>
/// <para>
/// Schritte (je einer eine Transaktion der Schritt-Schleife): <c>None</c> → <c>Verified</c> (der Abgleich lief in
/// <see cref="PrepareAsync"/>) → <c>FilesDeleting</c> (gespeichert, bevor die erste Datei gelöscht wird; Re-Review R-H3) → je Schritt
/// eine Datei per <c>DELETE …file/{id}</c> an ihre Instanz, vorher frisch abgeglichen → <c>FilesDeleted</c> (no instance has open
/// files) → unmonitor every open duty, one per instance → <c>Unmonitored</c> → optional Eintrag je Instanz entfernen
/// (<c>RemoveEntryAfterDelete</c> of that instance, nur Film/Serie, nur ohne *arr-Dateien) → <c>EntryRemoved</c> → <c>Done</c>.
/// </para>
/// <para>
/// Jeder Schritt mit gelöschten Dateien meldet die Unmonitor-Pflicht seiner Instanz für den ganzen Scope (R-M4), die Schleife legt
/// je Instanz höchstens eine an. Nach dem <c>DELETE</c> reagiert der Schritt nicht mehr auf den Token (R-B1). Ab <c>FilesDeleting</c>
/// gilt eine <c>MediaFile</c>, die *arr nicht mehr meldet und die am Pfad fehlt, als von uns gelöscht (R-H3). Liest <c>Item</c>
/// direkt (Zeile in <c>ItemVisibilityTests</c>).
/// </para>
/// </summary>
public sealed class DeleteViaArrAction(
    IDbContextFactory<SnugshelfDbContext> contexts, IArrClient arr, IArrOwnership ownership, ILibraryPathGuard guard, IItemKinds kinds)
    : ICleanupAction
{
    public CleanupAction Action => CleanupAction.DeleteViaManager;

    /// <summary>
    /// Every library of the rule must be *arr-managed (D145: an instance of its kind covers one of its folders); read-only
    /// mounts are fine (*arr deletes). Not covered → <c>cleanup.rule.arr_missing</c>; not covered while an instance of the
    /// kind did not answer → <c>cleanup.arr_unavailable</c>.
    /// </summary>
    public async Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var coverage = (await ownership.GetLibraryCoverageAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.LibraryId);
        string? code = null;
        foreach (var library in context.Libraries)
        {
            if (!coverage.TryGetValue(library.Id, out var row) || row.Content is null)
                return CleanupErrors.RuleArrMissing;
            if (row.InstanceIds.Count > 0)
                continue;
            if (row.Complete)
                return CleanupErrors.RuleArrMissing;
            code = CleanupErrors.ArrUnavailable;
        }
        return code;
    }

    public async Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        if (Unattributed(execution) is { } legacy)
            return CleanupPlan.Fail(CleanupErrors.ArrMismatch, legacy);
        // Nach dem Löschen gibt es nichts mehr abzugleichen; ein neu geladener Download darf den Unmonitor nicht blockieren.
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
            return CleanupPlan.Fail(CleanupErrors.ArrMismatch, "Neither *arr nor the disk has a file of this item to delete.");
        return new CleanupPlan(planned, planned.Where(p => p.ArrFileId is not null).Sum(p => p.Size));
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
    /// A file recorded without its instance (before D145, a row the migration could not rewrite): its owner is unknown, so
    /// the candidate fails and the admin finishes it in *arr by hand.
    /// </summary>
    private static string? Unattributed(CleanupExecution execution) =>
        execution.FilesDeleted.FirstOrDefault(f => f.InstanceId is null) is { } file
            ? $"{file.Path} was deleted without a recorded *arr instance; finish this candidate in *arr by hand."
            : null;

    /// <summary>
    /// Eine Datei löschen: the first deletion target (instance-id order) with remaining files, freshly verified against only
    /// its instance, then <c>DELETE</c>. 404 → noch einmal abgleichen, nie blind fortsetzen.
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

                var gone = fresh.Files.Where(f => f.ArrFileId is null).ToList();
                if (gone.Count > 0)
                    return new CleanupStepResult(CleanupStep.FilesDeleting, [.. gone.Select(Deleted)]) { Unmonitor = [target.Duty()] };
                var open = fresh.Files.Where(f => f.ArrFileId is not null).ToList();
                if (open.Count == 0)
                    continue;
                var next = open[0];
                if (plan.Files.All(p => p.MediaFileId != next.MediaFileId))
                    return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"*arr reports file {next.Path} that was not in the verified plan.");

                var id = next.ArrFileId!.Value;
                var result = owners.Subject.Kind == ArrKind.Radarr
                    ? await arr.DeleteMovieFileAsync(target.InstanceId, id, cancellationToken).ConfigureAwait(false)
                    : await arr.DeleteEpisodeFileAsync(target.InstanceId, id, cancellationToken).ConfigureAwait(false);
                if (result.IsOk)
                {
                    // Ab hier kein Abbruch mehr (R-B1): Datei und Pflicht gehen an die Schleife.
                    var last = open.Count == 1 && index == owners.Targets.Count - 1;
                    return new CleanupStepResult(last ? CleanupStep.FilesDeleted : CleanupStep.FilesDeleting, [Deleted(next)]) { Unmonitor = [target.Duty()] };
                }
                if (!ArrUnmonitor.IsEntryGone(result))
                    return Unavailable(result);
                retry = true;
            }
            if (!retry)
                return new CleanupStepResult(CleanupStep.FilesDeleted, []);
        }
        return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "*arr answered 404 for a verified file twice.");
    }

    /// <summary>
    /// Unmonitor every open duty of the candidate (one per instance, the promised IDs), in instance-id order. A duty the
    /// processor already finished is gone. One failing instance leaves exactly its duty open; the others are reported as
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
        var done = new List<Guid>();
        CleanupStepResult? failed = null;
        foreach (var duty in duties.OrderBy(d => d.ServiceId).ThenBy(d => d.CreatedAt))
        {
            var ids = ArrUnmonitorIds.Parse(duty.Payload);
            if (ids is null || !ArrActionKinds.TryParse(duty.ActionKind, out var kind))
            {
                failed ??= CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"Unmonitor duty {duty.Id} has unreadable *arr IDs.");
                continue;
            }
            var result = await ArrUnmonitor.RunAsync(arr, duty.ServiceId, kind, ids, cancellationToken).ConfigureAwait(false);
            if (result.IsOk)
                done.Add(duty.ServiceId);
            else
                failed ??= Unavailable(result);
        }
        return (failed ?? new CleanupStepResult(CleanupStep.Unmonitored, [])) with { UnmonitoredInstances = done };
    }

    /// <summary>
    /// DELETION_RULES Punkt 4, per instance of <c>FilesDeleted</c> in instance-id order: nur mit <c>RemoveEntryAfterDelete</c> dieser
    /// Instanz, Scope Film/Serie und erst, wenn *arr keine Datei des Eintrags mehr meldet (sonst bliebe sie ohne Eintrag liegen);
    /// immer <c>deleteFiles=false</c> samt Ausschlussliste. An entry that is gone (GET answers 404) counts as done, so a resume
    /// never sends a second <c>DELETE</c> to an instance.
    /// </summary>
    private async Task<CleanupStepResult> RemoveEntriesAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        if (execution.Scope is not (CleanupScope.Movie or CleanupScope.Show) || execution.FilesDeleted.Count == 0)
            return CleanupStepResult.Done;
        var instanceIds = execution.FilesDeleted.Select(f => f.InstanceId!.Value).Distinct().Order().ToList();
        Dictionary<Guid, (ArrKind Kind, bool RemoveEntry)> instances;
        List<ExternalPendingAction> duties;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            instances = (await db.ExternalServices.AsNoTracking()
                    .Where(a => instanceIds.Contains(a.Id) && a.AddonId == TransitionalArr.AddonId)
                    .Select(a => new { a.Id, a.Kind, a.Settings })
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Where(a => ArrKinds.TryParse(a.Kind, out _))
                .ToDictionary(a => a.Id, a => (ArrKinds.Parse(a.Kind), ArrServiceSettings.Parse(a.Settings)?.RemoveEntryAfterDelete == true));
            duties = await db.ExternalPendingActions.AsNoTracking().Where(a => a.CandidateId == execution.CandidateId).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        var removed = false;
        foreach (var instanceId in instanceIds)
        {
            if (!instances.TryGetValue(instanceId, out var instance) || !instance.RemoveEntry)
                continue;
            var entryId = execution.FilesDeleted.Where(f => f.InstanceId == instanceId).Select(f => f.ArrEntryId).FirstOrDefault(e => e is not null)
                ?? duties.Where(d => d.ServiceId == instanceId).Select(d => ArrUnmonitorIds.Parse(d.Payload)).Select(i => i?.MovieId ?? i?.SeriesId)
                    .FirstOrDefault(e => e is not null);
            if (entryId is null)
            {
                var found = await FindEntryAsync(execution, instanceId, cancellationToken).ConfigureAwait(false);
                if (found.IsEntryNotFound)
                    continue;
                if (!found.IsOk)
                    return Unavailable(found);
                entryId = found.Value!.Id;
            }
            var outcome = await RemoveEntryAsync(instanceId, instance.Kind, entryId.Value, cancellationToken).ConfigureAwait(false);
            if (outcome.Failure is { } failure)
                return failure;
            removed |= outcome.Removed;
        }
        return removed ? new CleanupStepResult(CleanupStep.EntryRemoved, []) : CleanupStepResult.Done;
    }

    private async Task<(bool Removed, CleanupStepResult? Failure)> RemoveEntryAsync(Guid instanceId, ArrKind kind, int entryId, CancellationToken cancellationToken)
    {
        var entryKind = kind == ArrKind.Radarr ? ArrEntryKind.Movie : ArrEntryKind.Series;
        var exists = await arr.GetMonitoredAsync(instanceId, [new ArrEntryRef(entryKind, entryId)], cancellationToken).ConfigureAwait(false);
        if (ArrUnmonitor.IsEntryGone(exists) || (exists.IsOk && exists.Value!.All(s => s.Monitored is null)))
            return (false, null);
        if (!exists.IsOk)
            return (false, Unavailable(exists));
        var files = kind == ArrKind.Radarr
            ? await arr.GetMovieFilesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false)
            : await arr.GetEpisodeFilesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false);
        if (ArrUnmonitor.IsEntryGone(files))
            return (false, null);
        if (!files.IsOk)
            return (false, Unavailable(files));
        if (files.Value!.Count > 0)
            return (false, null);
        var result = kind == ArrKind.Radarr
            ? await arr.RemoveMovieAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false)
            : await arr.RemoveSeriesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false);
        return result.IsOk || ArrUnmonitor.IsEntryGone(result) ? (true, null) : (false, Unavailable(result));
    }

    /// <summary>Entry of a file recorded without <c>arrEntryId</c> (before D145): by the item's external ids in that instance only.</summary>
    private async Task<ArrCallResult<ArrEntry>> FindEntryAsync(CleanupExecution execution, Guid instanceId, CancellationToken cancellationToken)
    {
        var subject = await SubjectAsync(execution, cancellationToken).ConfigureAwait(false);
        if (subject.Failure is not null || subject.ExternalIds.Count == 0)
            return ArrCallResult<ArrEntry>.Fail(ArrCallStatus.NotFound, ArrCallCodes.EntryNotFound);
        return await arr.FindAsync(instanceId, subject.ExternalIds, cancellationToken).ConfigureAwait(false);
    }

    private static CleanupStepResult Failed(CleanupPlan plan) => CleanupStepResult.Fail(plan.FailedCode!, plan.Message ?? plan.FailedCode!);

    private static CleanupStepResult Unavailable<T>(ArrCallResult<T> result) =>
        result.Code == CleanupErrors.ArrMismatch
            ? CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "The *arr IDs of the duty are unusable.")
            : CleanupStepResult.Fail(CleanupErrors.ArrUnavailable, $"The *arr instance failed with {result.Status} ({result.Code}).");

    private static CleanupDeletedFile Deleted(CleanupPlannedFile file) =>
        new(file.MediaFileId, file.Path, file.Size, file.ArrFileId, file.InstanceId, file.ArrEntryId);

    /// <summary>
    /// Abgleich (Punkt 1) of one deletion target: Jede *arr-Datei des Scopes in dieser Instanz muss genau einer noch nicht
    /// gelöschten <c>MediaFile</c> entsprechen, die diese Instanz besitzt (Pfad über das Mapping der Instanz, unter einem
    /// Bibliotheksordner, und <c>size</c>). Bei Scope <c>MediaVersion</c> zählen nur die *arr-Dateien mit einem Pfad der Version.
    /// Eine eigene <c>MediaFile</c>, die *arr nicht kennt, ist eine Abweichung, solange sie auf der Platte liegt; fehlt sie dort,
    /// gilt sie ab <c>FilesDeleting</c> als von uns gelöscht (<c>ArrFileId</c> leer, R-H3), davor wird sie übergangen.
    /// Bytes = <c>size</c> aus *arr (Punkt 5).
    /// </summary>
    private async Task<CleanupPlan> VerifyAsync(CleanupExecution execution, DeletionTarget target, CancellationToken cancellationToken)
    {
        var deletedPaths = execution.FilesDeleted.Select(f => ArrPaths.NormalizeLocal(f.Path)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var byPath = new Dictionary<string, LocalFile>(StringComparer.Ordinal);
        foreach (var file in target.Files)
        {
            if (ArrPaths.NormalizeLocal(file.Path) is { } normalized)
                byPath[normalized] = file;
        }

        var planned = new List<CleanupPlannedFile>();
        var matched = new HashSet<Guid>();
        var versionOnly = execution.Scope == CleanupScope.MediaVersion;
        foreach (var file in target.ArrFiles)
        {
            if (file.LocalPath is null)
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr file {file.Id} ({file.Path}) has no path mapping to this server.");
            var local = await guard.ResolveAsync(execution.LibraryId, file.LocalPath, cancellationToken).ConfigureAwait(false);
            if (local is null)
            {
                if (versionOnly)
                    continue;
                return CleanupPlan.Fail(CleanupErrors.PathOutside, $"*arr file {file.Id} maps to {file.LocalPath}, outside the library folders.");
            }
            if (deletedPaths.Contains(local))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr still reports {local}, which was already deleted.");
            if (!byPath.TryGetValue(local, out var media))
            {
                if (versionOnly)
                    continue;
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr file {local} is no file of this item.");
            }
            if (!matched.Add(media.Id))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr reports {local} more than once.");
            if (media.Size != file.Size)
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Size of {local} differs: *arr {file.Size}, server {media.Size}.");
            planned.Add(new CleanupPlannedFile(media.Id, local, file.Size, file.Id, target.InstanceId, target.EntryId));
        }

        var deleting = !CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleting);
        foreach (var media in target.Files.Where(m => !matched.Contains(m.Id)))
        {
            var local = await guard.ResolveAsync(execution.LibraryId, media.Path, cancellationToken).ConfigureAwait(false);
            if (local is null)
                return CleanupPlan.Fail(CleanupErrors.PathOutside, $"{media.Path} is outside the library folders.");
            if (File.Exists(local))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"{local} is on disk, but *arr does not know it.");
            if (deleting)
                planned.Add(new CleanupPlannedFile(media.Id, local, media.Size, null, target.InstanceId, target.EntryId));
        }
        return new CleanupPlan(planned, 0);
    }

    /// <summary>
    /// The deletion targets of the remaining local files (D145): one ownership snapshot per run and kind, which must be
    /// complete. A file on disk must resolve <c>Owned</c>; a file missing on disk that no instance owns is skipped before
    /// <c>FilesDeleting</c> and, from there on, attributed to the owner of its version (or the only owner) as deleted by us.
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

        var snapshot = await SnapshotAsync(execution, subject.Kind, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Complete)
        {
            var down = string.Join(", ", snapshot.Instances.Where(i => i.State != ArrInstanceState.Ok).Select(i => $"{i.Name} ({i.State})"));
            return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"Not every {subject.Kind} instance answered: {down}."));
        }
        var results = await snapshot.ResolveAsync([.. remaining.Select(f => new ArrOwnershipQuery(f.Path, subject.ExternalIds))], cancellationToken)
            .ConfigureAwait(false);

        var deleting = !CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleting);
        var owned = new Dictionary<Guid, (Guid Instance, int Entry)>();
        var orphans = new List<LocalFile>();
        var unclear = new List<(string Path, ArrOwnershipStatus Status)>();
        for (var i = 0; i < remaining.Count; i++)
        {
            var file = remaining[i];
            if (results[i] is { Status: ArrOwnershipStatus.Owned, InstanceId: { } instance, EntryId: { } entry })
            {
                owned[file.Id] = (instance, entry);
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
            return new Owners(subject, [], unclear.Any(u => u.Status == ArrOwnershipStatus.Unknown)
                ? CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"The *arr owner of some files cannot be told now: {detail}.")
                : CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"No single *arr instance owns: {detail}."));
        }

        var versionOf = subject.Files.ToDictionary(f => f.Id, f => f.VersionId);
        var recorded = execution.FilesDeleted.Where(f => f is { InstanceId: not null, ArrEntryId: not null })
            .Select(f => (Version: versionOf.GetValueOrDefault(f.MediaFileId), Owner: (f.InstanceId!.Value, f.ArrEntryId!.Value))).ToList();
        foreach (var version in owned.GroupBy(o => versionOf[o.Key]))
        {
            if (version.Select(o => o.Value).Distinct().Count() > 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"The files of version {version.Key} belong to different *arr instances."));
        }
        foreach (var orphan in orphans)
        {
            var siblings = owned.Where(o => versionOf[o.Key] == orphan.VersionId).Select(o => o.Value)
                .Concat(recorded.Where(r => r.Version == orphan.VersionId).Select(r => r.Owner)).Distinct().ToList();
            if (siblings.Count == 0)
                siblings = [.. owned.Values.Concat(recorded.Select(r => r.Owner)).Distinct()];
            if (siblings.Count != 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"{orphan.Path} is gone, but no single *arr instance owned it."));
            owned[orphan.Id] = siblings[0];
        }

        var order = snapshot.Instances.Select((instance, index) => (instance.InstanceId, index)).ToDictionary(x => x.InstanceId, x => x.index);
        var targets = new List<DeletionTarget>();
        foreach (var instance in owned.GroupBy(o => o.Value.Instance).OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue)).ThenBy(g => g.Key))
        {
            var entries = instance.Select(o => o.Value.Entry).Distinct().ToList();
            if (entries.Count > 1)
                return new Owners(subject, [], CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"Files of this item belong to several entries of *arr instance {instance.Key}."));
            var ids = instance.Select(o => o.Key).ToHashSet();
            targets.Add(new DeletionTarget(instance.Key, entries[0], [.. remaining.Where(f => ids.Contains(f.Id))]));
        }
        return new Owners(subject, targets);
    }

    private Task<IArrOwnershipSnapshot> SnapshotAsync(CleanupExecution execution, ArrKind kind, CancellationToken cancellationToken) =>
        execution.Cache is { } cache
            ? cache.GetOrAddAsync("arr-ownership:" + kind, () => ownership.LoadAsync(ArrKinds.ContentOf(kind), cancellationToken))
            : ownership.LoadAsync(ArrKinds.ContentOf(kind), cancellationToken);

    /// <summary>
    /// The *arr files of the scope and the unmonitor ids for one deletion target, read from its instance only: Radarr
    /// <c>moviefile?movieId=</c>, Sonarr <c>episodefile?seriesId=</c> plus <c>episode?seriesId=</c> below series level.
    /// </summary>
    private async Task<DeletionTarget> LoadAsync(Subject subject, DeletionTarget target, CancellationToken cancellationToken)
    {
        IReadOnlyList<ArrFile> files;
        IReadOnlyList<ArrEpisodeInfo> episodes = [];
        if (subject.Kind == ArrKind.Radarr)
        {
            var movieFiles = await arr.GetMovieFilesAsync(target.InstanceId, target.EntryId, cancellationToken).ConfigureAwait(false);
            if (!movieFiles.IsOk)
                return target.Failed(movieFiles);
            files = movieFiles.Value!;
        }
        else
        {
            var episodeFiles = await arr.GetEpisodeFilesAsync(target.InstanceId, target.EntryId, cancellationToken).ConfigureAwait(false);
            if (!episodeFiles.IsOk)
                return target.Failed(episodeFiles);
            files = episodeFiles.Value!;
            if (subject.Unmonitor != ArrUnmonitorKind.Series)
            {
                var list = await arr.GetEpisodesAsync(target.InstanceId, target.EntryId, cancellationToken).ConfigureAwait(false);
                if (!list.IsOk)
                    return target.Failed(list);
                episodes = list.Value!;
            }
        }

        var entry = target.EntryId;
        ArrUnmonitorIds ids;
        switch (subject.Unmonitor)
        {
            case ArrUnmonitorKind.Movie:
                ids = new ArrUnmonitorIds(MovieId: entry);
                break;
            case ArrUnmonitorKind.Series:
                ids = new ArrUnmonitorIds(SeriesId: entry);
                break;
            case ArrUnmonitorKind.Season:
                files = [.. files.Where(f => f.SeasonNumber == subject.SeasonNumber)];
                ids = new ArrUnmonitorIds(SeriesId: entry, SeasonNumber: subject.SeasonNumber,
                    EpisodeIds: [.. episodes.Where(e => e.SeasonNumber == subject.SeasonNumber).Select(e => e.Id).Order()]);
                break;
            default:
                var own = episodes.Where(e => e.SeasonNumber == subject.SeasonNumber && e.EpisodeNumber == subject.EpisodeNumber).ToList();
                if (own.Count == 0)
                    return target with { Failure = CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr series {entry} has no episode S{subject.SeasonNumber}E{subject.EpisodeNumber}.") };
                var fileIds = own.Select(e => e.EpisodeFileId).OfType<int>().ToHashSet();
                files = [.. files.Where(f => fileIds.Contains(f.Id))];
                // Mehrfach-Episoden: dieselbe Datei gehört allen ihren Episoden, alle werden unmonitored.
                ids = new ArrUnmonitorIds(SeriesId: entry,
                    EpisodeIds: [.. episodes.Where(e => own.Contains(e) || (e.EpisodeFileId is { } f && fileIds.Contains(f))).Select(e => e.Id).Order()]);
                break;
        }
        return target with { ArrFiles = files, Ids = ids, Unmonitor = subject.Unmonitor };
    }

    /// <summary>The candidate in *arr terms: kind, unmonitor level, season/episode number, external ids of the top item, its files.</summary>
    private async Task<Subject> SubjectAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await ItemAsync(db, execution.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return Subject.Fail(CleanupErrors.ArrMismatch, $"Item {execution.ItemId} does not exist.");
        var unmonitorOf = UnmonitorKindOf(item.Kind);
        var kind = execution.Scope == CleanupScope.MediaVersion
            ? unmonitorOf is ArrUnmonitorKind.Movie or ArrUnmonitorKind.Episode ? unmonitorOf : null
            : kinds.ScopeOf(item.Kind) == execution.Scope ? unmonitorOf : null;
        if (kind is not { } unmonitor)
            return Subject.Fail(CleanupErrors.ArrMismatch, $"Scope {execution.Scope} does not fit a {item.Kind}.");

        // Film bzw. Serie mit den externen IDs; Staffel und Episode über die Eltern.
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
        return new Subject(unmonitor == ArrUnmonitorKind.Movie ? ArrKind.Radarr : ArrKind.Sonarr, unmonitor, season, episode, externalIds, files);
    }

    /// <summary>
    /// The *arr level of a kind from content kind and role (D165): a <c>Standalone</c> movie and a <c>Series</c> series by
    /// content kind, season and episode by role; <c>null</c> = nothing *arr manages.
    /// </summary>
    private ArrUnmonitorKind? UnmonitorKindOf(ItemKind kind) => kinds.Describe(kind) switch
    {
        { Role: ItemKindRole.Standalone, ContentKind: ContentKind.Movie } => ArrUnmonitorKind.Movie,
        { Role: ItemKindRole.Series, ContentKind: ContentKind.Series } => ArrUnmonitorKind.Series,
        { Role: ItemKindRole.SeriesGroup } => ArrUnmonitorKind.Season,
        { Role: ItemKindRole.SeriesEntry } => ArrUnmonitorKind.Episode,
        _ => null,
    };

    private static Task<ItemRow?> ItemAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new ItemRow(i.Id, i.Kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Dateien des Kandidaten: die Version bzw. alle Versionen des Items und seiner Nachkommen (Serie → Staffel → Episode).</summary>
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

    private sealed record ItemRow(Guid Id, ItemKind Kind, Guid? ParentId, int? IndexNumber, int? ParentIndexNumber);

    private sealed record LocalFile(Guid Id, Guid VersionId, string Path, long Size);

    /// <summary>The candidate in *arr terms; <see cref="Failure"/> = it cannot be deleted through *arr.</summary>
    private sealed record Subject(
        ArrKind Kind, ArrUnmonitorKind Unmonitor, int? SeasonNumber, int? EpisodeNumber, IReadOnlyDictionary<string, string> ExternalIds,
        IReadOnlyList<LocalFile> Files, CleanupPlan? Failure = null)
    {
        public static Subject Fail(string code, string message) =>
            new(ArrKind.Radarr, ArrUnmonitorKind.Movie, null, null, new Dictionary<string, string>(), [], CleanupPlan.Fail(code, message));
    }

    private sealed record Owners(Subject Subject, IReadOnlyList<DeletionTarget> Targets, CleanupPlan? Failure = null);

    /// <summary>
    /// One deletion target: an instance, its owning entry and the remaining local files it owns; after
    /// <see cref="LoadAsync"/> also its *arr files of the scope and the unmonitor ids. <see cref="Failure"/> = plan error.
    /// </summary>
    private sealed record DeletionTarget(Guid InstanceId, int EntryId, IReadOnlyList<LocalFile> Files)
    {
        public IReadOnlyList<ArrFile> ArrFiles { get; init; } = [];

        public ArrUnmonitorKind Unmonitor { get; init; }

        public ArrUnmonitorIds? Ids { get; init; }

        public CleanupPlan? Failure { get; init; }

        /// <summary>Unbekannter Eintrag → <c>cleanup.arr_mismatch</c>, sonst nicht erreichbar (<c>cleanup.arr_unavailable</c>).</summary>
        public DeletionTarget Failed<T>(ArrCallResult<T> result) => this with
        {
            Failure = ArrUnmonitor.IsEntryGone(result)
                ? CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"*arr instance {InstanceId} does not know entry {EntryId} any more.")
                : CleanupPlan.Fail(CleanupErrors.ArrUnavailable, $"The *arr instance failed with {result.Status} ({result.Code})."),
        };

        public ExternalPendingAction Duty() => new() { ServiceId = InstanceId, ActionKind = ArrActionKinds.Of(Unmonitor), Payload = Ids!.Write() };
    }
}
