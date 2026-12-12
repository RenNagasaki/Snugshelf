namespace Snugshelf.Integrations.YouTube;

/// <summary>Error and notice codes of the YouTube library (D155 (i)); texts under <c>errors.youtube.*</c> in <c>youtube.json</c>.</summary>
public static class YouTubeErrors
{
    public const string LibraryNotFound = "library.not_found";
    public const string ChannelInvalid = "youtube.channel_invalid";
    public const string HandleNeedsKey = "youtube.handle_needs_key";
    public const string ChannelNotFound = "youtube.channel_not_found";
    public const string Unreachable = "youtube.unreachable";
    public const string ApiKeyRejected = "youtube.api_key_rejected";
    public const string FollowLimit = "youtube.follow_limit";
    public const string NotFollowing = "youtube.not_following";
    public const string VideoNotFound = "youtube.video_not_found";
    public const string StateInvalid = "youtube.state_invalid";
    public const string CursorInvalid = "youtube.cursor_invalid";
    public const string SettingsInvalid = "youtube.settings_invalid";
    public const string OAuthNotConfigured = "youtube.oauth_not_configured";
    public const string OAuthStateInvalid = "youtube.oauth_state_invalid";
    public const string OAuthDenied = "youtube.oauth_denied";
    public const string OAuthFailed = "youtube.oauth_failed";
    public const string ImportNotFound = "youtube.import_not_found";

    /// <summary>Admin notice: a channel feed answered 404 or unreadable XML three times in a row.</summary>
    public const string FeedFailedNotice = "youtube.feed_failed";
}

/// <summary>Outcome of a YouTube operation: a value, or an HTTP status with a code from <see cref="YouTubeErrors"/>.</summary>
public sealed record YouTubeResult<T>(T? Value, int Status, string? Code, string? Message)
{
    public bool IsOk => Code is null;

    public static YouTubeResult<T> Ok(T value) => new(value, 200, null, null);

    public static YouTubeResult<T> Fail(int status, string code, string message) => new(default, status, code, message);
}
