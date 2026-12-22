using Snugshelf.Import.SelfImport;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Error codes of the Plex self-import and the plex.tv calls (D155 (h), (p)), texts under <c>errors.plex.*</c> in
/// <c>web/src/i18n/locales/&lt;lang&gt;/import.json</c>. The values live in <see cref="SelfImportErrors"/> (decision 18),
/// which generic code uses.
/// </summary>
public static class PlexErrors
{
    /// <inheritdoc cref="SelfImportErrors.RateLimited"/>
    public const string RateLimited = SelfImportErrors.RateLimited;

    /// <inheritdoc cref="SelfImportErrors.TokenExpired"/>
    public const string TokenExpired = SelfImportErrors.TokenExpired;

    /// <inheritdoc cref="SelfImportErrors.ServerNotConfigured"/>
    public const string ServerNotConfigured = SelfImportErrors.ServerNotConfigured;

    /// <inheritdoc cref="SelfImportErrors.AccountMappedElsewhere"/>
    public const string AccountMappedElsewhere = SelfImportErrors.AccountMappedElsewhere;

    /// <inheritdoc cref="SelfImportErrors.AccountSkipped"/>
    public const string AccountSkipped = SelfImportErrors.AccountSkipped;

    /// <inheritdoc cref="SelfImportErrors.AccountNotOnServer"/>
    public const string AccountNotOnServer = SelfImportErrors.AccountNotOnServer;

    /// <inheritdoc cref="SelfImportErrors.SessionNotFound"/>
    public const string SessionNotFound = SelfImportErrors.SessionNotFound;

    public static IReadOnlyList<string> All { get; } =
        [RateLimited, TokenExpired, ServerNotConfigured, AccountMappedElsewhere, AccountSkipped, AccountNotOnServer, SessionNotFound];
}
