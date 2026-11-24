namespace Snugshelf.Import;

/// <summary>
/// Fehlercodes des Imports (IMPORT.md, D44, D46, D49), Texte in <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>
/// (Welle 0). Pläne nutzen diese Konstanten, statt eigene zu erfinden.
/// </summary>
public static class ImportErrors
{
    public const string SourceNotFound = "import.source_not_found";
    public const string SourceTypeUnknown = "import.source_type_unknown";
    public const string SourceUnreachable = "import.source_unreachable";
    public const string SourceExists = "import.source_exists";
    public const string SourceArchived = "import.source_archived";
    public const string SourceArchivedReadonly = "import.source_archived_readonly";
    public const string SourceNotArchived = "import.source_not_archived";
    public const string SourceInstanceMismatch = "import.source_instance_mismatch";
    public const string SourceLibraryMapped = "import.source_library_mapped";
    public const string RunActive = "import.run_active";
    public const string RunNotFound = "import.run_not_found";
    public const string ScanWaitExpired = "import.scan_wait_expired";
    public const string BaselineNotEligible = "import.baseline_not_eligible";
    public const string KindMismatch = "import.kind_mismatch";
    public const string ItemNotFound = "import.item_not_found";
    public const string ItemNotEligible = "import.item_not_eligible";
    public const string MatchNotManual = "import.match_not_manual";
    public const string BatchTooLarge = "import.batch_too_large";
    public const string BatchDuplicate = "import.batch_duplicate";
}
