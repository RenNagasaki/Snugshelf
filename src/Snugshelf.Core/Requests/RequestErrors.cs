namespace Snugshelf.Core.Requests;

/// <summary>Error and notice codes of the requests (D146). The generic HTTP codes <c>request.*</c> stay in the host.</summary>
public static class RequestErrors
{
    public const string NotFound = "media_request.not_found";
    public const string Forbidden = "media_request.forbidden";
    public const string AdvancedForbidden = "media_request.advanced_forbidden";

    /// <summary>The request sets advanced fields but the backend of its service has no advanced options.</summary>
    public const string AdvancedUnsupported = "media_request.advanced_unsupported";
    public const string QuotaExceeded = "media_request.quota_exceeded";
    public const string SeasonInvalid = "media_request.season_invalid";
    public const string NoTvdb = "media_request.no_tvdb";
    public const string NoTarget = "media_request.no_target";
    public const string TargetInvalid = "media_request.target_invalid";
    public const string Duplicate = "media_request.duplicate";
    public const string AlreadyAvailable = "media_request.already_available";
    public const string InvalidState = "media_request.invalid_state";
    public const string ArrUnreachable = "media_request.arr_unreachable";
    public const string ArrRefused = "media_request.arr_refused";
    public const string SeasonUnknown = "media_request.season_unknown";
    public const string ArrEntryGone = "media_request.arr_entry_gone";
    public const string ArrInstanceGone = "media_request.arr_instance_gone";

    /// <summary>
    /// Final failure of a sent request whose service an addon data deletion removed: the sync skips it, approve and retry
    /// answer it as a 409 before any other check.
    /// </summary>
    public const string DataDeleted = "addon.data_deleted";

    /// <summary>
    /// Stale <c>version</c> of a request or a moved request target, 409. The same code as <c>ItemService.ConflictCode</c>
    /// (Metadata), which Integrations may not reference.
    /// </summary>
    public const string VersionConflict = "item.conflict";

    /// <summary>Admin notice code of a request that failed to send (scope = request id).</summary>
    public const string SendFailedNotice = "media_request.send_failed";

    /// <summary>User API codes of the request rights.</summary>
    public const string QuotaInvalid = "user.quota_invalid";
    public const string GuestNoRequests = "user.guest_no_requests";

    public static IReadOnlyList<string> All { get; } =
    [
        NotFound, Forbidden, AdvancedForbidden, AdvancedUnsupported, QuotaExceeded, SeasonInvalid, NoTvdb, NoTarget, TargetInvalid, Duplicate,
        AlreadyAvailable, InvalidState, ArrUnreachable, ArrRefused, SeasonUnknown, ArrEntryGone, ArrInstanceGone, DataDeleted,
    ];

    /// <summary>Codes a request can carry as <see cref="Entities.MediaRequest.FailureCode"/>.</summary>
    public static IReadOnlyList<string> Failures { get; } = [ArrUnreachable, ArrRefused, SeasonUnknown, ArrEntryGone, ArrInstanceGone, DataDeleted];
}
