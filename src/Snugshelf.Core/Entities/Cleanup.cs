using System.Text.Json.Serialization;

namespace Snugshelf.Core.Entities;

// Lösch-Regeln (M4 Welle 0a, DELETION_RULES, DATA_MODEL, D105, D106). Alle Enums als Text gespeichert.

/// <summary>Eine Lösch-Regel (DELETION_RULES §Regel-Aufbau). Neue und geänderte Regeln starten im DryRun.</summary>
public sealed class CleanupRule : Entity, IVersioned
{
    public const int MaxNameLength = 128;

    /// <summary>Obergrenze für <see cref="Conditions"/> (JSON-Text, Schema in Welle 0b).</summary>
    public const int MaxConditionsLength = 20_000;

    public const int MaxScheduleLength = 128;

    public required string Name { get; set; }

    /// <summary>Wie <see cref="User.NameKey"/> (<see cref="User.NormalizeName"/>), unique.</summary>
    public required string NameKey { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Standard <c>true</c>. Im DryRun entstehen keine Kandidaten, nur Laufergebnisse (D106 (2)).</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Code, warum der Server die Regel in den DryRun gesetzt hat (<c>cleanup.rule.no_library</c> …), leer nach <c>arm</c>.</summary>
    public string? DryRunReason { get; set; }

    public DateTimeOffset? ArmedAt { get; set; }

    public CleanupUserSet UserSet { get; set; } = CleanupUserSet.Automatic;

    public bool ExcludeGuests { get; set; } = true;

    public int ActivePlaybackDays { get; set; } = 7;

    /// <summary>Serien mit <see cref="Item.SeriesStatus"/> = <c>continuing</c> ausnehmen.</summary>
    public bool ExcludeContinuing { get; set; }

    public CleanupScope Scope { get; set; }

    /// <summary>Bedingungsbaum als JSON (Welle 0b, <c>CleanupConditionGroup</c>).</summary>
    public string Conditions { get; set; } = "{}";

    public CleanupAction Action { get; set; }

    public int GraceDays { get; set; } = 7;

    /// <summary>Cron in <c>Server:TimeZone</c>, leer = <c>0 4 * * *</c>.</summary>
    public string? Schedule { get; set; }

    /// <summary>Kandidaten je Lauf (eine Version = ein Kandidat), leer oder 0 = unbegrenzt.</summary>
    public int? MaxItemsPerRun { get; set; }

    public long? MaxBytesPerRun { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Bibliothek einer Regel. Beide FKs <c>CASCADE</c>, eine Regel ohne Bibliothek geht in den DryRun (D53).</summary>
public sealed class CleanupRuleLibrary
{
    public Guid RuleId { get; set; }

    public Guid LibraryId { get; set; }
}

/// <summary>User der Zählmenge (D27). <c>UserId</c> <c>RESTRICT</c>, der Löschschritt räumt ab.</summary>
public sealed class CleanupRuleUser
{
    public Guid RuleId { get; set; }

    public Guid UserId { get; set; }

    public CleanupRuleUserMode Mode { get; set; }
}

/// <summary>Ein Lauf einer Regel (D106 (1)), ohne Regel bei <c>Resume</c>/<c>UnmonitorOnly</c> oder nach dem Löschen der Regel.</summary>
public sealed class CleanupRun : Entity
{
    public Guid? RuleId { get; set; }

    public Guid? JobId { get; set; }

    public CleanupRunTrigger Trigger { get; set; }

    public bool DryRun { get; set; }

    public CleanupRunState State { get; set; } = CleanupRunState.Running;

    public CleanupPausedReason? PausedReason { get; set; }

    /// <summary>Ausgeführte bzw. im DryRun getroffene Kandidaten (für <c>MaxItemsPerRun</c>).</summary>
    public int Items { get; set; }

    public long Bytes { get; set; }

    /// <summary>Treffer der Auswertung.</summary>
    public int Matched { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>Treffer eines Laufs im DryRun, nur für Admins (D106 (2)). Ohne FK auf <c>Item</c>.</summary>
public sealed class CleanupRunItem
{
    public const int MaxTitleLength = 512;

    public Guid RunId { get; set; }

    public Guid ItemId { get; set; }

    public Guid? MediaVersionId { get; set; }

    public string Title { get; set; } = string.Empty;

    public long Bytes { get; set; }

    public CleanupAction Action { get; set; }
}

/// <summary>Lösch-Kandidat (DELETION_RULES §Lebenszyklus). Ein aktiver je Item bzw. Version (partielle Unique-Indexe).</summary>
public sealed class CleanupCandidate : Entity, IVersioned
{
    public const int MaxFilesDeletedLength = 100_000;

    /// <summary>FK <c>RESTRICT</c>: nur über die Teilnehmer der harten Löschung und des Zusammenführens.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Bei Scope <c>MediaVersion</c>. FK <c>RESTRICT</c>, der Grabstein bleibt, solange ein Kandidat auf ihn zeigt.</summary>
    public Guid? MediaVersionId { get; set; }

    public Guid LibraryId { get; set; }

    public CleanupCandidateState State { get; set; } = CleanupCandidateState.Pending;

    /// <summary><c>rule</c>, <c>superseded</c>, <c>removed</c> (bei <see cref="CleanupCandidateState.Released"/>).</summary>
    public string? ReleasedReason { get; set; }

    public DateTimeOffset DeleteAt { get; set; }

    /// <summary>Sanfteste Aktion der treffenden Regeln.</summary>
    public CleanupAction Action { get; set; }

    /// <summary>Gespeicherter Schritt der Ausführung, Ordnung nur über <c>CleanupSteps.Order</c>.</summary>
    public CleanupStep Step { get; set; } = CleanupStep.None;

    /// <summary>JSON-Liste der schon gelöschten Dateien (<c>MediaFileId</c>, *arr-Datei-ID, Pfad, Größe).</summary>
    public string FilesDeleted { get; set; } = "[]";

    /// <summary>Geschätzte Größe (Vorschau, Limits).</summary>
    public long Bytes { get; set; }

    public string? LastError { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? NextAttemptAt { get; set; }

    public Guid? RunId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Treffende Regel eines Kandidaten. Beide FKs <c>CASCADE</c>.</summary>
public sealed class CleanupCandidateRule
{
    public Guid CandidateId { get; set; }

    public Guid RuleId { get; set; }
}

/// <summary>Lösch-Audit (ARCHITECTURE §1). <see cref="Detail"/> nur mit Pseudonym (D37), nie mit der Notiz einer Markierung.</summary>
public sealed class CleanupAuditEntry : Entity
{
    public const int MaxDetailLength = 20_000;

    public Guid? CandidateId { get; set; }

    public Guid? RunId { get; set; }

    /// <summary>Ohne FK, das Item darf später hart gelöscht werden.</summary>
    public Guid? ItemId { get; set; }

    public CleanupAuditAction Action { get; set; }

    public long Bytes { get; set; }

    /// <summary>Handelnder User, leer = Lauf (dann <c>Detail.ruleIds</c>). FK <c>SET NULL</c>.</summary>
    public Guid? ActorId { get; set; }

    public DateTimeOffset At { get; set; }

    public string Detail { get; set; } = "{}";
}

/// <summary>Behalten-Markierung, mit <see cref="Locked"/> der Admin-Schutz (höchstens einer je Item).</summary>
public sealed class KeepMark : Entity, IVersioned
{
    public const int MaxReasonLength = 500;

    public Guid ItemId { get; set; }

    public Guid UserId { get; set; }

    public bool Locked { get; set; }

    /// <summary>Freitext des Users: nur im Export, nie in Events oder im Lösch-Audit.</summary>
    public string? Reason { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Eine Verschiebung in <c>.snugshelf-trash</c> (Aktion <c>MoveToTrash</c>).</summary>
public sealed class TrashEntry : Entity
{
    public const int MaxPathLength = 4096;

    public const int MaxTitleLength = 512;

    /// <summary>FK <c>RESTRICT</c>: Bibliothekslöschung und Ordner-Entfernung löschen die Zeilen ausdrücklich.</summary>
    public Guid LibraryFolderId { get; set; }

    public Guid? CandidateId { get; set; }

    public Guid? ItemId { get; set; }

    /// <summary>Ohne FK. Kehrt die Datei zurück, hebt der Scan <c>RemovedAt</c> ohne <c>ReactivatedAt</c> auf (D106 (7)).</summary>
    public Guid? MediaFileId { get; set; }

    public string Title { get; set; } = string.Empty;

    public required string OriginalPath { get; set; }

    public required string TrashPath { get; set; }

    public long Size { get; set; }

    public DateTimeOffset DeletedAt { get; set; }

    public DateTimeOffset? RestoredAt { get; set; }

    public DateTimeOffset? PurgedAt { get; set; }
}

/// <summary>
/// An open duty of a service after deleted files (D106 (3)), for *arr an unmonitor. Without an FK on <c>Item</c>,
/// independent of the candidate, deleted only after the duty succeeded. No retention in <c>housekeeping</c>.
/// </summary>
public sealed class ExternalPendingAction : Entity
{
    public const int MaxActionKindLength = 64;

    public const int MaxPayloadLength = 20_000;

    /// <summary>FK <c>RESTRICT</c>: a service with open duties cannot be deleted.</summary>
    public Guid ServiceId { get; set; }

    /// <summary>The owning addon's action kind (*arr: <c>unmonitor-movie</c>, <c>-episode</c>, <c>-season</c>, <c>-series</c>).</summary>
    public required string ActionKind { get; set; }

    /// <summary>JSON of the owning addon (*arr: the entry ids of the unmonitor duty).</summary>
    public string Payload { get; set; } = "{}";

    public Guid? LibraryId { get; set; }

    public Guid? CandidateId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }
}

public enum CleanupUserSet
{
    Automatic,
    Explicit,
}

public enum CleanupRuleUserMode
{
    Include,
    Exclude,
}

/// <summary>Was eine Einheit ist. <c>MediaVersion</c> nur unter Film und Episode.</summary>
public enum CleanupScope
{
    Movie,
    Show,
    Season,
    Episode,
    MediaVersion,
}

/// <summary>Aktion einer Regel. Rangfolge der Sanftheit in <c>CleanupActions</c> (Welle 0b), nicht über den Zahlenwert.</summary>
public enum CleanupAction
{
    NotifyOnly,
    MoveToTrash,

    /// <summary>Deletion through the media manager owning the files (D12, D145); API and stored value stay <c>DeleteViaArr</c>.</summary>
    [JsonStringEnumMemberName("deleteViaArr")]
    DeleteViaManager,
    DeleteFiles,
}

public enum CleanupRunTrigger
{
    Schedule,
    Manual,
    Resume,
    UnmonitorOnly,
}

public enum CleanupRunState
{
    Running,
    Paused,
    Succeeded,
    Failed,
    Discarded,
    Interrupted,
}

public enum CleanupPausedReason
{
    Limits,
    Restore,
}

public enum CleanupCandidateState
{
    Pending,
    Kept,
    Released,
    Executing,
    Deleted,
    Failed,
}

/// <summary>Schritte der Ausführung, Ordnung nur über <c>CleanupSteps.Order</c> (Welle 0b).</summary>
public enum CleanupStep
{
    None,
    Verified,
    FilesDeleting,
    FilesDeleted,
    Unmonitored,
    EntryRemoved,
    Done,
}

public enum CleanupAuditAction
{
    Deleted,
    Trashed,
    DeletedViaArr,
    Unmonitored,
    Failed,
    Kept,
    Released,
    KeepRemoved,
    KeepTransferred,
    TrashRestored,
    TrashPurged,

    /// <summary>Behalten-Markierung angelegt (D113); <see cref="Kept"/> gilt nur für den Übergang eines Kandidaten.</summary>
    KeepAdded,

    /// <summary>Die Aktion warf beim Ausführen, der Kandidat blieb <c>Executing</c> (D109, ab dem dritten → <c>Failed</c>).</summary>
    Crashed,
}
