using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Api;

// DTOs der Lösch-Regeln (M4 Welle 0b-2, ARCHITECTURE §7 „Löschen“). Stehen in OpenAPI; die Pläne der Welle 1 füllen die
// Endpunkte, ändern die Formen aber nur zusammen mit docs/api/openapi.json und web/src/api/schema.gen.ts.

/// <summary>Eine Regel. <see cref="Conditions"/> ist der Baum aus <see cref="CleanupConditions"/>.</summary>
public sealed record CleanupRuleView(
    Guid Id,
    string Name,
    bool Enabled,
    bool DryRun,
    string? DryRunReason,
    DateTimeOffset? ArmedAt,
    CleanupUserSet UserSet,
    bool ExcludeGuests,
    int ActivePlaybackDays,
    bool ExcludeContinuing,
    CleanupScope Scope,
    CleanupConditionNode Conditions,
    CleanupAction Action,
    int GraceDays,
    string? Schedule,
    int? MaxItemsPerRun,
    long? MaxBytesPerRun,
    IReadOnlyList<Guid> LibraryIds,
    IReadOnlyList<CleanupRuleUserView> Users,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt,
    long Version,
    CleanupRunView? LastRun = null);

public sealed record CleanupRuleUserView(Guid UserId, CleanupRuleUserMode Mode);

/// <summary>
/// Anlegen (<c>POST</c>, Pflicht: <see cref="Name"/>, <see cref="Scope"/>, <see cref="Action"/>, <see cref="LibraryIds"/>)
/// und Ändern (<c>PUT</c>, nur gesetzte Felder, <see cref="Version"/> Pflicht). <c>DryRun</c> ändern nur <c>arm</c>/<c>disarm</c>.
/// <see cref="ClearMaxItemsPerRun"/>/<see cref="ClearMaxBytesPerRun"/> entfernen ein Limit (<c>null</c> heißt unverändert), nie
/// zusammen mit einem Wert für dasselbe Limit.
/// </summary>
public sealed record CleanupRuleInput(
    string? Name = null,
    bool? Enabled = null,
    CleanupUserSet? UserSet = null,
    bool? ExcludeGuests = null,
    int? ActivePlaybackDays = null,
    bool? ExcludeContinuing = null,
    CleanupScope? Scope = null,
    CleanupConditionNode? Conditions = null,
    CleanupAction? Action = null,
    int? GraceDays = null,
    string? Schedule = null,
    int? MaxItemsPerRun = null,
    long? MaxBytesPerRun = null,
    IReadOnlyList<Guid>? LibraryIds = null,
    IReadOnlyList<CleanupRuleUserView>? Users = null,
    long? Version = null,
    bool? ClearMaxItemsPerRun = null,
    bool? ClearMaxBytesPerRun = null);

/// <summary>Vorschau einer Regel (nur Admins): Treffer mit Gründen und den Usern der Zählmenge, auf die ein Item noch wartet.</summary>
public sealed record CleanupPreview(int Count, long Bytes, IReadOnlyList<CleanupPreviewItem> Items, bool Truncated);

public sealed record CleanupPreviewItem(
    Guid ItemId, Guid? MediaVersionId, string Title, long Bytes, IReadOnlyList<string> Reasons, IReadOnlyList<string> WaitingFor, IReadOnlyList<string>? KeptBy);

/// <summary>Ein Kandidat (nur Admins). <see cref="RuleIds"/>: Regeln, die ihn halten.</summary>
public sealed record CleanupCandidateView(
    Guid Id,
    Guid ItemId,
    Guid? MediaVersionId,
    Guid LibraryId,
    string? Title,
    CleanupCandidateState State,
    string? ReleasedReason,
    DateTimeOffset DeleteAt,
    CleanupAction Action,
    CleanupStep Step,
    long Bytes,
    string? LastError,
    int Attempts,
    Guid? RunId,
    IReadOnlyList<Guid> RuleIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt,
    long Version);

/// <summary>Seite der Kandidaten, <see cref="NextCursor"/> leer = letzte Seite.</summary>
public sealed record CleanupCandidatePage(IReadOnlyList<CleanupCandidateView> Items, string? NextCursor);

/// <summary>Seite der Behalten-Markierungen (Admin-Übersicht), <see cref="NextCursor"/> leer = letzte Seite.</summary>
public sealed record KeepMarkPage(IReadOnlyList<KeepMarkView> Items, string? NextCursor);

/// <summary>Seite des Papierkorbs, <see cref="NextCursor"/> leer = letzte Seite.</summary>
public sealed record TrashEntryPage(IReadOnlyList<TrashEntryView> Items, string? NextCursor);

/// <summary>Ein Lauf. <see cref="RunItems"/> nur in der Detailansicht und nur bei einem DryRun (D106 (2)).</summary>
public sealed record CleanupRunView(
    Guid Id,
    Guid? RuleId,
    Guid? JobId,
    CleanupRunTrigger Trigger,
    bool DryRun,
    CleanupRunState State,
    CleanupPausedReason? PausedReason,
    int Items,
    long Bytes,
    int Matched,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<CleanupRunItemView>? RunItems = null);

public sealed record CleanupRunItemView(Guid ItemId, Guid? MediaVersionId, string Title, long Bytes, CleanupAction Action);

/// <summary>Eine Datei im Papierkorb (nur Admins).</summary>
public sealed record TrashEntryView(
    Guid Id,
    Guid LibraryFolderId,
    Guid? ItemId,
    Guid? MediaFileId,
    string Title,
    string OriginalPath,
    string TrashPath,
    long Size,
    DateTimeOffset DeletedAt,
    DateTimeOffset? RestoredAt,
    DateTimeOffset? PurgedAt);

/// <summary>
/// Eine Behalten-Markierung. <see cref="Reason"/> nur in der eigenen Liste (<c>GET /users/me/keeps</c>), in der
/// Admin-Übersicht nie (Notiz des Users). <see cref="UserName"/> nur in der Admin-Übersicht.
/// </summary>
public sealed record KeepMarkView(
    Guid Id,
    Guid ItemId,
    string? Title,
    Guid? UserId,
    string? UserName,
    bool Locked,
    string? Reason,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

/// <summary>Body von <c>POST /items/{id}/keep</c>. <see cref="Locked"/> nur für Admins (Admin-Schutz).</summary>
public sealed record KeepRequest(bool? Locked = null, string? Reason = null, DateTimeOffset? ExpiresAt = null);

/// <summary>
/// Vorlage einer Regel (<c>GET /cleanup/rules/templates</c>, <c>m4-rules</c>, Review M-9): <see cref="Key"/> für den Text
/// <c>admin.cleanup.templates.&lt;key&gt;</c>, <see cref="Rule"/> als Eingabe für <c>POST /cleanup/rules</c> ohne Bibliotheken.
/// </summary>
public sealed record CleanupRuleTemplate(string Key, CleanupRuleInput Rule);
