using System.Globalization;
using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The import source <c>fullimport</c> (contract 1.6.0, type <c>org.example.full:fullimport</c>) with every optional
/// capability. Libraries, items and accounts are the fixed <see cref="FullImportCatalogue"/>; states, plays and running
/// sessions come from the store (<see cref="StatesKey"/>, <see cref="SessionsKey"/>, written through <c>PUT import/states</c>).
/// A sign-in PIN is confirmed for an account through <c>POST import/pins/{pinId}/confirm</c>; its token is
/// <c>fullimport-token:&lt;account&gt;</c>. The switch <see cref="DownSwitch"/> makes every asynchronous member throw
/// <see cref="ImportSourceUnavailableException"/> with <see cref="DownCode"/>, a switch of <see cref="ReasonSwitches"/> with
/// its reason. Every member honours its <see cref="ServiceModes"/>.
/// </summary>
public sealed class FullImportSource(IAddonStore store, ServiceModes modes, TimeProvider time)
    : IImportSource, IImportWatchlists, IImportAccountProfiles, IImportSelfImport
{
    public const string Name = "fullimport";

    /// <summary>A map account key to a list of <see cref="ImportState"/>.</summary>
    public const string StatesKey = "fullimport:states";

    /// <summary>A list of <see cref="ImportActivity"/>.</summary>
    public const string SessionsKey = "fullimport:sessions";

    /// <summary>A list of <see cref="FullImportPin"/>.</summary>
    public const string PinsKey = "fullimport:pins";

    public const string DownSwitch = "fullimport-down";
    public const string DownCode = "source_down";
    public const string UndefinedReasonSwitch = "fullimport-undefined-reason";
    public const string UnauthorizedCode = "unauthorized";
    public const string TokenPrefix = "fullimport-token:";
    public const string ServerTokenPrefix = "fullimport-server-token:";
    public const string PicturePrefix = "https://images.example.org/fullimport/";
    public static readonly Uri AuthUrl = new("https://example.org/fullimport/link");
    public static readonly TimeSpan PinLifetime = TimeSpan.FromMinutes(15);

    public const string TestMember = "fullimport.test";
    public const string AccountsMember = "fullimport.accounts";
    public const string ItemsMember = "fullimport.items";
    public const string StatesMember = "fullimport.states";
    public const string SessionsMember = "fullimport.sessions";
    public const string WatchlistMember = "fullimport.watchlist";
    public const string ProfileMember = "fullimport.profile";
    public const string PictureMember = "fullimport.picture";
    public const string PinCreateMember = "fullimport.pin-create";
    public const string PinCheckMember = "fullimport.pin-check";
    public const string IdentityMember = "fullimport.identity";
    public const string ServersMember = "fullimport.servers";
    public const string OwnWatchlistMember = "fullimport.own-watchlist";
    public const string AccountKeyMember = "fullimport.account-key";
    public const string PlaylistsMember = "fullimport.playlists";
    public const string PlaylistKeyMember = "fullimport.playlist-key";

    public static IReadOnlyList<string> Members { get; } =
    [
        TestMember, AccountsMember, ItemsMember, StatesMember, SessionsMember, WatchlistMember, ProfileMember, PictureMember,
        PinCreateMember, PinCheckMember, IdentityMember, ServersMember, OwnWatchlistMember, AccountKeyMember, PlaylistsMember,
        PlaylistKeyMember,
    ];

    /// <summary>The members <see cref="ServiceModes.EachPrefix"/> paces.</summary>
    public static IReadOnlyList<string> Lists { get; } = [AccountsMember, ItemsMember, StatesMember];

    /// <summary>The outage reason of each switch; <see cref="UndefinedReasonSwitch"/> gives a value the contract does not define.</summary>
    public static IReadOnlyDictionary<string, ImportFailureReason> ReasonSwitches { get; } = new Dictionary<string, ImportFailureReason>(StringComparer.Ordinal)
    {
        ["fullimport-unreachable"] = ImportFailureReason.Unreachable,
        ["fullimport-unauthorized"] = ImportFailureReason.Unauthorized,
        ["fullimport-bad-response"] = ImportFailureReason.BadResponse,
        ["fullimport-rate-limited"] = ImportFailureReason.RateLimited,
        [UndefinedReasonSwitch] = (ImportFailureReason)99,
    };

    public async Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var bad = await EnterAsync(TestMember, cancellationToken);
        return new ImportSourceInfo(bad ? ServiceModes.InvalidImportKey : FullImportCatalogue.InstanceKey, FullImportCatalogue.Version,
            ImportRules.Posix, FullImportCatalogue.Libraries);
    }

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (await EnterAsync(AccountsMember, cancellationToken))
            yield return new ImportAccount(ServiceModes.InvalidImportKey, "Bad", null, ImportAccountAccess.Full);
        foreach (var account in FullImportCatalogue.Accounts)
        {
            yield return account;
            await modes.PaceAsync(AccountsMember, time, cancellationToken);
        }
    }

    public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        var bad = await EnterAsync(ItemsMember, cancellationToken);
        foreach (var item in FullImportCatalogue.Items.Where(i => i.LibraryKey == library.Key))
        {
            yield return bad ? item with { Key = ServiceModes.InvalidImportKey } : item;
            await modes.PaceAsync(ItemsMember, time, cancellationToken);
        }
    }

    public async IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(query);
        if (await EnterAsync(StatesMember, cancellationToken))
            yield return new ImportState(FullImportCatalogue.Items[0].Key, true, null, 1, null, 0, null,
                [new ImportPlay(ServiceModes.InvalidImportKey, time.GetUtcNow())]);
        var all = await ServiceState.ReadAsync<Dictionary<string, List<ImportState>>>(store, StatesKey, cancellationToken);
        if (all is null || !all.TryGetValue(account.Key, out var states))
            yield break;
        foreach (var state in states)
        {
            var library = FullImportCatalogue.LibraryOf(state.SourceItemKey);
            if (library is null)
            {
                query.Counters?.AddPlaysWithoutSourceItem(state.Plays.Count);
                continue;
            }
            if (!query.LibraryKeys.Contains(library) || (query.SourceItemKeys is { } keys && !keys.Contains(state.SourceItemKey)))
                continue;
            if (query.Since is not { } since)
            {
                yield return state;
                await modes.PaceAsync(StatesMember, time, cancellationToken);
                continue;
            }
            IReadOnlyList<ImportPlay> plays = [.. state.Plays.Where(p => p.PlayedAt > since)];
            if (plays.Count > 0 || state.LastPlayedAt > since || state.WatchedAt > since)
            {
                yield return state with { Plays = plays };
                await modes.PaceAsync(StatesMember, time, cancellationToken);
            }
        }
    }

    public async Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        if (await EnterAsync(SessionsMember, cancellationToken))
            return [new ImportActivity(ServiceModes.InvalidImportKey, FullImportCatalogue.Items[0].Key, 0)];
        return await ServiceState.ReadListAsync<ImportActivity>(store, SessionsKey, cancellationToken);
    }

    async Task<ImportWatchlistRead> IImportWatchlists.ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return Watchlist(await EnterAsync(WatchlistMember, cancellationToken), account.Key);
    }

    public async Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (await EnterAsync(ProfileMember, cancellationToken))
            return new ImportAccountProfile(new string('x', ImportRules.MaxTitleLength + 1), null);
        return FullImportCatalogue.Accounts.FirstOrDefault(a => a.Key == account.Key) is { } known
            ? new ImportAccountProfile(known.Name, new Uri(PicturePrefix + known.Key + ".png"))
            : null;
    }

    public async Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (await EnterAsync(PictureMember, cancellationToken))
            return new byte[maxBytes + 1];
        var known = FullImportCatalogue.Accounts.Any(a => picture.AbsoluteUri == PicturePrefix + a.Key + ".png");
        return known && FullEndpoints.ImageBytes.Length <= maxBytes ? FullEndpoints.ImageBytes : null;
    }

    public async Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken)
    {
        var bad = await EnterAsync(PinCreateMember, cancellationToken);
        var expires = time.GetUtcNow() + PinLifetime;
        var pin = await ServiceState.UpdateListAsync<FullImportPin, FullImportPin>(store, PinsKey, pins =>
        {
            var n = (pins.Count + 1).ToString(CultureInfo.InvariantCulture);
            var created = new FullImportPin("pin-" + n, "CODE" + n, expires, null);
            pins.Add(created);
            return created;
        }, cancellationToken);
        return new ImportPin(bad ? ServiceModes.InvalidImportKey : pin.PinId, pin.Code, AuthUrl, pin.ExpiresAt);
    }

    public async Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken)
    {
        if (await EnterAsync(PinCheckMember, cancellationToken))
            return new ImportPinCheck(ServiceModes.InvalidImportKey, false);
        var pin = (await ServiceState.ReadListAsync<FullImportPin>(store, PinsKey, cancellationToken)).FirstOrDefault(p => p.PinId == pinId);
        if (pin is null || time.GetUtcNow() > pin.ExpiresAt)
            return new ImportPinCheck(null, true);
        return new ImportPinCheck(pin.Account is { } account ? TokenPrefix + account : null, false);
    }

    public async Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken)
    {
        var bad = await EnterAsync(IdentityMember, cancellationToken);
        var account = AccountOf(token);
        return new ImportIdentity(bad ? ServiceModes.InvalidImportKey : account.Key, account.Name);
    }

    public async Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken)
    {
        var bad = await EnterAsync(ServersMember, cancellationToken);
        var account = AccountOf(token);
        return [new ImportServer(bad ? ServiceModes.InvalidImportKey : FullImportCatalogue.InstanceKey, FullImportCatalogue.ServerName,
            account.Key == FullImportCatalogue.Owner, ServerTokenPrefix + account.Key)];
    }

    public async Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken)
    {
        var bad = await EnterAsync(OwnWatchlistMember, cancellationToken);
        return Watchlist(bad, AccountOf(token).Key);
    }

    public string AccountKeyOn(ImportIdentity identity, ImportServer server)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return modes.Behave(AccountKeyMember) ? ServiceModes.InvalidImportKey : identity.AccountId;
    }

    public async Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken)
    {
        if (await EnterAsync(PlaylistsMember, cancellationToken))
            return [FullImportCatalogue.Playlist with { SourceItemKeys = [ServiceModes.InvalidImportKey] }];
        return [FullImportCatalogue.Playlist];
    }

    public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return modes.Behave(PlaylistKeyMember) ? ServiceModes.InvalidImportKey : machineIdentifier + ":" + playlist.Key;
    }

    private static ImportWatchlistRead Watchlist(bool bad, string accountKey)
    {
        var read = FullImportCatalogue.WatchlistOf(accountKey);
        return bad
            ? read with { Entries = [new ImportWatchlistEntry(ImportWatchlistKinds.Series, "Bad", null, [new ImportExternalId(ServiceModes.InvalidImportKey, "x")], null)], Private = false }
            : read;
    }

    private static ImportAccount AccountOf(string token) =>
        token is not null && token.StartsWith(TokenPrefix, StringComparison.Ordinal)
        && FullImportCatalogue.Accounts.FirstOrDefault(a => a.Key == token[TokenPrefix.Length..]) is { } account
            ? account
            : throw new ImportSourceUnavailableException(UnauthorizedCode, "The token is not a fullimport token.");

    /// <summary>Applies the member's mode and the down switch; <c>true</c> when the member is to return an invalid value.</summary>
    private async Task<bool> EnterAsync(string member, CancellationToken cancellationToken)
    {
        var bad = await modes.BehaveAsync(member, time, cancellationToken);
        if (await FixtureState.IsOnAsync(store, DownSwitch, cancellationToken))
            throw new ImportSourceUnavailableException(DownCode, "The fullimport server is down.");
        foreach (var (name, reason) in ReasonSwitches)
        {
            if (await FixtureState.IsOnAsync(store, name, cancellationToken))
                throw new ImportSourceUnavailableException(reason, $"The switch {name} is on.");
        }
        return bad;
    }
}

/// <summary>A sign-in PIN of <c>fullimport</c>; <see cref="Account"/> is set once a test confirms it.</summary>
public sealed record FullImportPin(string PinId, string Code, DateTimeOffset ExpiresAt, string? Account);
