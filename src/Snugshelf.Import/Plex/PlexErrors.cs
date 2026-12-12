namespace Snugshelf.Import.Plex;

/// <summary>
/// Error codes of the Plex self-import and the plex.tv calls (D155 (h), (p)), texts under <c>errors.plex.*</c> in
/// <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>.
/// </summary>
public static class PlexErrors
{
    /// <summary>plex.tv or a Plex service kept answering 429 after the backoff.</summary>
    public const string RateLimited = "plex.rate_limited";

    /// <summary>The self-import job found no Plex token (restart, expired after 15 minutes, or already used).</summary>
    public const string TokenExpired = "plex.token_expired";

    /// <summary>Playlists, watched state or ratings asked for a server that is no configured import source.</summary>
    public const string ServerNotConfigured = "plex.server_not_configured";

    /// <summary>The signed-in Plex account is mapped to another Snugshelf user on that source.</summary>
    public const string AccountMappedElsewhere = "plex.account_mapped_elsewhere";

    /// <summary>An admin mapped the signed-in Plex account to skip on that source (D155 (h)).</summary>
    public const string AccountSkipped = "plex.account_skipped";

    /// <summary>The configured server does not list the signed-in Plex account.</summary>
    public const string AccountNotOnServer = "plex.account_not_on_server";

    /// <summary>Unknown or foreign PIN or sign-in session.</summary>
    public const string SessionNotFound = "plex.session_not_found";

    public static IReadOnlyList<string> All { get; } =
        [RateLimited, TokenExpired, ServerNotConfigured, AccountMappedElsewhere, AccountSkipped, AccountNotOnServer, SessionNotFound];
}
