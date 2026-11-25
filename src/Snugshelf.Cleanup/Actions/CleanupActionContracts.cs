using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Actions;

/// <summary>Was <see cref="ICleanupAction.CheckArmAsync"/> sieht: die Regel, ihre Bibliotheken und deren Ordner.</summary>
public sealed record CleanupArmContext(CleanupRule Rule, CleanupConditionNode Conditions, IReadOnlyList<Library> Libraries, IReadOnlyList<LibraryFolder> Folders);

/// <summary>Ein Kandidat in der Ausführung, wie ihn eine Aktion sieht.</summary>
public sealed record CleanupExecution(
    Guid CandidateId,
    Guid ItemId,
    Guid? MediaVersionId,
    Guid LibraryId,
    CleanupScope Scope,
    CleanupStep Step,
    IReadOnlyList<CleanupDeletedFile> FilesDeleted);

/// <summary>Eine Datei, die gelöscht oder verschoben werden soll (bei <c>DeleteViaArr</c> mit der Datei-ID und Größe aus *arr).</summary>
public sealed record CleanupPlannedFile(Guid MediaFileId, string Path, long Size, int? ArrFileId = null);

/// <summary>Plan vor dem ersten Löschen: Dateien und Bytes für <c>MaxBytesPerRun</c> (bei *arr deren <c>size</c>, D20 Punkt 5).</summary>
public sealed record CleanupPlan(IReadOnlyList<CleanupPlannedFile> Files, long Bytes);

/// <summary>
/// Ergebnis eines Schritts. <see cref="NextStep"/> <c>Done</c> = fertig. <see cref="FailedCode"/> = Abbruch mit <c>Failed</c>.
/// <see cref="Deleted"/>: in diesem Schritt gelöschte Dateien (der Lauf meldet sie über <c>ICleanupFileRemovals</c>).
/// </summary>
public sealed record CleanupStepResult(CleanupStep NextStep, IReadOnlyList<CleanupDeletedFile> Deleted, string? FailedCode = null, string? Message = null)
{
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

    /// <summary>Führt den Schritt ab <see cref="CleanupExecution.Step"/> aus.</summary>
    Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken);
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

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => Task.FromResult(new CleanupPlan([], 0));

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken) =>
        Task.FromResult(CleanupStepResult.Fail(CleanupErrors.ActionUnavailable, $"The action {action} is not available in this version."));
}
