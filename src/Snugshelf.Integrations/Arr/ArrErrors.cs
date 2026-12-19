using Snugshelf.Core.Integrations;

namespace Snugshelf.Integrations.Arr;

/// <summary>Fehlercodes rund um *arr-Instanzen (API-<c>code</c> bzw. <see cref="ArrTestResult.Code"/>).</summary>
public static class ArrErrors
{
    public const string NotFound = "arr.not_found";
    public const string NameInvalid = "arr.name_invalid";
    public const string KindInvalid = "arr.kind_invalid";
    public const string UrlInvalid = "arr.url_invalid";
    public const string ApiKeyRequired = "arr.api_key_required";
    public const string PathMappingInvalid = "arr.path_mapping_invalid";

    // Request targets (D145).
    public const string TargetNotFound = "arr.target_not_found";
    public const string TargetNameInvalid = "arr.target_name_invalid";
    public const string TargetNameTaken = "arr.target_name_taken";
    public const string TargetProfileInvalid = "arr.target_profile_invalid";
    public const string TargetRootInvalid = "arr.target_root_invalid";
    public const string TargetTagInvalid = "arr.target_tag_invalid";

    /// <summary>A field that does not fit the instance kind (Sonarr fields on Radarr and the other way round).</summary>
    public const string TargetFieldInvalid = "arr.target_field_invalid";

    /// <summary>Another request saved a default of the same kind and quality at the same time, 409.</summary>
    public const string TargetConflict = "arr.target_conflict";

    /// <summary>Warning in the target view: the mapped root folder lies under no library folder.</summary>
    public const string TargetRootOutsideLibraries = "arr.target_root_outside_libraries";

    /// <summary>See <see cref="ArrInstanceCodes.InstanceBusy"/>.</summary>
    public const string InstanceBusy = ArrInstanceCodes.InstanceBusy;

    /// <summary>Offene Unmonitor-Pflichten der Lösch-Regeln (<c>ExternalPendingAction</c>, D106 (3), Re-Review R-M4), 409.</summary>
    public const string UnmonitorPending = "arr.unmonitor_pending";

    // Verbindungstest und Abrufe.
    public const string Unreachable = "arr.unreachable";
    public const string Unauthorized = "arr.unauthorized";
    public const string BadResponse = "arr.bad_response";
    public const string KindMismatch = "arr.kind_mismatch";

    /// <summary>Film, Serie oder Episode ist der Instanz unbekannt (HTTP 404 bzw. kein Treffer, <c>IArrClient</c>).</summary>
    public const string EntryNotFound = ArrCallCodes.EntryNotFound;

    /// <summary>Der gespeicherte API-Key lässt sich nicht entschlüsseln (Key-Ring verloren): neu eingeben.</summary>
    public const string ApiKeyUnreadable = "arr.api_key_unreadable";

    /// <summary>
    /// Stale <c>version</c> of a request target, 409. The same code as <c>ItemService.ConflictCode</c> (Metadata), which
    /// Integrations may not reference.
    /// </summary>
    public const string VersionConflict = "item.conflict";
}
