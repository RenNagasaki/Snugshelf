using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;
using static Snugshelf.Import.Registries.ImportSourceMapping;

namespace Snugshelf.Import.Registries;

/// <summary>A contract watchlist capability in the Import shape <see cref="IWatchlistSource"/>; built by <see cref="ContractImportSourceAdapter.Handle"/>.</summary>
public sealed class ContractWatchlistAdapter : IWatchlistSource
{
    private readonly IImportWatchlists _watchlists;

    public ContractWatchlistAdapter(string type, IImportWatchlists watchlists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(watchlists);
        SourceType = type;
        _watchlists = watchlists;
    }

    public string SourceType { get; }

    public async Task<WatchlistRead> ReadAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken) =>
        ToCore(await _watchlists.ReadAsync(ToContract(connection), ToContract(account), cancellationToken).ConfigureAwait(false));
}

/// <summary>A contract account profile capability in the Import shape <see cref="ISourceAccountProfiles"/>; built by <see cref="ContractImportSourceAdapter.Handle"/>.</summary>
public sealed class ContractAccountProfilesAdapter : ISourceAccountProfiles
{
    private readonly IImportAccountProfiles _profiles;

    public ContractAccountProfilesAdapter(string type, IImportAccountProfiles profiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(profiles);
        SourceType = type;
        _profiles = profiles;
    }

    public string SourceType { get; }

    public async Task<SourceAccountProfile?> GetAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken) =>
        await _profiles.GetAsync(ToContract(connection), ToContract(account), cancellationToken).ConfigureAwait(false) is { } profile
            ? ToCore(profile)
            : null;

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        _profiles.DownloadPictureAsync(picture, maxBytes, cancellationToken);
}

/// <summary>A contract self-import capability in the Import shape <see cref="ISelfImportSource"/>; built by <see cref="ContractImportSourceAdapter.Handle"/>.</summary>
public sealed class ContractSelfImportAdapter : ISelfImportSource
{
    private readonly IImportSelfImport _selfImport;

    public ContractSelfImportAdapter(string type, IImportSelfImport selfImport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(selfImport);
        SourceType = type;
        _selfImport = selfImport;
    }

    public string SourceType { get; }

    public async Task<SelfImportPin> CreatePinAsync(CancellationToken cancellationToken) =>
        ToCore(await _selfImport.CreatePinAsync(cancellationToken).ConfigureAwait(false));

    public async Task<SelfImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) =>
        ToCore(await _selfImport.CheckPinAsync(pinId, cancellationToken).ConfigureAwait(false));

    public async Task<SelfImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken) =>
        ToCore(await _selfImport.GetIdentityAsync(token, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<SelfImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
        [.. (await _selfImport.GetServersAsync(token, cancellationToken).ConfigureAwait(false)).Select(ToCore)];

    public async Task<WatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) =>
        ToCore(await _selfImport.ReadOwnWatchlistAsync(token, cancellationToken).ConfigureAwait(false));

    public string AccountKeyOn(SelfImportIdentity identity, SelfImportServer server) =>
        _selfImport.AccountKeyOn(ToContract(identity), ToContract(server));

    public async Task<IReadOnlyList<SourcePlaylist>> GetPlaylistsAsync(SourceConnection userConnection, CancellationToken cancellationToken) =>
        [.. (await _selfImport.GetPlaylistsAsync(ToContract(userConnection), cancellationToken).ConfigureAwait(false)).Select(ToCore)];

    public string PlaylistImportKey(string machineIdentifier, SourcePlaylist playlist) =>
        _selfImport.PlaylistImportKey(machineIdentifier, ToContract(playlist));
}
