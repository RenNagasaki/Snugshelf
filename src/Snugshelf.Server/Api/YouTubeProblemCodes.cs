namespace Snugshelf.Server.Api.YouTube;

/// <summary>
/// The problem codes of the YouTube operations whose texts the server keeps: the addon answers them, and a code with a
/// core text stays without prefix (D176 (5)).
/// </summary>
public static class YouTubeProblemCodes
{
    public const string NotLinked = "youtube.not_linked";
    public const string NeedsRelink = "youtube.needs_relink";
    public const string Busy = "youtube.busy";
    public const string QuotaExceeded = "youtube.quota_exceeded";
    public const string Unreachable = "youtube.unreachable";
    public const string NotSubscribed = "youtube.not_subscribed";
    public const string PlaylistNotFound = "youtube.playlist_not_found";
    public const string VideoNotFound = "youtube.video_not_found";
    public const string SourceInvalid = "youtube.source_invalid";
    public const string SourceNotFound = "youtube.source_not_found";
    public const string StateInvalid = "youtube.state_invalid";
    public const string CursorInvalid = "youtube.cursor_invalid";
    public const string SettingsInvalid = "youtube.settings_invalid";
    public const string OAuthNotConfigured = "youtube.oauth_not_configured";

    /// <summary>Only a <c>linkError</c> of the account page, never a problem, so it has no text here.</summary>
    public const string OAuthFailed = "youtube.oauth_failed";

    public static readonly IReadOnlyList<string> All =
    [
        NotLinked, NeedsRelink, Busy, QuotaExceeded, Unreachable, NotSubscribed, PlaylistNotFound, VideoNotFound,
        SourceInvalid, SourceNotFound, StateInvalid, CursorInvalid, SettingsInvalid, OAuthNotConfigured,
    ];

    /// <summary>The text keys the addon reaches with a variant of a code.</summary>
    public static readonly IReadOnlyList<string> VariantTextKeys =
    [
        "problems.youtube.cursor_invalid.limit",
        "problems.youtube.settings_invalid.length",
        "problems.youtube.state_invalid.bell",
        "problems.youtube.state_invalid.position",
        "problems.youtube.unreachable.google",
    ];
}
