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

    /// <summary>Löschen, solange Bibliotheken auf die Instanz zeigen (Review E-10, D12: kein stiller Wegfall von *arr).</summary>
    public const string InUse = "arr.instance_in_use";

    /// <summary>Offene Unmonitor-Pflichten der Lösch-Regeln (<c>ArrUnmonitorPending</c>, D106 (3), Re-Review R-M4), 409.</summary>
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
}
