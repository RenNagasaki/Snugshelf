namespace Snugshelf.Server.Localization;

/// <summary>
/// Core problem texts (<c>problems.json</c>, D173): the default texts <c>problems.&lt;code&gt;</c>, the generic
/// <c>problems.http</c> and the site keys <c>problems.&lt;code&gt;.&lt;variant&gt;</c>. Sites outside the server use the literal.
/// </summary>
public static partial class TextKeys
{
    public const string ProblemRequestInvalid = "problems.request.invalid";
    public const string ProblemAuthUnauthorized = "problems.auth.unauthorized";
    public const string ProblemAuthForbidden = "problems.auth.forbidden";
    public const string ProblemRequestNotFound = "problems.request.not_found";
    public const string ProblemRequestMethodNotAllowed = "problems.request.method_not_allowed";
    public const string ProblemRequestNotAcceptable = "problems.request.not_acceptable";
    public const string ProblemRequestConflict = "problems.request.conflict";
    public const string ProblemRequestTooLarge = "problems.request.too_large";
    public const string ProblemRequestUnsupportedMediaType = "problems.request.unsupported_media_type";
    public const string ProblemRequestNotImplemented = "problems.request.not_implemented";
    public const string ProblemRequestRateLimited = "problems.request.rate_limited";
    public const string ProblemRequestRateLimitedRetryAfter = "problems.request.rate_limited.retry_after";
    public const string ProblemAuthTooManyAttempts = "problems.auth.too_many_attempts";
    public const string ProblemAuthAdminNetworkDenied = "problems.auth.admin_network_denied";
    public const string ProblemAuthTokenRevoked = "problems.auth.token_revoked";
    public const string ProblemAuthTokenExpired = "problems.auth.token_expired";
    public const string ProblemAuthInvalidCredentials = "problems.auth.invalid_credentials";
    public const string ProblemAuthUserDisabled = "problems.auth.user_disabled";
    public const string ProblemAuthRefreshRevoked = "problems.auth.refresh_revoked";
    public const string ProblemAuthRefreshRetryUnavailable = "problems.auth.refresh_retry_unavailable";
    public const string ProblemAuthPasswordInvalid = "problems.auth.password_invalid";
    public const string ProblemUserNameInvalid = "problems.user.name_invalid";
    public const string ProblemUserNameTaken = "problems.user.name_taken";
    public const string ProblemUserNotFound = "problems.user.not_found";
    public const string ProblemUserLastAdmin = "problems.user.last_admin";
    public const string ProblemUserSelfLockout = "problems.user.self_lockout";
    public const string ProblemAuthCodeInvalid = "problems.auth.code_invalid";
    public const string ProblemSetupTokenInvalid = "problems.setup.token_invalid";
    public const string ProblemSetupCompleted = "problems.setup.completed";
    public const string ProblemAuthApiKeyInvalid = "problems.auth.api_key_invalid";
    public const string ProblemAuthApiKeyForbidden = "problems.auth.api_key_forbidden";
    public const string ProblemAuthDeviceCodePending = "problems.auth.device_code_pending";
    public const string ProblemAuthDeviceCodeSlowDown = "problems.auth.device_code_slow_down";
    public const string ProblemAuthDeviceCodeDenied = "problems.auth.device_code_denied";
    public const string ProblemAuthDeviceCodeInvalid = "problems.auth.device_code_invalid";
    public const string ProblemApikeyLimitReached = "problems.apikey.limit_reached";
    public const string ProblemDeviceNotFound = "problems.device.not_found";
    public const string ProblemServerInternalError = "problems.server.internal_error";
    public const string ProblemServerUnavailable = "problems.server.unavailable";
    public const string ProblemServerUnavailableShuttingDown = "problems.server.unavailable.shutting_down";
    public const string ProblemHttp = "problems.http";
    public const string ProblemItemSettingInvalid = "problems.item.setting_invalid";
    public const string ProblemItemSettingInvalidLanguageTag = "problems.item.setting_invalid.language_tag";
    public const string ProblemItemSettingInvalidFileNumberingShowsOnly = "problems.item.setting_invalid.file_numbering_shows_only";
    public const string ProblemItemSettingInvalidFileNumberingPair = "problems.item.setting_invalid.file_numbering_pair";
    public const string ProblemItemSettingInvalidEpisodeOrderingShowsOnly = "problems.item.setting_invalid.episode_ordering_shows_only";
    public const string ProblemLibrarySettingsInvalid = "problems.library.settings_invalid";
    public const string ProblemLibrarySettingsInvalidProvidersNotList = "problems.library.settings_invalid.providers_not_list";
    public const string ProblemLibrarySettingsInvalidProviderTwice = "problems.library.settings_invalid.provider_twice";
    public const string ProblemLibrarySettingsInvalidProviderUnknown = "problems.library.settings_invalid.provider_unknown";
    public const string ProblemLibrarySettingsInvalidProviderWrongType = "problems.library.settings_invalid.provider_wrong_type";
    public const string ProblemItemOrderingUnavailable = "problems.item.ordering_unavailable";
    public const string ProblemItemOrderingUnavailableChoices = "problems.item.ordering_unavailable.choices";
}
