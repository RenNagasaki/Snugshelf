using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Cleanup;

/// <summary>
/// Treffer einer Regel für ein Item bzw. eine Version (Vorschau, Lauf, erneute Prüfung vor dem Löschen). Erzeugt von
/// <see cref="ICleanupMatcher"/>, verbraucht von <c>ICleanupCandidates.CreateOrMergeAsync</c> und der Vorschau.
/// <see cref="WaitingFor"/>: User der Zählmenge, die das Item sehen dürfen und es noch nicht gesehen haben (D27), nur für Admins.
/// </summary>
public sealed record CleanupMatch(
    Guid ItemId,
    Guid? MediaVersionId,
    Guid LibraryId,
    string Title,
    long Bytes,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<Guid> WaitingFor);

/// <summary>
/// Wertet eine Regel aus (Plan <c>m4-rules</c>): lädt die Snapshots der Items der Regel-Bibliotheken in Batches, bildet
/// die Zählmenge (D27, je Item nur User mit Sicht), wendet Bedingungen und Ausnahmen (<c>IKeepExceptions</c>) an und
/// liefert nur Treffer. <paramref name="itemIds"/> = nur diese prüfen (erneute Prüfung vor dem Löschen), sonst alle.
/// Eine reine, tabellengetriebene Auswertung je Item (DELETION_RULES §Tests) liegt in <c>m4-rules</c>.
/// Welle 0: Durchstich ohne Treffer.
/// </summary>
public interface ICleanupMatcher
{
    Task<IReadOnlyList<CleanupMatch>> MatchAsync(CleanupRule rule, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken);
}

/// <summary>Parameter von <c>cleanup-run</c> (D105, D106). <see cref="RunId"/> nur nach <c>approve</c> eines angehaltenen Laufs.</summary>
public sealed record CleanupRunJobParameters(
    [property: JsonConverter(typeof(JsonStringEnumConverter<CleanupRunTrigger>))] CleanupRunTrigger Trigger,
    Guid? RunId = null)
{
    /// <summary>Auftrag für eine Regel (Ziel <c>CleanupRule</c>).</summary>
    public static JobRequest ForRule(Guid ruleId, CleanupRunTrigger trigger, Guid? runId = null) =>
        JobRequest.Create(JobKinds.CleanupRun, JobTargetTypes.CleanupRule, ruleId, new CleanupRunJobParameters(trigger, runId));

    /// <summary>Auftrag ohne Regel (<c>Resume</c>, <c>UnmonitorOnly</c>), feste Ziel-ID je Auslöser (Re-Review R-B1).</summary>
    public static JobRequest ForTrigger(CleanupRunTrigger trigger) => trigger switch
    {
        CleanupRunTrigger.Resume => JobRequest.Create(JobKinds.CleanupRun, JobTargetTypes.CleanupTrigger, CleanupTriggerTargets.Resume,
            new CleanupRunJobParameters(trigger)),
        CleanupRunTrigger.UnmonitorOnly => JobRequest.Create(JobKinds.CleanupRun, JobTargetTypes.CleanupTrigger, CleanupTriggerTargets.UnmonitorOnly,
            new CleanupRunJobParameters(trigger)),
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Only Resume and UnmonitorOnly run without a rule."),
    };
}

/// <summary>Parameter von <c>trash-purge</c>: ein Eintrag (<c>DELETE /cleanup/trash/{id}</c>) oder leer = nächtlich nach Frist.</summary>
public sealed record TrashPurgeJobParameters(Guid? EntryId = null);

/// <summary>
/// Eine selbst gelöschte oder verschobene Datei (<c>CleanupCandidate.FilesDeleted</c>). <c>DeleteViaArr</c> records the owning
/// instance and its *arr entry (D145), so later steps never resolve owners again.
/// </summary>
public sealed record CleanupDeletedFile(Guid MediaFileId, string Path, long Size, int? ArrFileId = null, Guid? InstanceId = null, int? ArrEntryId = null);

/// <summary>JSON von <c>CleanupCandidate.FilesDeleted</c>.</summary>
public static class CleanupFiles
{
    public static IReadOnlyList<CleanupDeletedFile> Read(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<CleanupDeletedFile>>(json, CleanupConditions.Json) ?? [];

    public static string Write(IEnumerable<CleanupDeletedFile> files) => JsonSerializer.Serialize(files, CleanupConditions.Json);
}

/// <summary>
/// Fehler- und Hinweis-Codes der Lösch-Regeln (Texte in <c>web/src/i18n/locales/&lt;sprache&gt;/cleanup.json</c>,
/// <c>WebContractTests</c>). Schreibweise <c>cleanup.rule.&lt;grund&gt;</c> für Regeln, sonst <c>cleanup.&lt;bereich&gt;_&lt;grund&gt;</c>.
/// <c>item.protected</c> und <c>cleanup.trash_left</c> stehen in <c>Data/Cleanup/CleanupDataErrors</c>.
/// </summary>
public static class CleanupErrors
{
    public const string RuleNotFound = "cleanup.rule.not_found";
    public const string RuleNameInvalid = "cleanup.rule.name_invalid";
    public const string RuleNameTaken = "cleanup.rule.name_taken";
    public const string RuleConditionInvalid = "cleanup.rule.condition_invalid";
    public const string RuleScopeInvalid = "cleanup.rule.scope_invalid";
    public const string RuleActionInvalid = "cleanup.rule.action_invalid";
    public const string RuleScheduleInvalid = "cleanup.rule.schedule_invalid";
    public const string RuleLibraryInvalid = "cleanup.rule.library_invalid";
    public const string RuleUserInvalid = "cleanup.rule.user_invalid";
    public const string RuleLimitsInvalid = "cleanup.rule.limits_invalid";
    public const string RuleHistoryBaselineMissing = "cleanup.rule.history_baseline_missing";
    public const string RuleReadOnlyMount = "cleanup.rule.read_only_mount";
    public const string RuleArrMissing = "cleanup.rule.arr_missing";

    public const string RunNotFound = "cleanup.run_not_found";
    public const string RunNotPaused = "cleanup.run_not_paused";
    public const string RunPaused = "cleanup.run_paused";
    public const string RunInProgress = "cleanup.run_in_progress";
    public const string RunDiscarded = "cleanup.run_discarded";
    public const string RestorePaused = "cleanup.restore_paused";

    public const string CandidateNotFound = "cleanup.candidate_not_found";
    public const string CandidateFailed = "cleanup.candidate_failed";
    public const string ActionUnavailable = "cleanup.action_unavailable";
    public const string MountMissing = "cleanup.mount_missing";
    public const string PathOutside = "cleanup.path_outside";
    public const string Exdev = "cleanup.exdev";
    public const string ArrMismatch = "cleanup.arr_mismatch";
    public const string ArrUnavailable = "cleanup.arr_unavailable";
    public const string SourceUnreachable = "cleanup.source_unreachable";
    public const string UnmonitorPending = "cleanup.unmonitor_pending";

    /// <summary>Datei ließ sich wegen fehlender Rechte nicht löschen oder verschieben, oder <c>.snugshelf-trash</c> nicht anlegen (EACCES/EPERM, Review N-6).</summary>
    public const string FileAccessDenied = "cleanup.file_access_denied";

    public const string TrashNotFound = "cleanup.trash_not_found";
    public const string TrashBusy = "cleanup.trash_busy";
    public const string TrashTargetExists = "cleanup.trash_target_exists";
    public const string TrashDone = "cleanup.trash_done";

    /// <summary>Hinweis von <c>trash-purge</c>: Datei in <c>.snugshelf-trash</c> ohne <c>TrashEntry</c>, bleibt liegen (D52).</summary>
    public const string TrashOrphaned = "cleanup.trash_orphaned";

    /// <summary>Hinweis von <c>MoveToTrash</c> beim Fortsetzen: Quelle weg und auch nicht im Papierkorb, gilt als gelöscht.</summary>
    public const string TrashLost = "cleanup.trash_lost";

    /// <summary>Hinweis je Regel mit <c>NotifyOnly</c>: Lauf hat neue Kandidaten gemeldet (Re-Review R-N10).</summary>
    public const string NotifyCandidates = "cleanup.notify_candidates";

    /// <summary>Hinweis des Zeitplans: Ein zurückgestellter Lauf wartete bis zum nächsten Termin der Regel und fiel aus (D112).</summary>
    public const string ScheduleSkipped = "cleanup.schedule_skipped";

    public const string KeepQuotaExceeded = "keep.quota_exceeded";
    public const string KeepNotFound = "keep.not_found";
    public const string KeepAdminOnly = "keep.admin_only";

    /// <summary>Alle Codes dieser Klasse samt der Gründe für den DryRun (für <c>WebContractTests</c>).</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        .. typeof(CleanupErrors).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!),
        CleanupDryRunReasons.NoLibrary, CleanupDryRunReasons.UserSetChanged, CleanupDryRunReasons.ArrChanged, CleanupDryRunReasons.Changed,
    ];
}
