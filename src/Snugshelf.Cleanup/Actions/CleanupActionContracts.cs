using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Cleanup.Actions;

/// <summary>Was <see cref="ICleanupAction.CheckArmAsync"/> sieht: die Regel, ihre Bibliotheken und deren Ordner.</summary>
public sealed record CleanupArmContext(CleanupRule Rule, CleanupConditionNode Conditions, IReadOnlyList<Library> Libraries, IReadOnlyList<LibraryFolder> Folders);

/// <summary>
/// Ein Kandidat in der Ausführung, wie ihn eine Aktion sieht. <see cref="Cache"/> is the state the candidates of one run
/// share (one *arr ownership snapshot per kind, D145); <c>null</c> outside a run, then every call loads its own.
/// </summary>
public sealed record CleanupExecution(
    Guid CandidateId,
    Guid ItemId,
    Guid? MediaVersionId,
    Guid LibraryId,
    CleanupScope Scope,
    CleanupStep Step,
    IReadOnlyList<CleanupDeletedFile> FilesDeleted,
    CleanupRunCache? Cache = null);

/// <summary>
/// Values one cleanup run shares across its candidates, created per run by the runner. Not thread-safe: a run executes
/// one candidate at a time.
/// </summary>
public sealed class CleanupRunCache
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public async Task<T> GetOrAddAsync<T>(string key, Func<Task<T>> create)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(create);
        if (_values.TryGetValue(key, out var known))
            return (T)known;
        var created = await create().ConfigureAwait(false);
        _values[key] = created;
        return created;
    }
}

/// <summary>
/// Eine Datei, die gelöscht oder verschoben werden soll (bei einer Löschung über einen Media-Manager mit dessen Datei-Schlüssel
/// und Größe, dazu der besitzende Service und sein Eintrag, D145; the keys are the manager's opaque strings).
/// </summary>
public sealed record CleanupPlannedFile(Guid MediaFileId, string Path, long Size, string? FileKey = null, Guid? ServiceId = null, string? EntryKey = null);

/// <summary>
/// Plan vor dem ersten Löschen: Dateien und Bytes für <c>MaxBytesPerRun</c> (bei *arr deren <c>size</c>, D20 Punkt 5).
/// <see cref="FailedCode"/> (Review N-7): Der Kandidat lässt sich nicht ausführen (z. B. <c>cleanup.arr_mismatch</c>),
/// der Lauf bricht ihn vor den Limits ab, statt einen leeren Plan zu zählen.
/// </summary>
public sealed record CleanupPlan(IReadOnlyList<CleanupPlannedFile> Files, long Bytes, string? FailedCode = null, string? Message = null)
{
    public static CleanupPlan Fail(string code, string message) => new([], 0, code, message);
}

/// <summary>
/// Ergebnis eines Schritts. <see cref="NextStep"/> <c>Done</c> = fertig. <see cref="FailedCode"/> = Abbruch mit <c>Failed</c>.
/// <see cref="Deleted"/>: in diesem Schritt gelöschte oder verschobene Dateien. Alles hier schreibt die Schritt-Schleife
/// (<c>Runs/CleanupStepLoop</c>) in derselben Transaktion wie den Schritt (Review B-2), eine Aktion speichert nichts selbst.
/// </summary>
public sealed record CleanupStepResult(CleanupStep NextStep, IReadOnlyList<CleanupDeletedFile> Deleted, string? FailedCode = null, string? Message = null)
{
    /// <summary>
    /// Unmonitor duties of a <c>DeleteViaArr</c> deletion, one per instance (<c>ServiceId</c>, <c>ActionKind</c>, <c>Payload</c>),
    /// reported with the deleted files of that instance (D145). The loop hands them to <c>ICleanupFileRemovals.RecordAsync</c>,
    /// which adds one only when the candidate has none for that instance; it sets <c>CandidateId</c>, <c>LibraryId</c> and
    /// <c>CreatedAt</c> itself.
    /// </summary>
    public IReadOnlyList<ExternalPendingAction> Unmonitor { get; init; } = [];

    /// <summary>
    /// Instances whose unmonitor this step finished: the loop deletes exactly their <c>ExternalPendingAction</c> rows of the
    /// candidate in the same transaction and audits each <c>Unmonitored</c>. Also set on a failed step (one instance failed).
    /// </summary>
    public IReadOnlyList<Guid> UnmonitoredInstances { get; init; } = [];

    /// <summary>
    /// Papierkorb-Zeilen der in diesem Schritt verschobenen Dateien (<c>MoveToTrash</c>). Die Schleife fügt sie ein,
    /// <c>CandidateId</c> setzt sie, wenn leer. Ein Retry gleicht über die Datei am <c>TrashPath</c> der Zeile ab.
    /// </summary>
    public IReadOnlyList<TrashEntry> TrashEntries { get; init; } = [];

    public static CleanupStepResult Done { get; } = new(CleanupStep.Done, []);

    public static CleanupStepResult Fail(string code, string message) => new(CleanupStep.None, [], code, message);
}

/// <summary>
/// Eine Aktion der Lösch-Regeln (DELETION_RULES §Aktionen, Review Restplan M-8, H-3). Je <see cref="Action"/> eine
/// Umsetzung per DI, die zuletzt registrierte gewinnt (<see cref="CleanupActionRegistry"/>). Jeder Schritt ist idempotent,
/// der Lauf speichert <c>Step</c> nach jedem (Zustandsautomat). Aktionen schreiben nie <c>MediaFile</c>, <c>MediaVersion</c>
/// oder <c>Item</c> (D106 (6)), Pfade prüfen sie über <see cref="ILibraryPathGuard"/>.
/// </summary>
public interface ICleanupAction
{
    CleanupAction Action { get; }

    /// <summary>Darf eine Regel mit dieser Aktion scharf werden? Fehlercode (z. B. <c>cleanup.rule.read_only_mount</c>) oder <c>null</c>.</summary>
    Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken);

    /// <summary>Dateien und Bytes ermitteln, ohne zu löschen (bei <c>DeleteViaArr</c> samt Abgleich).</summary>
    Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken);

    /// <summary>
    /// Locks, die die Schritt-Schleife über Schritt und Commit hält (Re-Review R-H5), z. B. <c>JobLockKeys.Trash</c> bei
    /// <c>MoveToTrash</c>, damit <c>trash-purge</c> nie eine Datei ohne Zeile sieht. Nur Schlüssel mit höherem Rang als
    /// <c>cleanup-run</c> (D60), Standard keine.
    /// </summary>
    IReadOnlyList<string> StepLockKeys => [];

    /// <summary>
    /// Führt den Schritt ab <see cref="CleanupExecution.Step"/> aus. Nach dem ersten Seiteneffekt nicht mehr auf den Token
    /// reagieren, sondern das Teil-Ergebnis zurückgeben (<c>Deleted</c> bis hier, ggf. <c>FailedCode</c>, Re-Review R-B1).
    /// </summary>
    Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken);
}

/// <summary>
/// Offene Unmonitor-Pflichten (<c>ExternalPendingAction</c>, D105 (2), D106 (3), Review B-1) abarbeiten. Jeder Lauf ruft das
/// zuerst, <c>UnmonitorOnly</c> nur das. Der zuletzt registrierte gewinnt: Welle 0 <see cref="NoCleanupUnmonitors"/>, die
/// echte Umsetzung (<c>Attempts</c>, <c>LastError</c>, ab 3 Fehlversuchen <c>cleanup.unmonitor_pending</c>, Audit
/// <c>Unmonitored</c>) bringt <c>m4-arr-delete</c>. Arbeitet mit eigenem Kontext und unter dem Lauf-Lock des Aufrufers.
/// </summary>
public interface ICleanupUnmonitors
{
    Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken cancellationToken);
}

/// <summary>Ergebnis von <see cref="ICleanupUnmonitors.ProcessPendingAsync"/>: erledigt, in diesem Durchgang gescheitert, danach noch offen.</summary>
public sealed record CleanupUnmonitorOutcome(int Done, int Failed, int Remaining);

/// <summary>Platzhalter (Welle 0b) bis <c>m4-arr-delete</c>: erledigt nichts, meldet die Zahl der offenen Pflichten.</summary>
public sealed class NoCleanupUnmonitors(IDbContextFactory<SnugshelfDbContext> contexts) : ICleanupUnmonitors
{
    public async Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var open = await db.ExternalPendingActions.CountAsync(cancellationToken).ConfigureAwait(false);
        return new CleanupUnmonitorOutcome(0, 0, open);
    }
}

/// <summary>Je Aktion die zuletzt registrierte Umsetzung.</summary>
public sealed class CleanupActionRegistry(IEnumerable<ICleanupAction> actions)
{
    private readonly IReadOnlyDictionary<CleanupAction, ICleanupAction> _byAction =
        actions.GroupBy(a => a.Action).ToDictionary(g => g.Key, g => g.Last());

    public ICleanupAction For(CleanupAction action) =>
        _byAction.TryGetValue(action, out var found) ? found : new UnavailableCleanupAction(action);
}

/// <summary><c>NotifyOnly</c>: nichts löschen, nur Kandidat und Hinweis. Scharf schaltbar ohne Bedingungen an die Ordner.</summary>
public sealed class NotifyOnlyCleanupAction : ICleanupAction
{
    public CleanupAction Action => CleanupAction.NotifyOnly;

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => Task.FromResult(new CleanupPlan([], 0));

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken) =>
        Task.FromResult(CleanupStepResult.Done);
}

/// <summary>Platzhalter (Welle 0) für Aktionen ohne Umsetzung: scharf nicht schaltbar, Ausführung scheitert mit <c>cleanup.action_unavailable</c>.</summary>
public sealed class UnavailableCleanupAction(CleanupAction action) : ICleanupAction
{
    public CleanupAction Action => action;

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(CleanupErrors.ActionUnavailable);

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) =>
        Task.FromResult(CleanupPlan.Fail(CleanupErrors.ActionUnavailable, $"The action {action} is not available in this version."));

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken) =>
        Task.FromResult(CleanupStepResult.Fail(CleanupErrors.ActionUnavailable, $"The action {action} is not available in this version."));
}
