using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>Name and picture of an account from plex.tv (invitation preset, D155 (o)).</summary>
internal sealed class PlexAccountProfiles(PlexClient client, PlexTvApi api, PlexBudget budget) : IImportAccountProfiles
{
    public async Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        var users = await budget.RunAsync(PlexCallKind.SignIn, token => api.GetUsersAsync(connection.Token ?? "", token), cancellationToken).ConfigureAwait(false);
        return users.TryGetValue(account.Key, out var user) ? new ImportAccountProfile(user.Title, user.Thumb) : null;
    }

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        budget.PictureAsync(token => client.TryGetBytesAsync(picture, maxBytes, token), cancellationToken);
}
