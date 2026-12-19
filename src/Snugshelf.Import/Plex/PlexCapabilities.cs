using Snugshelf.Core.Import;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Watchlists of the accounts of a configured Plex source (D155 (h)): the owner through discover with the source token,
/// every other account through the community API with the owner token and the account's plex.tv uuid. An account plex.tv
/// does not list (no uuid) counts as private.
/// </summary>
public sealed class PlexWatchlistSource(IHttpClientFactory clients, PlexGuidCache guids, PlexRetryPolicy? retry = null) : IWatchlistSource
{
    private readonly PlexTvApi _api = new(new PlexClient(clients, retry), guids);

    public string SourceType => PlexSource.Type;

    public async Task<WatchlistRead> ReadAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        var token = connection.Token ?? string.Empty;
        if (account.Key == PlexMapping.OwnerAccountKey)
            return await _api.ReadOwnWatchlistAsync(token, null, cancellationToken).ConfigureAwait(false);
        var users = await _api.GetUsersAsync(token, cancellationToken).ConfigureAwait(false);
        return users.TryGetValue(account.Key, out var user) && !string.IsNullOrEmpty(user.Uuid)
            ? await _api.ReadFriendWatchlistAsync(token, user.Uuid, cancellationToken).ConfigureAwait(false)
            : WatchlistRead.Hidden;
    }
}

/// <summary>Title and picture of a Plex account from plex.tv (invitation preset, D155 (o)).</summary>
public sealed class PlexAccountProfiles(IHttpClientFactory clients, PlexGuidCache guids, PlexRetryPolicy? retry = null) : ISourceAccountProfiles
{
    private readonly PlexClient _client = new(clients, retry);

    public string SourceType => PlexSource.Type;

    public async Task<SourceAccountProfile?> GetAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        var users = await new PlexTvApi(_client, guids).GetUsersAsync(connection.Token ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return users.TryGetValue(account.Key, out var user) ? new SourceAccountProfile(user.Title, user.Thumb) : null;
    }

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        _client.TryGetBytesAsync(picture, maxBytes, cancellationToken);
}

/// <summary>
/// Self-import of a Plex user (D155 (h), (p)): PIN sign-in with this server's client identifier, the user's servers from
/// plex.tv resources, the own watchlist through discover and the user's playlists on a server.
/// </summary>
public sealed class PlexSelfImportSource(IHttpClientFactory clients, PlexGuidCache guids, PlexClientIdentity identity, TimeProvider time, PlexRetryPolicy? retry = null)
    : ISelfImportSource
{
    /// <summary>Entries per page of the playlist items.</summary>
    public int PageSize { get; init; } = 500;

    private readonly PlexClient _client = new(clients, retry);

    private PlexTvApi Api => new(_client, guids);

    public string SourceType => PlexSource.Type;

    public async Task<SelfImportPin> CreatePinAsync(CancellationToken cancellationToken)
    {
        var clientId = await identity.GetAsync(cancellationToken).ConfigureAwait(false);
        var (id, code, expiresAt) = await Api.CreatePinAsync(clientId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var url = new Uri("https://app.plex.tv/auth#?clientID=" + Uri.EscapeDataString(clientId) + "&code=" + Uri.EscapeDataString(code)
            + "&context%5Bdevice%5D%5Bproduct%5D=Snugshelf");
        return new SelfImportPin(id, code, url, expiresAt);
    }

    public async Task<SelfImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken)
    {
        var clientId = await identity.GetAsync(cancellationToken).ConfigureAwait(false);
        return await Api.CheckPinAsync(clientId, pinId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    public async Task<SelfImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken)
    {
        var clientId = await identity.GetAsync(cancellationToken).ConfigureAwait(false);
        var user = await Api.GetPlexTvAsync(token, "api/v2/user", clientId, cancellationToken).ConfigureAwait(false);
        var id = PlexJson.Str(user, "id");
        if (string.IsNullOrEmpty(id))
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "plex.tv sent no account id.");
        return new SelfImportIdentity(id, PlexJson.Str(user, "title") ?? PlexJson.Str(user, "username") ?? id);
    }

    public async Task<IReadOnlyList<SelfImportServer>> GetServersAsync(string token, CancellationToken cancellationToken)
    {
        var clientId = await identity.GetAsync(cancellationToken).ConfigureAwait(false);
        return await Api.GetServersAsync(token, clientId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken)
    {
        var clientId = await identity.GetAsync(cancellationToken).ConfigureAwait(false);
        return await Api.ReadOwnWatchlistAsync(token, clientId, cancellationToken).ConfigureAwait(false);
    }

    public string AccountKeyOn(SelfImportIdentity identity, SelfImportServer server)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(server);
        return server.Owned ? PlexMapping.OwnerAccountKey : identity.AccountId;
    }

    public async Task<IReadOnlyList<SourcePlaylist>> GetPlaylistsAsync(SourceConnection userConnection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userConnection);
        var container = await _client.GetJsonAsync(userConnection.Url, userConnection.Token, "playlists?playlistType=video", cancellationToken).ConfigureAwait(false);
        var playlists = new List<SourcePlaylist>();
        foreach (var playlist in PlexJson.Array(container, "Metadata"))
        {
            var key = PlexJson.Str(playlist, "ratingKey");
            if (string.IsNullOrEmpty(key))
                continue;
            var keys = new List<string>();
            await foreach (var entry in _client.GetPagedAsync(userConnection.Url, userConnection.Token, "playlists/" + Uri.EscapeDataString(key) + "/items", PageSize, cancellationToken).ConfigureAwait(false))
            {
                var section = PlexJson.Str(entry, "librarySectionID");
                if (section is not null && PlexMapping.SourceItemKey(section, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is { } itemKey)
                    keys.Add(itemKey);
            }
            playlists.Add(new SourcePlaylist(key, PlexJson.Str(playlist, "title") ?? key, keys));
        }
        return playlists;
    }

    public string PlaylistImportKey(string machineIdentifier, SourcePlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return "plex:" + machineIdentifier + ":" + playlist.Key;
    }
}
