using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Import.Registries;

namespace Snugshelf.Import.Runs;

/// <summary>Ergebnis eines Aufrufs der Lauf-API: Wert oder Status mit Fehlercode (Abbildung auf HTTP im Endpunkt).</summary>
public sealed record ImportRunResult<T>(T? Value, int Status = 200, string? Code = null, string? Message = null, ProblemText? Text = null,
    IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ImportRunResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static ImportRunResult<T> Fail(int status, string code, string message, ProblemText text) => new(default, status, code, message, text);
}

/// <summary>Wie <c>POST /libraries/{id}/history-baseline</c> ausging.</summary>
public enum LibraryBaselineOutcome
{
    Set,
    NotFound,
    Deleting,
    InFuture,
}

/// <summary>
/// Fachlogik der Endpunkte <c>/import/runs</c> und <c>/libraries/{id}/history-baseline</c> (ARCHITECTURE §7 „Import“, D19,
/// D94, D95, Re-Review R-M5, R-M7, R-N11). Nur Admins (Policy im Endpunkt).
/// </summary>
public sealed class ImportRunService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobScheduler scheduler,
    IImportSources sources,
    IImportSourceSnapshots snapshots,
    TimeProvider time)
{
    /// <summary>Weg in <c>Detail.via</c> des Audits.</summary>
    public const string BaselineViaConfirm = "confirm";
    public const string BaselineViaLibrary = "library";

    /// <summary>
    /// <c>POST /import/runs</c>: 404 unbekannte Quelle, 409 archiviert, 409 <c>import.source_type_unavailable</c> while the
    /// source's type is not available (ADDONS.md 9.2), 409 <c>import.run_active</c>, wenn ein <c>import-run</c>
    /// derselben Quelle wartet oder läuft (Prüfung über die Job-Tabelle; ein Restfenster zweier gleichzeitiger Aufrufe
    /// serialisiert der Lock der Quelle).
    /// </summary>
    public async Task<ImportRunResult<Guid?>> StartAsync(ImportRunCreate request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.AsNoTracking().Where(s => s.Id == request.ImportSourceId)
            .Select(s => new { s.ArchivedAt, s.Type }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (source is null)
            return ImportRunResult<Guid?>.Fail(404, ImportErrors.SourceNotFound, "The import source does not exist.");
        if (source.ArchivedAt is not null)
            return ImportRunResult<Guid?>.Fail(409, ImportErrors.SourceArchived, "The import source is archived.");
        if (!sources.TryGet(source.Type, await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false), out _))
            return ImportRunResult<Guid?>.Fail(409, ImportErrors.SourceTypeUnavailable,
                $"The import source type '{source.Type}' is not available: its addon is disabled or missing.",
                ProblemText.Of("problems.import.source_type_unavailable.admin"));
        if (await IsRunActiveAsync(db, request.ImportSourceId, cancellationToken).ConfigureAwait(false))
            return ImportRunResult<Guid?>.Fail(409, ImportErrors.RunActive, "A run of this import source is waiting or running.");
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, JobTargetTypes.ImportSource, request.ImportSourceId,
            new ImportRunJobParameters(request.DryRun, ImportRunTrigger.Manual, request.Watchlist)), cancellationToken).ConfigureAwait(false);
        return new ImportRunResult<Guid?>(job.JobId);
    }

    /// <summary>Wartet oder läuft ein <c>import-run</c> der Quelle? (Endpunkt und Zeitplan.)</summary>
    public static Task<bool> IsRunActiveAsync(SnugshelfDbContext db, Guid sourceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Jobs.AnyAsync(j => j.Kind == JobKinds.ImportRun && j.TargetId == sourceId
            && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken);
    }

    /// <summary><c>GET /import/runs</c>: neueste zuerst, ohne Bericht (den liefert nur <see cref="GetAsync"/>, R-M7).</summary>
    public async Task<IReadOnlyList<ImportRunView>> ListAsync(Guid? sourceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.ImportRuns.AsNoTracking();
        if (sourceId is { } id)
            query = query.Where(r => r.ImportSourceId == id);
        var runs = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => new ImportRun
            {
                Id = r.Id, ImportSourceId = r.ImportSourceId, JobId = r.JobId, Trigger = r.Trigger, DryRun = r.DryRun, Status = r.Status,
                StartedAt = r.StartedAt, FinishedAt = r.FinishedAt,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. runs.Select(r => ImportRunReports.View(r, withReport: false))];
    }

    public async Task<ImportRun?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ImportRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /import/runs/{id}/confirm-baseline</c> (D95): nur am jüngsten ausgeführten Lauf der Quelle, der
    /// <c>Succeeded</c> ist und nur noch auf die Bestätigung wartet (<c>HistoryOnly</c>, kein <c>Unavailable</c>), sonst 409
    /// <c>import.baseline_not_eligible</c>. Unbekannt → 404 <c>import.run_not_found</c>. Haben alle Bibliotheken der Quelle
    /// schon eine Baseline, antwortet er mit dem Stand (idempotent, R-N11).
    /// </summary>
    public async Task<ImportRunResult<IReadOnlyList<HistoryBaselineView>>> ConfirmBaselineAsync(Guid runId, Guid actorId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var run = await db.ImportRuns.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
            return ImportRunResult<IReadOnlyList<HistoryBaselineView>>.Fail(404, ImportErrors.RunNotFound, "The import run does not exist.");
        var libraryIds = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == run.ImportSourceId)
            .Select(l => l.LibraryId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var current = await BaselinesAsync(db, libraryIds, cancellationToken).ConfigureAwait(false);
        if (libraryIds.Count > 0 && current.Count == libraryIds.Count)
            return new ImportRunResult<IReadOnlyList<HistoryBaselineView>>(current);

        var executed = await db.ImportRuns.AsNoTracking().Where(r => r.ImportSourceId == run.ImportSourceId && !r.DryRun)
            .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var report = ImportRunReports.Read(run.Report);
        if (run.DryRun || executed != run.Id || run.Status != ImportRunStatus.Succeeded || report is null
            || !report.BaselineNeedsConfirmation || report.AccountsUnavailable.Count > 0)
        {
            return ImportRunResult<IReadOnlyList<HistoryBaselineView>>.Fail(409, ImportErrors.BaselineNotEligible,
                "Only the newest executed run of the source that waits for a confirmation can set the baseline.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        run.Report = ImportRunReports.Write(report with { BaselineSet = true, BaselineNeedsConfirmation = false });
        await HistoryBaselines.SetAsync(db, libraryIds, time.GetUtcNow(), actorId, BaselineViaConfirm, run.Id, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ImportRunResult<IReadOnlyList<HistoryBaselineView>>(await BaselinesAsync(db, libraryIds, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /libraries/{id}/history-baseline</c> (D19, Review Restplan M-7): „es gibt keine Vor-Historie“, ohne Zeitpunkt
    /// jetzt, nie später als jetzt. Ersetzt einen vorhandenen Wert. Audit <c>HistoryBaselineSet</c>.
    /// </summary>
    public async Task<(LibraryBaselineOutcome Outcome, HistoryBaselineView? View)> SetLibraryBaselineAsync(
        Guid libraryId, DateTimeOffset? at, Guid actorId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var value = Snugshelf.Core.Import.ImportedSourceState.Seconds(at ?? now)!.Value;
        if (value > now)
            return (LibraryBaselineOutcome.InFuture, null);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId).Select(l => new { l.DeletingAt })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (library is null)
            return (LibraryBaselineOutcome.NotFound, null);
        if (library.DeletingAt is not null)
            return (LibraryBaselineOutcome.Deleting, null);
        await HistoryBaselines.SetAsync(db, [libraryId], value, actorId, BaselineViaLibrary, null, cancellationToken, overwrite: true).ConfigureAwait(false);
        return (LibraryBaselineOutcome.Set, new HistoryBaselineView(libraryId, value));
    }

    private static async Task<IReadOnlyList<HistoryBaselineView>> BaselinesAsync(SnugshelfDbContext db, List<Guid> libraryIds, CancellationToken cancellationToken)
    {
        var rows = await db.Libraries.AsNoTracking().Where(l => libraryIds.Contains(l.Id) && l.HistoryBaselineAt != null)
            .Select(l => new { l.Id, l.HistoryBaselineAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Id).Select(r => new HistoryBaselineView(r.Id, r.HistoryBaselineAt!.Value))];
    }
}
