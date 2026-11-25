using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.DeleteViaArr;

/// <summary>
/// <c>DeleteViaArr</c> als fortsetzbarer Zustandsautomat (DELETION_RULES „Zusätzlich für <c>DeleteViaArr</c>“ 1 bis 5, D12, D20,
/// D106 (3)). Gelöscht wird nur über die eine *arr-Instanz der Bibliothek und nur auf Dateiebene, nie mit Rückfall auf direktes Löschen.
/// <para>
/// Schritte (je einer eine Transaktion der Schritt-Schleife): <c>None</c> → <c>Verified</c> (der Abgleich lief in
/// <see cref="PrepareAsync"/>) → <c>FilesDeleting</c> (gespeichert, bevor die erste Datei gelöscht wird; Re-Review R-H3) → je Schritt
/// eine Datei per <c>DELETE …file/{id}</c>, vorher frisch abgeglichen → <c>FilesDeleted</c> → Unmonitor aus der gespeicherten Pflicht →
/// <c>Unmonitored</c> → optional Eintrag entfernen (<c>RemoveEntryAfterDelete</c>, nur Film/Serie, nur ohne *arr-Dateien) →
/// <c>EntryRemoved</c> → <c>Done</c>.
/// </para>
/// <para>
/// Jeder Schritt mit gelöschten Dateien meldet die Unmonitor-Pflicht für den ganzen Scope (R-M4), die Schleife legt höchstens eine an.
/// Nach dem <c>DELETE</c> reagiert der Schritt nicht mehr auf den Token (R-B1). Ab <c>FilesDeleting</c> gilt eine <c>MediaFile</c>, die
/// *arr nicht mehr meldet und die am Pfad fehlt, als von uns gelöscht (R-H3). Liest <c>Item</c> direkt (Zeile in <c>ItemVisibilityTests</c>).
/// </para>
/// </summary>
public sealed class DeleteViaArrAction(IDbContextFactory<SnugshelfDbContext> contexts, IArrClient arr, ILibraryPathGuard guard) : ICleanupAction
{
    public CleanupAction Action => CleanupAction.DeleteViaArr;

    /// <summary>Jede Bibliothek der Regel braucht eine *arr-Instanz; read-only-Mounts sind erlaubt (*arr löscht).</summary>
    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(context.Libraries.Any(l => l.ArrInstanceId is null) ? CleanupErrors.RuleArrMissing : null);
    }

    public async Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        // Nach dem Löschen gibt es nichts mehr abzugleichen; ein neu geladener Download darf den Unmonitor nicht blockieren.
        if (!CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleted))
            return new CleanupPlan([], 0);
        var target = await ResolveAsync(execution, cancellationToken).ConfigureAwait(false);
        return target.Failure ?? await VerifyAsync(execution, target, cancellationToken).ConfigureAwait(false);
    }

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(plan);
        return execution.Step switch
        {
            CleanupStep.None => Task.FromResult(new CleanupStepResult(CleanupStep.Verified, [])),
            CleanupStep.Verified => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [])),
            CleanupStep.FilesDeleting => DeleteNextAsync(execution, plan, cancellationToken),
            CleanupStep.FilesDeleted => UnmonitorAsync(execution, cancellationToken),
            CleanupStep.Unmonitored => RemoveEntryAsync(execution, cancellationToken),
            _ => Task.FromResult(CleanupStepResult.Done),
        };
    }

    /// <summary>Eine Datei löschen: frisch abgleichen, dann <c>DELETE</c>. 404 → noch einmal abgleichen, nie blind fortsetzen.</summary>
    private async Task<CleanupStepResult> DeleteNextAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = await ResolveAsync(execution, cancellationToken).ConfigureAwait(false);
            if (target.Failure is { } failure)
                return CleanupStepResult.Fail(failure.FailedCode!, failure.Message ?? failure.FailedCode!);
            var fresh = await VerifyAsync(execution, target, cancellationToken).ConfigureAwait(false);
            if (fresh.FailedCode is { } code)
                return CleanupStepResult.Fail(code, fresh.Message ?? code);

            var gone = fresh.Files.Where(f => f.ArrFileId is null).ToList();
            if (gone.Count > 0)
                return new CleanupStepResult(CleanupStep.FilesDeleting, [.. gone.Select(Deleted)]) { Unmonitor = target.Duty() };
            var open = fresh.Files.Where(f => f.ArrFileId is not null).ToList();
            if (open.Count == 0)
                return new CleanupStepResult(CleanupStep.FilesDeleted, []);
            var next = open[0];
            if (plan.Files.All(p => p.MediaFileId != next.MediaFileId))
                return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"*arr reports file {next.Path} that was not in the verified plan.");

            var id = next.ArrFileId!.Value;
            var result = target.Kind == ArrKind.Radarr
                ? await arr.DeleteMovieFileAsync(target.InstanceId, id, cancellationToken).ConfigureAwait(false)
                : await arr.DeleteEpisodeFileAsync(target.InstanceId, id, cancellationToken).ConfigureAwait(false);
            if (result.IsOk)
            {
                // Ab hier kein Abbruch mehr (R-B1): Datei und Pflicht gehen an die Schleife.
                var step = open.Count == 1 ? CleanupStep.FilesDeleted : CleanupStep.FilesDeleting;
                return new CleanupStepResult(step, [Deleted(next)]) { Unmonitor = target.Duty() };
            }
            if (!ArrUnmonitor.IsEntryGone(result))
                return Unavailable(result);
        }
        return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "*arr answered 404 for a verified file twice.");
    }

    /// <summary>Unmonitor aus der gespeicherten Pflicht (genau die zugesagten IDs). Hat der Prozessor sie schon erledigt, bleibt nichts zu tun.</summary>
    private async Task<CleanupStepResult> UnmonitorAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        ArrUnmonitorPending? duty;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            duty = await db.ArrUnmonitorPending.AsNoTracking().Where(a => a.CandidateId == execution.CandidateId).OrderBy(a => a.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
        if (duty is null)
            return new CleanupStepResult(CleanupStep.Unmonitored, []);
        var ids = ArrUnmonitorIds.Read(duty.ArrIds);
        if (ids is null)
            return CleanupStepResult.Fail(CleanupErrors.ArrMismatch, $"Unmonitor duty {duty.Id} has unreadable *arr IDs.");
        var result = await ArrUnmonitor.RunAsync(arr, duty.ArrInstanceId, duty.Kind, ids, cancellationToken).ConfigureAwait(false);
        return result.IsOk ? new CleanupStepResult(CleanupStep.Unmonitored, []) { UnmonitorDone = true } : Unavailable(result);
    }

    /// <summary>
    /// DELETION_RULES Punkt 4: nur mit <c>RemoveEntryAfterDelete</c>, Scope Film/Serie und erst, wenn *arr keine Datei des Eintrags
    /// mehr meldet (sonst bliebe sie ohne Eintrag liegen); immer <c>deleteFiles=false</c> samt Ausschlussliste.
    /// </summary>
    private async Task<CleanupStepResult> RemoveEntryAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        if (execution.Scope is not (CleanupScope.Movie or CleanupScope.Show) || execution.FilesDeleted.Count == 0)
            return CleanupStepResult.Done;
        var target = await ResolveEntryAsync(execution, cancellationToken).ConfigureAwait(false);
        if (target.Failure is not null)
            return target.EntryGone ? CleanupStepResult.Done : CleanupStepResult.Fail(target.Failure.FailedCode!, target.Failure.Message!);
        if (!target.RemoveEntry)
            return CleanupStepResult.Done;
        var files = target.Kind == ArrKind.Radarr
            ? await arr.GetMovieFilesAsync(target.InstanceId, target.Entry!.Id, cancellationToken).ConfigureAwait(false)
            : await arr.GetEpisodeFilesAsync(target.InstanceId, target.Entry!.Id, cancellationToken).ConfigureAwait(false);
        if (ArrUnmonitor.IsEntryGone(files))
            return CleanupStepResult.Done;
        if (!files.IsOk)
            return Unavailable(files);
        if (files.Value!.Count > 0)
            return CleanupStepResult.Done;
        var removed = target.Kind == ArrKind.Radarr
            ? await arr.RemoveMovieAsync(target.InstanceId, target.Entry.Id, cancellationToken).ConfigureAwait(false)
            : await arr.RemoveSeriesAsync(target.InstanceId, target.Entry.Id, cancellationToken).ConfigureAwait(false);
        return removed.IsOk || ArrUnmonitor.IsEntryGone(removed) ? new CleanupStepResult(CleanupStep.EntryRemoved, []) : Unavailable(removed);
    }

    private static CleanupStepResult Unavailable<T>(ArrCallResult<T> result) =>
        result.Code == CleanupErrors.ArrMismatch
            ? CleanupStepResult.Fail(CleanupErrors.ArrMismatch, "The *arr IDs of the duty are unusable.")
            : CleanupStepResult.Fail(CleanupErrors.ArrUnavailable, $"The *arr instance failed with {result.Status} ({result.Code}).");

    private static CleanupDeletedFile Deleted(CleanupPlannedFile file) => new(file.MediaFileId, file.Path, file.Size, file.ArrFileId);

    /// <summary>
    /// Abgleich (Punkt 1): Jede *arr-Datei des Ziels muss genau einer noch nicht gelöschten <c>MediaFile</c> des Kandidaten entsprechen
    /// (Pfad über das Mapping der Instanz, unter einem Bibliotheksordner, und <c>size</c>). Bei Scope <c>MediaVersion</c> zählen nur die
    /// *arr-Dateien mit einem Pfad der Version, jede Datei der Version muss aber *arr bekannt sein. Eine <c>MediaFile</c>, die *arr
    /// nicht kennt, ist eine Abweichung, solange sie auf der Platte liegt; fehlt sie dort, gilt sie ab <c>FilesDeleting</c> als von uns
    /// gelöscht (<c>ArrFileId</c> leer, R-H3), davor wird sie übergangen. Bytes = <c>size</c> aus *arr (Punkt 5).
    /// </summary>
    private async Task<CleanupPlan> VerifyAsync(CleanupExecution execution, Target target, CancellationToken cancellationToken)
    {
        var deletedIds = execution.FilesDeleted.Select(f => f.MediaFileId).ToHashSet();
        var deletedPaths = execution.FilesDeleted.Select(f => ArrPaths.NormalizeLocal(f.Path)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var remaining = target.Files.Where(f => !deletedIds.Contains(f.Id)).ToList();
        var byPath = new Dictionary<string, LocalFile>(StringComparer.Ordinal);
        foreach (var file in remaining)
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
            planned.Add(new CleanupPlannedFile(media.Id, local, file.Size, file.Id));
        }

        var deleting = !CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleting);
        foreach (var media in remaining.Where(m => !matched.Contains(m.Id)))
        {
            var local = await guard.ResolveAsync(execution.LibraryId, media.Path, cancellationToken).ConfigureAwait(false);
            if (local is null)
                return CleanupPlan.Fail(CleanupErrors.PathOutside, $"{media.Path} is outside the library folders.");
            if (File.Exists(local))
                return CleanupPlan.Fail(CleanupErrors.ArrMismatch, $"{local} is on disk, but *arr does not know it.");
            if (deleting)
                planned.Add(new CleanupPlannedFile(media.Id, local, media.Size));
        }

        if (planned.Count == 0 && execution.FilesDeleted.Count == 0)
            return CleanupPlan.Fail(CleanupErrors.ArrMismatch, "Neither *arr nor the disk has a file of this item to delete.");
        return new CleanupPlan(planned, planned.Where(p => p.ArrFileId is not null).Sum(p => p.Size));
    }

    /// <summary>Eintrag und Dateien des Ziels: Bibliothek → Instanz, Item → Serie/Film mit externen IDs → *arr-Eintrag → Dateien des Scopes.</summary>
    private async Task<Target> ResolveAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        var target = await ResolveEntryAsync(execution, cancellationToken).ConfigureAwait(false);
        if (target.Failure is not null)
            return target;
        var entry = target.Entry!;
        IReadOnlyList<ArrFile> files;
        IReadOnlyList<ArrEpisodeInfo> episodes = [];
        if (target.Kind == ArrKind.Radarr)
        {
            var movieFiles = await arr.GetMovieFilesAsync(target.InstanceId, entry.Id, cancellationToken).ConfigureAwait(false);
            if (!movieFiles.IsOk)
                return target.Failed(movieFiles);
            files = movieFiles.Value!;
        }
        else
        {
            var episodeFiles = await arr.GetEpisodeFilesAsync(target.InstanceId, entry.Id, cancellationToken).ConfigureAwait(false);
            if (!episodeFiles.IsOk)
                return target.Failed(episodeFiles);
            files = episodeFiles.Value!;
            if (target.Unmonitor != ArrUnmonitorKind.Series)
            {
                var list = await arr.GetEpisodesAsync(target.InstanceId, entry.Id, cancellationToken).ConfigureAwait(false);
                if (!list.IsOk)
                    return target.Failed(list);
                episodes = list.Value!;
            }
        }

        ArrUnmonitorIds ids;
        switch (target.Unmonitor)
        {
            case ArrUnmonitorKind.Movie:
                ids = new ArrUnmonitorIds(MovieId: entry.Id);
                break;
            case ArrUnmonitorKind.Series:
                ids = new ArrUnmonitorIds(SeriesId: entry.Id);
                break;
            case ArrUnmonitorKind.Season:
                files = [.. files.Where(f => f.SeasonNumber == target.SeasonNumber)];
                ids = new ArrUnmonitorIds(SeriesId: entry.Id, SeasonNumber: target.SeasonNumber,
                    EpisodeIds: [.. episodes.Where(e => e.SeasonNumber == target.SeasonNumber).Select(e => e.Id).Order()]);
                break;
            default:
                var own = episodes.Where(e => e.SeasonNumber == target.SeasonNumber && e.EpisodeNumber == target.EpisodeNumber).ToList();
                if (own.Count == 0)
                    return target.Fail(CleanupErrors.ArrMismatch, $"*arr series {entry.Id} has no episode S{target.SeasonNumber}E{target.EpisodeNumber}.");
                var fileIds = own.Select(e => e.EpisodeFileId).OfType<int>().ToHashSet();
                files = [.. files.Where(f => fileIds.Contains(f.Id))];
                // Mehrfach-Episoden: dieselbe Datei gehört allen ihren Episoden, alle werden unmonitored.
                ids = new ArrUnmonitorIds(SeriesId: entry.Id,
                    EpisodeIds: [.. episodes.Where(e => own.Contains(e) || (e.EpisodeFileId is { } f && fileIds.Contains(f))).Select(e => e.Id).Order()]);
                break;
        }
        return target with { ArrFiles = files, Ids = ids };
    }

    /// <summary>Instanz, Items und *arr-Eintrag (ohne Dateien); auch für das Entfernen des Eintrags.</summary>
    private async Task<Target> ResolveEntryAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        var empty = new Target(Guid.Empty, ArrKind.Radarr, false, ArrUnmonitorKind.Movie);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await (from l in db.Libraries.AsNoTracking()
                              join a in db.ArrInstances.AsNoTracking() on l.ArrInstanceId equals a.Id
                              where l.Id == execution.LibraryId
                              select new { a.Id, a.Kind, a.RemoveEntryAfterDelete })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return empty.Fail(CleanupErrors.ArrUnavailable, $"Library {execution.LibraryId} has no *arr instance.");

        var item = await ItemAsync(db, execution.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return empty.Fail(CleanupErrors.ArrMismatch, $"Item {execution.ItemId} does not exist.");
        var kind = execution.Scope == CleanupScope.MediaVersion ? item.Kind switch
        {
            ItemKind.Movie => ArrUnmonitorKind.Movie,
            ItemKind.Episode => ArrUnmonitorKind.Episode,
            _ => (ArrUnmonitorKind?)null,
        } : (execution.Scope, item.Kind) switch
        {
            (CleanupScope.Movie, ItemKind.Movie) => ArrUnmonitorKind.Movie,
            (CleanupScope.Show, ItemKind.Show) => ArrUnmonitorKind.Series,
            (CleanupScope.Season, ItemKind.Season) => ArrUnmonitorKind.Season,
            (CleanupScope.Episode, ItemKind.Episode) => ArrUnmonitorKind.Episode,
            _ => null,
        };
        var expected = kind == ArrUnmonitorKind.Movie ? ArrKind.Radarr : ArrKind.Sonarr;
        if (kind is not { } unmonitor || instance.Kind != expected)
            return empty.Fail(CleanupErrors.ArrMismatch, $"Scope {execution.Scope} of a {item.Kind} does not fit the {instance.Kind} instance.");

        // Film bzw. Serie mit den externen IDs; Staffel und Episode über die Eltern.
        int? season = null, episode = null;
        var owner = item;
        if (item.Kind == ItemKind.Season)
        {
            season = item.IndexNumber;
            owner = item.ParentId is { } p ? await ItemAsync(db, p, cancellationToken).ConfigureAwait(false) : null;
        }
        else if (item.Kind == ItemKind.Episode)
        {
            episode = item.IndexNumber;
            var parent = item.ParentId is { } p ? await ItemAsync(db, p, cancellationToken).ConfigureAwait(false) : null;
            season = parent?.IndexNumber ?? item.ParentIndexNumber;
            owner = parent?.ParentId is { } g ? await ItemAsync(db, g, cancellationToken).ConfigureAwait(false) : null;
        }
        if (owner is null || (item.Kind is ItemKind.Season or ItemKind.Episode && (season is null || (item.Kind == ItemKind.Episode && episode is null))))
            return empty.Fail(CleanupErrors.ArrMismatch, $"Item {item.Id} lacks its series, season or episode number.");

        var externalIds = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == owner.Id).ToDictionaryAsync(e => e.Provider, e => e.Value, cancellationToken)
            .ConfigureAwait(false);
        var target = new Target(instance.Id, instance.Kind, instance.RemoveEntryAfterDelete, unmonitor, season, episode)
        {
            Files = await FilesAsync(db, execution, item, cancellationToken).ConfigureAwait(false),
        };
        if (externalIds.Count == 0)
            return target.Fail(CleanupErrors.ArrMismatch, $"Item {owner.Id} has no external IDs to find it in *arr.");
        var found = await arr.FindAsync(instance.Id, externalIds, cancellationToken).ConfigureAwait(false);
        return found.IsOk ? target with { Entry = found.Value } : target.Failed(found);
    }

    private static Task<ItemRow?> ItemAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Items.AsNoTracking().Where(i => i.Id == id).Select(i => new ItemRow(i.Id, i.Kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Dateien des Kandidaten: die Version bzw. alle Versionen des Items und seiner Nachkommen (Serie → Staffel → Episode).</summary>
    private static async Task<IReadOnlyList<LocalFile>> FilesAsync(SnugshelfDbContext db, CleanupExecution execution, ItemRow item,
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
            if (item.Kind is ItemKind.Show or ItemKind.Season)
                items.AddRange((await ItemHierarchy.LoadAsync(db, [item.Id], cancellationToken).ConfigureAwait(false)).Descendants(item.Id));
            versions = await db.MediaVersions.AsNoTracking().Where(v => items.Contains(v.ItemId)).Select(v => v.Id).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        return await db.MediaFiles.AsNoTracking().Where(f => versions.Contains(f.MediaVersionId)).OrderBy(f => f.Path)
            .Select(f => new LocalFile(f.Id, f.Path, f.Size)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record ItemRow(Guid Id, ItemKind Kind, Guid? ParentId, int? IndexNumber, int? ParentIndexNumber);

    private sealed record LocalFile(Guid Id, string Path, long Size);

    /// <summary>Aufgelöstes Ziel; <see cref="Failure"/> = Plan-Fehler, <see cref="EntryGone"/> = *arr kennt den Eintrag nicht.</summary>
    private sealed record Target(Guid InstanceId, ArrKind Kind, bool RemoveEntry, ArrUnmonitorKind Unmonitor, int? SeasonNumber = null, int? EpisodeNumber = null)
    {
        public ArrEntry? Entry { get; init; }

        public IReadOnlyList<LocalFile> Files { get; init; } = [];

        public IReadOnlyList<ArrFile> ArrFiles { get; init; } = [];

        public ArrUnmonitorIds? Ids { get; init; }

        public CleanupPlan? Failure { get; init; }

        public bool EntryGone { get; init; }

        public Target Fail(string code, string message) => this with { Failure = CleanupPlan.Fail(code, message) };

        /// <summary>Unbekannter Eintrag → Fehl-Match (<c>cleanup.arr_mismatch</c>), sonst nicht erreichbar (<c>cleanup.arr_unavailable</c>).</summary>
        public Target Failed<T>(ArrCallResult<T> result) => ArrUnmonitor.IsEntryGone(result)
            ? Fail(CleanupErrors.ArrMismatch, "*arr does not know the entry for the external IDs of this item.") with { EntryGone = true }
            : Fail(CleanupErrors.ArrUnavailable, $"The *arr instance failed with {result.Status} ({result.Code}).");

        public ArrUnmonitorPending Duty() => new() { ArrInstanceId = InstanceId, Kind = Unmonitor, ArrIds = Ids!.Write() };
    }
}
