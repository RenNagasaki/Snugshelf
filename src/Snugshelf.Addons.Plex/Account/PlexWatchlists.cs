using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// Watchlists of the accounts of a configured source (D155 (h)): the owner through discover, every other account through the
/// community API, both with the owner token. An account plex.tv does not list counts as private.
/// </summary>
internal sealed class PlexWatchlists(PlexTvApi api, PlexBudget budget) : IImportWatchlists
{
    public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        return budget.RunAsync(PlexCallKind.Job, token => ReadAsync(connection.Token ?? "", account.Key, token), cancellationToken);
    }

    private async Task<ImportWatchlistRead> ReadAsync(string ownerToken, string accountKey, CancellationToken cancellationToken)
    {
        if (accountKey == PlexMapping.OwnerAccountKey)
            return await api.ReadOwnWatchlistAsync(ownerToken, null, cancellationToken).ConfigureAwait(false);
        var users = await api.GetUsersAsync(ownerToken, cancellationToken).ConfigureAwait(false);
        return users.TryGetValue(accountKey, out var user) && !string.IsNullOrEmpty(user.Uuid)
            ? await api.ReadFriendWatchlistAsync(ownerToken, user.Uuid, cancellationToken).ConfigureAwait(false)
            : ImportWatchlistRead.Hidden;
    }
}
