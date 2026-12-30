namespace Snugshelf.Addons.Arr;

/// <summary>
/// The codes of the *arr operations (<c>arr.*</c>, a stable API; the host keeps them without the addon prefix) and of failed
/// *arr calls (<see cref="ArrApiException.Code"/>).
/// </summary>
internal static class ArrErrors
{
    public const string NotFound = "arr.not_found";
    public const string NameInvalid = "arr.name_invalid";
    public const string KindInvalid = "arr.kind_invalid";
    public const string UrlInvalid = "arr.url_invalid";
    public const string ApiKeyRequired = "arr.api_key_required";
    public const string PathMappingInvalid = "arr.path_mapping_invalid";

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

    /// <summary>A deletion through the instance is executing (D145), 409.</summary>
    public const string InstanceBusy = "arr.instance_busy";

    /// <summary>Open unmonitor duties of the deletion rules (D106 (3)), 409.</summary>
    public const string UnmonitorPending = "arr.unmonitor_pending";

    public const string Unreachable = "arr.unreachable";
    public const string Unauthorized = "arr.unauthorized";
    public const string BadResponse = "arr.bad_response";
    public const string KindMismatch = "arr.kind_mismatch";

    /// <summary>The instance does not know the movie, series, season, episode or file (HTTP 404 or no match).</summary>
    public const string EntryNotFound = "arr.entry_not_found";

    /// <summary>The stored API key cannot be decrypted (key ring lost) or is missing: enter it again.</summary>
    public const string ApiKeyUnreadable = "arr.api_key_unreadable";

    /// <summary>A stale <c>version</c> of a request target, 409.</summary>
    public const string VersionConflict = "item.conflict";

    /// <summary>A refused request override; a local code the host prefixes with the addon id.</summary>
    public const string OverridesInvalid = "overrides_invalid";
}
