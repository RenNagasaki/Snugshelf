using Snugshelf.Core.Problems;

namespace Snugshelf.Integrations.YouTube;

/// <summary>Error, reason and notice codes of the YouTube library (D155 (i), D164); texts under <c>errors.youtube.*</c> in <c>youtube.json</c>.</summary>
public static class YouTubeErrors
{
    public const string LibraryNotFound = "library.not_found";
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
    public const string OAuthStateInvalid = "youtube.oauth_state_invalid";
    public const string OAuthDenied = "youtube.oauth_denied";
    public const string OAuthFailed = "youtube.oauth_failed";

    /// <summary>Relink reason: Google answered <c>invalid_grant</c> (token revoked, expired or the password changed).</summary>
    public const string GrantRevoked = "youtube.grant_revoked";

    /// <summary>Relink reason: Google answered <c>invalid_client</c> (client deleted or the secret wrong).</summary>
    public const string ClientInvalid = "youtube.client_invalid";

    /// <summary>Relink reason: Google answered <c>unauthorized_client</c>.</summary>
    public const string ClientUnauthorized = "youtube.client_unauthorized";

    /// <summary>Relink reason: the stored refresh token cannot be decrypted (key ring changed).</summary>
    public const string TokenUnreadable = "youtube.token_unreadable";

    /// <summary>Relink reason: the admin stored another OAuth client id.</summary>
    public const string ClientChanged = "youtube.client_changed";

    /// <summary>Every reason a link can carry in <c>needs-relink</c>.</summary>
    public static IReadOnlyList<string> RelinkReasons { get; } = [GrantRevoked, ClientInvalid, ClientUnauthorized, TokenUnreadable, ClientChanged, OAuthNotConfigured];
}

/// <summary>
/// Outcome of a YouTube operation: a value, or an HTTP status with a code from <see cref="YouTubeErrors"/>; <see cref="Message"/>
/// is the English <c>title</c>, <see cref="Text"/> the server text of the site (D173, default <c>problems.&lt;code&gt;</c> when null).
/// </summary>
public sealed record YouTubeResult<T>(T? Value, int Status, string? Code, string? Message, ProblemText? Text = null,
    IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public bool IsOk => Code is null;

    public static YouTubeResult<T> Ok(T value) => new(value, 200, null, null);

    public static YouTubeResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static YouTubeResult<T> Fail(int status, string code, string message, ProblemText? text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, message, text, fields);

    public YouTubeResult<TOther> As<TOther>() => new(default, Status, Code, Message, Text, Fields);
}
