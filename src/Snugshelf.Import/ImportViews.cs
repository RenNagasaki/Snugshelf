using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Paths;

namespace Snugshelf.Import;

// DTOs der Import-API (M3.5 Welle 0, ARCHITECTURE §7 „Import“, IMPORT.md). Landen in OpenAPI, damit m35-web parallel
// gegen das Schema bauen kann. Tokens kommen nie in eine Antwort (IMPORT „Sicherheit“). Nur Admins, außer dem eigenen Export.

/// <summary>Bibliotheks-Zuordnung einer Quelle: Quell-Bibliothek → Snugshelf-Bibliothek.</summary>
public sealed record ImportSourceLibraryView(string SourceLibraryKey, Guid LibraryId);

/// <summary>Eine Import-Quelle. <see cref="HasToken"/> statt des Tokens, <see cref="Url"/> nur bei nicht archivierten Quellen.</summary>
/// <param name="TypeAvailable">
/// The source's type is available now (ADDONS.md 9.2): <c>false</c> while its addon is disabled or missing; test, change,
/// reactivate, accounts, invite and runs then answer 409 <c>import.source_type_unavailable</c>.
/// </param>
public sealed record ImportSourceView(
    Guid Id,
    string Type,
    string Name,
    string SourceInstanceKey,
    SourcePlatform Platform,
    string? Url,
    bool HasToken,
    IReadOnlyList<PathMapping> PathMappings,
    IReadOnlyList<ImportSourceLibraryView> Libraries,
    string? Schedule,
    bool ParallelMode,
    int MaxImportAgeHours,
    DateTimeOffset? LastRunAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt,
    bool TypeAvailable);

/// <summary>
/// An import source type available now (<c>GET /import/source-types</c>): the stored <see cref="Type"/>, the addon that
/// registers it, the WebUI label key (<c>types.&lt;type&gt;</c> for a built-in, the addon's <c>importSources.&lt;name&gt;</c>
/// otherwise) and its optional capabilities (<c>watchlists</c>, <c>accountProfiles</c>, <c>selfImport</c>, canonical order).
/// </summary>
public sealed record ImportSourceTypeView(string Type, string AddonId, string LabelKey, IReadOnlyList<string> Capabilities);

/// <summary><c>POST /import/sources</c>: verlangt einen erfolgreichen Test (400 <c>import.source_unreachable</c>, D46).</summary>
public sealed record ImportSourceCreate(
    string Type,
    string Name,
    string Url,
    string? Token,
    IReadOnlyList<PathMapping>? PathMappings = null,
    IReadOnlyList<ImportSourceLibraryView>? Libraries = null,
    string? Schedule = null,
    bool ParallelMode = false,
    int? MaxImportAgeHours = null);

/// <summary>
/// <c>PUT /import/sources/{id}</c>, nur gesetzte Felder ändern sich. Bei archivierten Quellen nur <see cref="PathMappings"/>
/// und <see cref="Libraries"/> (sonst 400 <c>import.source_archived_readonly</c>, D44). Neue URL prüft den Instanz-Schlüssel,
/// <see cref="AcceptNewInstance"/> nach Umzug des Quell-Servers (D46).
/// </summary>
public sealed record ImportSourceUpdate(
    string? Name = null,
    string? Url = null,
    string? Token = null,
    IReadOnlyList<PathMapping>? PathMappings = null,
    IReadOnlyList<ImportSourceLibraryView>? Libraries = null,
    string? Schedule = null,
    bool ClearSchedule = false,
    bool? ParallelMode = null,
    int? MaxImportAgeHours = null,
    bool AcceptNewInstance = false);

/// <summary><c>POST /import/sources/{id}/reactivate</c> (D46): neue Verbindung, gleiche Id.</summary>
public sealed record ImportSourceReactivate(string Url, string? Token, bool AcceptNewInstance = false);

/// <summary>Eine Bibliothek der Quelle im Test, mit vorhandener Zuordnung.</summary>
public sealed record SourceLibraryView(string Key, string Name, ImportItemKind Kind, Guid? MappedLibraryId);

/// <summary>Ergebnis von <c>POST /import/sources/{id}/test</c>.</summary>
/// <param name="InstanceMatches"><c>false</c> = anderer Server hinter der URL (D46).</param>
public sealed record ImportSourceTestView(string SourceInstanceKey, string? Version, SourcePlatform Platform, bool InstanceMatches, IReadOnlyList<SourceLibraryView> Libraries);

/// <summary>Ein Account der Quelle mit Zuordnung und Vorschlag (gleicher Name oder gleiche Mail).</summary>
/// <param name="Mapped"><c>true</c>, wenn eine Zuordnung gespeichert ist (<see cref="UserId"/> <c>null</c> = überspringen).</param>
/// <param name="Invitation">Newest open invitation from this account (D155 (o)): pending until redeemed, expired after <see cref="InvitationExpiresAt"/>.</param>
public sealed record ImportAccountView(
    string SourceAccountKey,
    string Name,
    SourceAccountAccess Access,
    bool Mapped,
    Guid? UserId,
    Guid? SuggestedUserId,
    ImportInvitationState Invitation = ImportInvitationState.None,
    DateTimeOffset? InvitationExpiresAt = null);

/// <summary>Invitation of an unmapped account (D155 (o)).</summary>
public enum ImportInvitationState
{
    None,
    Pending,
    Expired,
}

/// <summary>Name and picture of an account for the invitation preset (D155 (o)); the picture never leaves the server.</summary>
public sealed record AccountInvitationDraft(string Name, byte[]? Picture);

public sealed record ImportAccountAssignment(string SourceAccountKey, Guid? UserId);

/// <summary><c>PUT /import/sources/{id}/accounts</c>: ersetzt die genannten Zuordnungen.</summary>
public sealed record ImportAccountMapUpdate(IReadOnlyList<ImportAccountAssignment> Accounts);

/// <summary><c>POST /import/runs</c>: DryRun ist Standard.</summary>
/// <param name="Watchlist">Also import the watchlists of the mapped accounts (D155 (h)); default on.</param>
public sealed record ImportRunCreate(Guid ImportSourceId, bool DryRun = true, bool Watchlist = true);

/// <summary>Zahlen eines Laufs je zugeordnetem User.</summary>
public sealed record ImportRunUserReport(
    string SourceAccountKey,
    Guid UserId,
    long Imported,
    long Unchanged,
    long Unmatched,
    long Conflicts,
    long Plays,
    long ParkedPlays);

/// <summary>
/// Zahlen je Quell-Bibliothek, Quote der Ungematchten für das Ausstiegskriterium (&lt; 2 %): <see cref="Items"/> = alle
/// gelesenen Quell-Items der Bibliothek (auch ohne Zustand), <see cref="UnmatchedRatio"/> = (Ungematchte + Konflikte) / Items.
/// <see cref="SourceLibraryName"/>: Name in der Quelle zur Zeit des Laufs, <c>null</c>, wenn die Quelle die Bibliothek nicht
/// mehr meldet oder der Bericht älter ist (D100).
/// </summary>
public sealed record ImportRunLibraryReport(string SourceLibraryKey, Guid? LibraryId, long Items, long Unmatched, long Conflicts, double UnmatchedRatio,
    string? SourceLibraryName = null);

/// <summary>
/// Ein ungematchtes Quell-Item im Bericht (Review M3.5 H-7), auch beim DryRun, der keine <c>ImportSourceItem</c>s schreibt.
/// <see cref="Reason"/>: <c>noMatch</c> (keine Stufe trifft), <c>multiple</c> (mehrere Kandidaten, siehe
/// <see cref="Candidates"/>), <c>orderingMismatch</c> (eigene Episoden-IDs übersprungen, Nummern und Pfad treffen nicht, D93).
/// </summary>
public sealed record ImportRunUnmatchedItem(
    string SourceItemKey,
    string SourceLibraryKey,
    ImportItemKind Kind,
    string? Title,
    int? Year,
    ImportMatchStatus Status,
    IReadOnlyList<Guid> Candidates,
    string Reason);

/// <summary>
/// Bericht eines Laufs (<c>ImportRun.Report</c>). <see cref="SourceResetSuspected"/>: bekannte Historie-IDs mit anderem
/// Zeitpunkt (D90). <see cref="PlaysWithoutSourceItem"/>: Einträge ohne Quell-Item, z. B. gelöschte Items (D91), aus
/// <c>SourceReadCounters</c>. <see cref="AccountsWithReadGaps"/>: Accounts mit <c>HistoryOnly</c> oder <c>Unavailable</c>,
/// <see cref="AccountsUnavailable"/> davon die vorübergehend nicht lesbaren (keine Bestätigung möglich).
/// <see cref="UnmatchedItems"/>: gespeichert vollständig, in der JSON-Antwort höchstens 500
/// (<see cref="UnmatchedItemsTruncated"/>), die CSV (<c>format=csv</c>) enthält alle. <see cref="AccountNames"/>: Schlüssel →
/// Name aller Accounts, die die Quelle im Lauf gemeldet hat (D100), damit der Bericht ohne erreichbare Quelle lesbar bleibt;
/// ein nicht gemeldeter Account (<see cref="AccountsUnavailable"/>) fehlt darin. Ältere Berichte: leer.
/// </summary>
public sealed record ImportRunReport(
    IReadOnlyList<ImportRunUserReport> Users,
    IReadOnlyList<ImportRunLibraryReport> Libraries,
    IReadOnlyList<string> AccountsWithReadGaps,
    bool BaselineSet,
    bool BaselineNeedsConfirmation,
    bool SourceResetSuspected,
    long PlaysWithoutSourceItem,
    long MissingSourceItems,
    IReadOnlyList<string> AccountsUnavailable,
    IReadOnlyList<ImportRunUnmatchedItem> UnmatchedItems,
    bool UnmatchedItemsTruncated,
    IReadOnlyDictionary<string, string> AccountNames,
    ImportRunWatchlistReport? Watchlist = null)
{
    /// <summary>Höchstzahl der <see cref="UnmatchedItems"/> in der JSON-Antwort.</summary>
    public const int MaxUnmatchedInResponse = 500;
}

/// <summary>
/// Watchlist step of a run (D155 (h)): local titles marked (<see cref="OnShelf"/>), new wishes, entries already there,
/// accounts whose watchlist the source keeps private, entries without a local title and without a TMDB id
/// (<see cref="Skipped"/>, at most <see cref="MaxSkipped"/> lines), and the error code that ended the step early
/// (<c>import.source_rate_limited</c>), <c>null</c> when it ran through. <c>null</c> on the report = the step did not run.
/// </summary>
public sealed record ImportRunWatchlistReport(
    long OnShelf,
    long Wishes,
    long Unchanged,
    IReadOnlyList<string> PrivateAccounts,
    IReadOnlyList<ImportRunWatchlistSkipped> Skipped,
    long SkippedCount,
    string? Error)
{
    public const int MaxSkipped = 200;
}

/// <summary>A watchlist entry the run skipped (no local title, no TMDB id), with the account it came from.</summary>
public sealed record ImportRunWatchlistSkipped(string SourceAccountKey, string Title, int? Year, Snugshelf.Core.Entities.DiscoverKind Kind);

public sealed record ImportRunView(
    Guid Id,
    Guid ImportSourceId,
    Guid? JobId,
    ImportRunTrigger Trigger,
    bool DryRun,
    ImportRunStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    ImportRunReport? Report);

/// <summary>Ein Quell-Item für Bericht und manuelle Zuordnung (<c>GET /import/sources/{id}/items</c>, enthält Pfad und Titel).</summary>
/// <param name="SourceChanged">Manuelle Zuordnung, deren Abbild sich seitdem geändert hat (D49).</param>
/// <param name="Suggestions">Vorschläge über Titel + Jahr, nur zur Bestätigung.</param>
public sealed record ImportSourceItemView(
    Guid Id,
    string SourceItemKey,
    string SourceLibraryKey,
    ImportItemKind Kind,
    ImportMatchStatus Status,
    ImportMatchedBy MatchedBy,
    Guid? ItemId,
    string? Title,
    int? Year,
    string? SourcePath,
    JsonObject ExternalIds,
    bool SourceChanged,
    DateTimeOffset? MissingSince,
    IReadOnlyList<Guid> Suggestions);

public sealed record ImportSourceItemPage(IReadOnlyList<ImportSourceItemView> Items, string? Next);

/// <summary><c>PUT …/items/{sourceItemId}/match</c>: <see cref="ItemId"/> bestätigt, <c>null</c> = bewusst ohne Treffer (D49).</summary>
public sealed record ManualMatchRequest(Guid? ItemId);

/// <summary><c>POST …/items/match</c>: höchstens 500, jede <c>sourceItemId</c> einmal, als ein Job.</summary>
public sealed record ManualMatchBatch(IReadOnlyList<ManualMatchAssignment> Items);

/// <summary>Ein ungültiger Eintrag der Sammel-Route (<c>errors</c> der 400-Antwort <c>import.batch_invalid</c>).</summary>
public sealed record ManualMatchBatchError(Guid SourceItemId, string Code);

/// <summary><c>POST /libraries/{id}/history-baseline</c>: „es gibt keine Vor-Historie“ (D19), ohne Zeitpunkt = jetzt.</summary>
public sealed record HistoryBaselineRequest(DateTimeOffset? At = null);

public sealed record HistoryBaselineView(Guid LibraryId, DateTimeOffset HistoryBaselineAt);

/// <summary>Umfang des Datenexports (IMPORT „Datei-Format“).</summary>
public enum UserExportScope
{
    History,
    Full,
}

/// <summary>Ein Wiedergabe-Eintrag im Export.</summary>
public sealed record UserExportPlay(DateTimeOffset PlayedAt, PlayOrigin Origin);

/// <summary>
/// Ein Item im Export. <see cref="Matchable"/> <c>false</c> für Items ohne externe ID und für ungematchte Quell-Items.
/// <see cref="Kind"/> <c>null</c> nur bei geparkten Events, deren Quell-Item es nicht mehr gibt (bis
/// <c>cleanup-import-orphans</c> sie löscht, D101): dann nur die Plays, <see cref="SourceExternalIds"/> leer.
/// </summary>
public sealed record UserExportItem(
    ItemKind? Kind,
    IReadOnlyDictionary<string, string>? ExternalIds,
    JsonObject? Show,
    int? Season,
    int? Episode,
    string? Title,
    int? Year,
    bool Matchable,
    bool? Watched,
    DateTimeOffset? WatchedChangedAt,
    long? PositionTicks,
    int? Rating,
    bool? Favorite,
    JsonObject? SourceExternalIds,
    ImportedSourceState? SourceState,
    IReadOnlyList<UserExportPlay> Plays,
    DateTimeOffset? WatchlistAddedAt = null);

public sealed record UserExportUser(string Name, string? Locale);

/// <summary>
/// Datenexport im Format aus IMPORT „Datei-Format“ (<c>formatVersion</c> 1). <see cref="Devices"/>, <see cref="Sessions"/>
/// und <see cref="SecurityAudit"/> nur bei <see cref="UserExportScope.Full"/> (Auskunft, nie importiert). Nie Pfade, nie
/// andere User. <see cref="Parts"/>: Beiträge der Module über <c>Data/Export/IUserExportPart</c> auf oberster Ebene
/// (D101), mindestens <c>keeps</c> (bis M4 leer).
/// </summary>
public sealed record UserExport(
    int FormatVersion,
    DateTimeOffset ExportedAt,
    UserExportUser User,
    IReadOnlyList<UserExportItem> Items,
    IReadOnlyList<JsonObject>? Devices,
    IReadOnlyList<JsonObject>? Sessions,
    IReadOnlyList<JsonObject>? SecurityAudit)
{
    /// <summary>Schlüssel, den der Export ohne Teil selbst schreibt (<c>formatVersion</c> 1).</summary>
    public const string KeepsKey = "keeps";

    /// <remarks><c>JsonObject</c> als Extension-Data schrieb hier ungültiges JSON (Objekt ohne Namen), deshalb Elemente.</remarks>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement> Parts { get; init; } = new(StringComparer.Ordinal);
}
