namespace Snugshelf.Addons.Abstractions.Imports;

/// <summary>
/// An import source (contract 1.6.0, ADDONS.md 1.1): reads accounts, library items and watch states of an external media
/// server for the watch history import. Registered with <c>IAddonBuilder.AddImportSource</c> under a name
/// (<see cref="ImportRules.SourceNamePattern"/>), listed in the manifest's <c>contributes.importSources</c>, label
/// <c>importSources.&lt;name&gt;</c> in <c>en</c>; stored and addressed as type <c>&lt;addonId&gt;:&lt;name&gt;</c>.
/// Read-only towards the source. Matching, merging, runs, schedules, locks and the history sync before deletions stay
/// in the host (the sync builds on <see cref="GetStatesAsync"/>).
/// <para>Optional capabilities are registered next to it under the same name: <see cref="IImportWatchlists"/>,
/// <see cref="IImportAccountProfiles"/>, <see cref="IImportSelfImport"/>.</para>
/// <para>Calls run in a scope per call with a time limit, longer where only a job waits (since contract 1.11.0): 2 min for a
/// test, for each step of the accounts and for the active sessions, 15 min for each step of the items and states. An exception, the time limit or an invalid returned value (a key, kind, platform or title outside
/// <see cref="ImportRules"/>) counts as a failed addon call: the run fails like an unreachable source and the host raises
/// <c>addon.handler_failed</c>. Report an outage of the source itself with <see cref="ImportSourceUnavailableException"/>.</para>
/// </summary>
public interface IImportSource
{
    Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken);

    IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, CancellationToken cancellationToken);

    IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken);

    /// <summary>
    /// The states of an account. <paramref name="account"/> always comes from <see cref="GetAccountsAsync"/> of the same
    /// connection in the same run. Credentials per account stay in memory only (a short-lived cache per connection), never
    /// in <see cref="ImportAccount"/> and never in a log. Do not rely on an earlier <see cref="GetItemsAsync"/> (the history
    /// sync calls this alone after a restart): fetch any mapping of own ids to <see cref="ImportState.SourceItemKey"/> you
    /// need yourself, and throw <see cref="ImportSourceUnavailableException"/> when you cannot, never return fewer plays silently.
    /// </summary>
    IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query, CancellationToken cancellationToken);

    /// <summary>Running plays of the source; the default <c>null</c> means the source does not support it.</summary>
    Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImportActivity>?>(null);
}

/// <summary>
/// Optional capability of an import source (<c>IAddonBuilder.AddImportWatchlists</c>, same name as the source): the
/// watchlist of an account of a configured source, read by a job. Each call is limited to 15 min.
/// </summary>
public interface IImportWatchlists
{
    Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability of an import source (<c>IAddonBuilder.AddImportAccountProfiles</c>, same name as the source):
/// profile and picture of an account for "invite as new user". A profile call is limited to 15 s, a picture download to 10 s.
/// </summary>
public interface IImportAccountProfiles
{
    /// <summary>The profile, <c>null</c> when the source does not know the account.</summary>
    Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken);

    /// <summary>The picture bytes (at most <paramref name="maxBytes"/>), <c>null</c> on any failure.</summary>
    Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability of an import source (<c>IAddonBuilder.AddImportSelfImport</c>, same name as the source): a user
/// signs in once (PIN flow) and imports their own data through the routes <c>/self-import/&lt;addonId&gt;:&lt;name&gt;/...</c>.
/// Each call is limited to 15 s, the own watchlist and the playlists, which a job reads, to 15 min. <see cref="AccountKeyOn"/> and <see cref="PlaylistImportKey"/> are pure functions (no
/// I/O); their results are checked against <see cref="ImportRules.MaxAccountKeyLength"/> and
/// <see cref="ImportRules.MaxPlaylistImportKeyLength"/>.
/// </summary>
public interface IImportSelfImport
{
    Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken);

    Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken);

    Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken);

    Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken);

    /// <summary>The user's own watchlist (held by the source's cloud service, works without a server).</summary>
    Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken);

    /// <summary>The key of the signed-in user among the accounts of a configured server (owner or shared user).</summary>
    string AccountKeyOn(ImportIdentity identity, ImportServer server);

    /// <summary>The user's playlists on the server (with the user's own server token).</summary>
    Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken);

    /// <summary>The key of an imported playlist (<c>Playlist.ImportKey</c>), stable across imports.</summary>
    string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist);
}
