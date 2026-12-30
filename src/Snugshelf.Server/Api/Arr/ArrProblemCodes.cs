namespace Snugshelf.Server.Api.Arr;

/// <summary>
/// The problem codes of the *arr operations whose texts the server keeps: the addon answers them (the two webhook codes the
/// host itself), and a code with a core text stays without prefix (D176 (5)).
/// </summary>
public static class ArrProblemCodes
{
    public const string NotFound = "arr.not_found";
    public const string NameInvalid = "arr.name_invalid";
    public const string KindInvalid = "arr.kind_invalid";
    public const string UrlInvalid = "arr.url_invalid";
    public const string ApiKeyRequired = "arr.api_key_required";
    public const string ApiKeyUnreadable = "arr.api_key_unreadable";
    public const string PathMappingInvalid = "arr.path_mapping_invalid";
    public const string InstanceBusy = "arr.instance_busy";
    public const string UnmonitorPending = "arr.unmonitor_pending";
    public const string TargetNotFound = "arr.target_not_found";
    public const string TargetNameInvalid = "arr.target_name_invalid";
    public const string TargetNameTaken = "arr.target_name_taken";
    public const string TargetProfileInvalid = "arr.target_profile_invalid";
    public const string TargetRootInvalid = "arr.target_root_invalid";
    public const string TargetTagInvalid = "arr.target_tag_invalid";
    public const string TargetFieldInvalid = "arr.target_field_invalid";
    public const string TargetConflict = "arr.target_conflict";
    public const string Unreachable = "arr.unreachable";
    public const string Unauthorized = "arr.unauthorized";
    public const string BadResponse = "arr.bad_response";
    public const string WebhookUnauthorized = "arr.webhook_unauthorized";
    public const string WebhookPayloadInvalid = "arr.webhook_payload_invalid";

    /// <summary>Only a warning of a request target, never a problem, so it has no text here.</summary>
    public const string TargetRootOutsideLibraries = "arr.target_root_outside_libraries";

    /// <summary>Only the error of a deletion candidate, never a problem, so it has no text here.</summary>
    public const string EntryNotFound = "arr.entry_not_found";

    public const string WebhookNotJsonText = "problems.arr.webhook_payload_invalid.not_json";
    public const string WebhookTooLargeText = "problems.arr.webhook_payload_invalid.too_large";

    public static readonly IReadOnlyList<string> All =
    [
        NotFound, NameInvalid, KindInvalid, UrlInvalid, ApiKeyRequired, ApiKeyUnreadable, PathMappingInvalid, InstanceBusy,
        UnmonitorPending, TargetNotFound, TargetNameInvalid, TargetNameTaken, TargetProfileInvalid, TargetRootInvalid,
        TargetTagInvalid, TargetFieldInvalid, TargetConflict, Unreachable, Unauthorized, BadResponse, WebhookUnauthorized,
        WebhookPayloadInvalid,
    ];

    /// <summary>The text keys reached with a variant of a code.</summary>
    public static readonly IReadOnlyList<string> VariantTextKeys =
    [
        "problems.arr.api_key_required.too_long",
        "problems.arr.kind_invalid.fixed",
        "problems.arr.name_invalid.length",
        "problems.arr.path_mapping_invalid.admin_duplicate",
        "problems.arr.path_mapping_invalid.too_long",
        "problems.arr.path_mapping_invalid.too_many",
        "problems.arr.target_field_invalid.movie_fields",
        "problems.arr.target_field_invalid.series_fields",
        "problems.arr.target_field_invalid.unknown_value",
        "problems.arr.target_field_invalid.version_required",
        "problems.arr.target_name_invalid.length",
        "problems.arr.target_profile_invalid.required",
        "problems.arr.target_root_invalid.required",
        "problems.arr.unmonitor_pending.count",
        WebhookNotJsonText,
        WebhookTooLargeText,
    ];
}
