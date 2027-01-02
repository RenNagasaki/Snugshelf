namespace Snugshelf.Import;

/// <summary>
/// Fehlercodes des Imports (IMPORT.md, D44, D46, D49), Texte in <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>
/// (Welle 0, ergänzt in Welle 0b). Pläne nutzen diese Konstanten, statt eigene zu erfinden. Braucht ein Server-Plan einen
/// neuen Code, ist das ein Befund für den Nachzug: Texte schreibt nie ein Server-Plan (sie liegen beim Bereich <c>import</c>).
/// <see cref="SourceUnauthorized"/>: Quelle erreichbar, lehnt das Token ab (Plex 401). <see cref="TokenRequired"/>:
/// Reaktivieren ohne Token, obwohl die Token-Datei nicht greift (IMPORT „Reaktivieren“). <see cref="ScheduleInvalid"/>:
/// <c>Schedule</c> besteht <c>CronPlan.TryParse</c> nicht. <see cref="SourceBadResponse"/>: Quelle erreichbar, die Antwort
/// ist aber kein erwartetes Format oder ein HTTP-Fehler außer 401/403 (wie <c>arr.bad_response</c>, D99).
/// <see cref="NameInvalid"/>, <see cref="UrlInvalid"/>, <see cref="PathMappingInvalid"/>: Eingabefehler der Quelle (D99),
/// übrige Eingabefehler bleiben <c>request.invalid</c>.
/// </summary>
public static class ImportErrors
{
    public const string SourceNotFound = "import.source_not_found";
    public const string SourceTypeUnknown = "import.source_type_unknown";
    public const string SourceUnreachable = "import.source_unreachable";
    public const string SourceUnauthorized = "import.source_unauthorized";
    public const string SourceBadResponse = "import.source_bad_response";

    /// <summary>The source still refuses for too many requests after waiting (<c>ImportFailureReason.RateLimited</c>, D181).</summary>
    public const string SourceRateLimited = "import.source_rate_limited";

    public const string SourceExists = "import.source_exists";
    public const string SourceArchived = "import.source_archived";
    public const string SourceArchivedReadonly = "import.source_archived_readonly";
    public const string SourceNotArchived = "import.source_not_archived";
    public const string SourceInstanceMismatch = "import.source_instance_mismatch";
    public const string SourceLibraryMapped = "import.source_library_mapped";
    public const string TokenRequired = "import.token_required";
    public const string NameInvalid = "import.name_invalid";
    public const string UrlInvalid = "import.url_invalid";
    public const string PathMappingInvalid = "import.path_mapping_invalid";
    public const string RunActive = "import.run_active";
    public const string RunNotFound = "import.run_not_found";
    public const string ScanWaitExpired = "import.scan_wait_expired";
    public const string ScheduleInvalid = "import.schedule_invalid";
    public const string BaselineNotEligible = "import.baseline_not_eligible";
    public const string KindMismatch = "import.kind_mismatch";
    public const string ItemNotFound = "import.item_not_found";
    public const string ItemNotEligible = "import.item_not_eligible";
    public const string MatchNotManual = "import.match_not_manual";
    public const string BatchTooLarge = "import.batch_too_large";
    public const string BatchDuplicate = "import.batch_duplicate";

    /// <summary>Sammel-Route: mindestens ein Eintrag ungültig, nichts angewandt (Fehler je Eintrag in <c>errors</c>).</summary>
    public const string BatchInvalid = "import.batch_invalid";

    /// <summary>Unbekanntes Quell-Item oder eines einer anderen Quelle (404).</summary>
    public const string SourceItemNotFound = "import.source_item_not_found";

    /// <summary><c>import-rematch</c>: Zuordnungen, die die erneute Prüfung im Job nicht bestanden, Gründe in der Meldung.</summary>
    public const string AssignmentsSkipped = "import.assignments_skipped";

    /// <summary>"Invite as new user": the source does not report the account (404).</summary>
    public const string AccountNotFound = "import.account_not_found";

    /// <summary>"Invite as new user": the account is already mapped to a user (409).</summary>
    public const string AccountMapped = "import.account_mapped";

    /// <summary>
    /// An addon import source failed: an exception, the time limit or an invalid returned value (decision 13 of plan
    /// <c>m8-ext-import-feeds</c>). The run fails like an unreachable source.
    /// </summary>
    public const string SourceFailed = "import.source_failed";

    /// <summary>
    /// A stored source whose type has no available handler now (409, ADDONS.md 9.2: its addon is disabled or gone, also
    /// after a restart); creating a source with a type never registered stays <see cref="SourceTypeUnknown"/> (D171).
    /// </summary>
    public const string SourceTypeUnavailable = "import.source_type_unavailable";
}
