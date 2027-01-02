namespace Snugshelf.Import.SelfImport;

/// <summary>
/// Error codes the source-neutral self-import and run code raise for every source, texts under <c>errors.import.*</c> in
/// <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>. Jobs and run reports stored before D181 hold <c>plex.*</c> codes,
/// whose texts stay there under <c>errors.plex.*</c>.
/// </summary>
public static class SelfImportErrors
{
    /// <summary>The self-import job found no sign-in token (restart, expired after 15 minutes, or already used).</summary>
    public const string SignInExpired = "import.sign_in_expired";

    /// <summary>Playlists, watched state or ratings asked for a server that is no configured import source.</summary>
    public const string ServerNotConfigured = "import.server_not_configured";

    /// <summary>The signed-in account is mapped to another Snugshelf user on that source.</summary>
    public const string AccountMappedElsewhere = "import.account_mapped_elsewhere";

    /// <summary>An admin mapped the signed-in account to skip on that source (D155 (h)).</summary>
    public const string AccountSkipped = "import.account_skipped";

    /// <summary>The configured server does not list the signed-in account.</summary>
    public const string AccountNotOnServer = "import.account_not_on_server";

    /// <summary>Unknown or foreign PIN or sign-in session.</summary>
    public const string SignInNotFound = "import.sign_in_not_found";
}
