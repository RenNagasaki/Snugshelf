namespace Snugshelf.Import;

/// <summary>
/// Fehlercodes des Imports (IMPORT.md, D44, D46, D49), Texte in <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>
/// (Welle 0, ergänzt in Welle 0b). Pläne nutzen diese Konstanten, statt eigene zu erfinden. Braucht ein Server-Plan einen
/// neuen Code, ist das ein Befund für den Nachzug: Texte schreibt nie ein Server-Plan (sie liegen beim Bereich <c>import</c>).
/// <see cref="SourceUnauthorized"/>: Quelle erreichbar, lehnt das Token ab (Plex 401). <see cref="TokenRequired"/>:
/// Reaktivieren ohne Token, obwohl die Token-Datei nicht greift (IMPORT „Reaktivieren“). <see cref="ScheduleInvalid"/>:
/// <c>Schedule</c> besteht <c>CronPlan.TryParse</c> nicht.
/// </summary>
public static class ImportErrors
{
    public const string SourceNotFound = "import.source_not_found";
    public const string SourceTypeUnknown = "import.source_type_unknown";
    public const string SourceUnreachable = "import.source_unreachable";
    public const string SourceUnauthorized = "import.source_unauthorized";
    public const string SourceExists = "import.source_exists";
    public const string SourceArchived = "import.source_archived";
    public const string SourceArchivedReadonly = "import.source_archived_readonly";
    public const string SourceNotArchived = "import.source_not_archived";
    public const string SourceInstanceMismatch = "import.source_instance_mismatch";
    public const string SourceLibraryMapped = "import.source_library_mapped";
    public const string TokenRequired = "import.token_required";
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
}
