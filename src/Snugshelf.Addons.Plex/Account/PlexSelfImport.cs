using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// Self-import of a Plex user (D155 (h), (p)): PIN sign-in with this server's client identifier, the user's servers, the own
/// watchlist and the user's playlists on a server.
/// </summary>
internal sealed class PlexSelfImport(PlexClient client, PlexTvApi api, PlexClientIdentity identity, PlexBudget budget) : IImportSelfImport
{
    private const int PlaylistPageSize = 500;

    private const string ImportKeyPrefix = "plex:";

    /// <summary>What a playlist import key leaves for the playlist beside the longest machine identifier.</summary>
    private static readonly int MaxPlaylistKeyLength =
        ImportRules.MaxPlaylistImportKeyLength - ImportKeyPrefix.Length - ImportRules.MaxSourceInstanceKeyLength - 1;

    public Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken) =>
        AsThisServerAsync(PlexCallKind.SignIn, async (clientId, end) =>
        {
            var (id, code, expiresAt) = await api.CreatePinAsync(clientId, end).ConfigureAwait(false);
            var url = new Uri("https://app.plex.tv/auth#?clientID=" + Uri.EscapeDataString(clientId) + "&code=" + Uri.EscapeDataString(code)
                + "&context%5Bdevice%5D%5Bproduct%5D=Snugshelf");
            return new ImportPin(id, code, url, expiresAt);
        }, cancellationToken);

    public Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) =>
        AsThisServerAsync(PlexCallKind.SignIn, (clientId, end) => api.CheckPinAsync(clientId, pinId, end), cancellationToken);

    public Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken) =>
        AsThisServerAsync(PlexCallKind.SignIn, async (clientId, end) =>
        {
            var user = await api.GetPlexTvAsync(token, "api/v2/user", clientId, end).ConfigureAwait(false);
            var id = PlexValues.AccountKey(PlexJson.Str(user, "id")) ?? throw PlexClient.BadResponse("plex.tv sent no usable account id.");
            return new ImportIdentity(id, PlexValues.Title(PlexJson.Str(user, "title") ?? PlexJson.Str(user, "username")) ?? id);
        }, cancellationToken);

    public Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
        AsThisServerAsync(PlexCallKind.SignIn, (clientId, end) => api.GetServersAsync(token, clientId, end), cancellationToken);

    public Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) =>
        AsThisServerAsync(PlexCallKind.Job, (clientId, end) => api.ReadOwnWatchlistAsync(token, clientId, end), cancellationToken);

    public string AccountKeyOn(ImportIdentity identity, ImportServer server)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(server);
        return server.Owned ? PlexMapping.OwnerAccountKey : identity.AccountId;
    }

    public Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userConnection);
        return budget.RunAsync(PlexCallKind.Job, end => ReadPlaylistsAsync(userConnection, end), cancellationToken);
    }

    public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return ImportKeyPrefix + machineIdentifier + ":" + playlist.Key;
    }

    private async Task<IReadOnlyList<ImportPlaylist>> ReadPlaylistsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var container = await client.GetJsonAsync(connection.Url, connection.Token, "playlists?playlistType=video", cancellationToken).ConfigureAwait(false);
        var playlists = new List<ImportPlaylist>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var playlist in PlexJson.Array(container, "Metadata"))
        {
            if (PlexValues.ItemKey(PlexJson.Str(playlist, "ratingKey")) is not { } key || key.Length > MaxPlaylistKeyLength || !known.Add(key))
                continue;
            var keys = new List<string>();
            var items = "playlists/" + Uri.EscapeDataString(key) + "/items";
            await foreach (var entry in client.GetPagedAsync(connection.Url, connection.Token, items, PlaylistPageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "librarySectionID") is { } section
                    && PlexMapping.SourceItemKey(section, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is { } itemKey)
                    keys.Add(itemKey);
            }
            playlists.Add(new ImportPlaylist(key, PlexValues.Title(PlexJson.Str(playlist, "title")) ?? key, keys));
        }
        return playlists;
    }

    private Task<T> AsThisServerAsync<T>(PlexCallKind kind, Func<string, CancellationToken, Task<T>> call, CancellationToken caller) =>
        budget.RunAsync(kind, async end => await call(await identity.GetAsync(end).ConfigureAwait(false), end).ConfigureAwait(false), caller);
}
