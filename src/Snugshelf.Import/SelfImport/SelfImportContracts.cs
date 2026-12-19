using System.Text.Json.Serialization;
using Snugshelf.Core.Import;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.SelfImport;

/// <summary>A new sign-in PIN: the user confirms <see cref="Code"/> at <see cref="AuthUrl"/>.</summary>
public sealed record SelfImportPin(string PinId, string Code, Uri AuthUrl, DateTimeOffset ExpiresAt);

/// <summary>Answer of a PIN check: the token once the user confirmed, <see cref="Expired"/> when the PIN is gone or timed out.</summary>
public sealed record SelfImportPinCheck(string? Token, bool Expired);

/// <summary>The signed-in account of the source.</summary>
public sealed record SelfImportIdentity(string AccountId, string Name);

/// <summary>A server of the signed-in user. <see cref="AccessToken"/> never leaves the server.</summary>
public sealed record SelfImportServer(string MachineIdentifier, string Name, bool Owned, [property: JsonIgnore] string? AccessToken);

/// <summary>A playlist of the signed-in user on a server, entries as source item keys in order.</summary>
public sealed record SourcePlaylist(string Key, string Title, IReadOnlyList<string> SourceItemKeys);

/// <summary>
/// Optional capability of a source type: a user signs in once (PIN flow) and imports their own data (D155 (h), (p)).
/// The host stays source-neutral: routes <c>/self-import/{type}/...</c> resolve this interface.
/// </summary>
public interface ISelfImportSource
{
    string SourceType { get; }

    Task<SelfImportPin> CreatePinAsync(CancellationToken cancellationToken);

    Task<SelfImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken);

    Task<SelfImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken);

    Task<IReadOnlyList<SelfImportServer>> GetServersAsync(string token, CancellationToken cancellationToken);

    /// <summary>The user's own watchlist (held by the source's cloud service, works without a server).</summary>
    Task<WatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken);

    /// <summary>Key of the signed-in user among the accounts of a configured server (owner or shared user).</summary>
    string AccountKeyOn(SelfImportIdentity identity, SelfImportServer server);

    /// <summary>The user's playlists on the server (with the user's own server token).</summary>
    Task<IReadOnlyList<SourcePlaylist>> GetPlaylistsAsync(SourceConnection userConnection, CancellationToken cancellationToken);

    /// <summary>Key of an imported playlist (<c>Playlist.ImportKey</c>), stable across imports.</summary>
    string PlaylistImportKey(string machineIdentifier, SourcePlaylist playlist);
}

/// <summary>Parts a self-import can take; without a server only <see cref="Watchlist"/>.</summary>
public enum SelfImportPart
{
    Watchlist,
    Playlists,
    Watched,
    Ratings,
}

/// <summary>
/// The self-import part of <c>import-run</c> parameters. <see cref="TokenId"/> is the one-time id of the token in
/// <see cref="SelfImportSessions"/>, never the token. <see cref="MachineIdentifier"/> = the chosen configured server.
/// </summary>
public sealed record SelfImportJobParameters(Guid UserId, string SourceType, string TokenId, IReadOnlyList<SelfImportPart> Parts, string? MachineIdentifier);
