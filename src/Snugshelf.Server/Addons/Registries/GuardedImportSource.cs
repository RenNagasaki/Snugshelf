using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The time limits of an addon's import source and its capabilities, by who waits (D181): only a job
/// (<see cref="Job"/>), a job or the admin page (<see cref="Admin"/>), an open page (<see cref="Page"/>). For a list the
/// limit counts from one returned element to the next.
/// </summary>
internal static class ImportCallLimits
{
    /// <summary>A step of the items or states, a watchlist, the own watchlist and the playlists.</summary>
    public static readonly TimeSpan Job = TimeSpan.FromMinutes(15);

    /// <summary>A test, a step of the accounts, the active sessions.</summary>
    public static readonly TimeSpan Admin = TimeSpan.FromMinutes(2);

    /// <summary>PIN, PIN check, identity, servers and account profile.</summary>
    public static readonly TimeSpan Page = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan Picture = TimeSpan.FromSeconds(10);
}

/// <summary>
/// An addon's import source through <see cref="AddonImportCalls"/> (decision 13) within <see cref="ImportCallLimits"/>, each
/// answer with the checks of <see cref="ImportValueChecks"/>. The state query's counters pass to the addon unchanged; the
/// adapter copies them only once the enumeration finished.
/// </summary>
internal sealed class GuardedImportSource(LoadedAddon addon, string name, Type sourceType, AddonImportCalls calls) : IImportSource
{
    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        calls.CallAsync<IImportSource, ImportSourceInfo>(addon, sourceType, What("test"), ImportCallLimits.Admin,
            (s, ct) => s.TestAsync(connection, ct), ImportValueChecks.SourceInfo, cancellationToken);

    public IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        calls.EnumerateAsync<IImportSource, ImportAccount>(addon, sourceType, What("accounts"), ImportCallLimits.Admin,
            (s, ct) => s.GetAccountsAsync(connection, ct), ImportValueChecks.Account, cancellationToken);

    public IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken) =>
        calls.EnumerateAsync<IImportSource, ImportItem>(addon, sourceType, What("items"), ImportCallLimits.Job,
            (s, ct) => s.GetItemsAsync(connection, library, ct), ImportValueChecks.Item, cancellationToken);

    public IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
        CancellationToken cancellationToken) =>
        calls.EnumerateAsync<IImportSource, ImportState>(addon, sourceType, What("states"), ImportCallLimits.Job,
            (s, ct) => s.GetStatesAsync(connection, account, query, ct), ImportValueChecks.State, cancellationToken);

    public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        calls.CallAsync<IImportSource, IReadOnlyList<ImportActivity>?>(addon, sourceType, What("active sessions"), ImportCallLimits.Admin,
            (s, ct) => s.GetActiveSessionsAsync(connection, ct), ImportValueChecks.Activities, cancellationToken);

    private string What(string member) => $"{member} of import source '{name}'";
}

/// <summary>An addon's watchlist capability.</summary>
internal sealed class GuardedImportWatchlists(LoadedAddon addon, string name, Type watchlistsType, AddonImportCalls calls) : IImportWatchlists
{
    public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        calls.CallAsync<IImportWatchlists, ImportWatchlistRead>(addon, watchlistsType, $"watchlist of import source '{name}'", ImportCallLimits.Job,
            (w, ct) => w.ReadAsync(connection, account, ct), ImportValueChecks.Watchlist, cancellationToken);
}

/// <summary>An addon's account profile capability; a picture has at most the asked number of bytes.</summary>
internal sealed class GuardedImportAccountProfiles(LoadedAddon addon, string name, Type profilesType, AddonImportCalls calls) : IImportAccountProfiles
{
    public Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        calls.CallAsync<IImportAccountProfiles, ImportAccountProfile?>(addon, profilesType, $"account profile of import source '{name}'",
            ImportCallLimits.Page, (p, ct) => p.GetAsync(connection, account, ct), ImportValueChecks.Profile, cancellationToken);

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        calls.CallAsync<IImportAccountProfiles, byte[]?>(addon, profilesType, $"picture of import source '{name}'", ImportCallLimits.Picture,
            (p, ct) => p.DownloadPictureAsync(picture, maxBytes, ct),
            bytes => bytes is null || bytes.Length <= maxBytes ? null : $"the picture has {bytes.Length} bytes, more than the {maxBytes} asked for.",
            cancellationToken);
}

/// <summary>
/// An addon's self-import capability; <see cref="AccountKeyOn"/> and <see cref="PlaylistImportKey"/> are guarded
/// synchronously with their key checks.
/// </summary>
internal sealed class GuardedImportSelfImport(LoadedAddon addon, string name, Type selfImportType, AddonImportCalls calls) : IImportSelfImport
{
    public Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken) =>
        Call(What("pin create"), ImportCallLimits.Page, (s, ct) => s.CreatePinAsync(ct), ImportValueChecks.Pin, cancellationToken);

    public Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) =>
        Call(What("pin check"), ImportCallLimits.Page, (s, ct) => s.CheckPinAsync(pinId, ct), ImportValueChecks.PinCheck, cancellationToken);

    public Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken) =>
        Call(What("identity"), ImportCallLimits.Page, (s, ct) => s.GetIdentityAsync(token, ct), ImportValueChecks.Identity, cancellationToken);

    public Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
        Call(What("servers"), ImportCallLimits.Page, (s, ct) => s.GetServersAsync(token, ct), ImportValueChecks.Servers, cancellationToken);

    public Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) =>
        Call(What("own watchlist"), ImportCallLimits.Job, (s, ct) => s.ReadOwnWatchlistAsync(token, ct), ImportValueChecks.Watchlist, cancellationToken);

    public string AccountKeyOn(ImportIdentity identity, ImportServer server) =>
        calls.Run<IImportSelfImport, string>(addon, selfImportType, What("AccountKeyOn"), s => s.AccountKeyOn(identity, server),
            key => ImportValueChecks.Key(key, "account key", ImportRules.IsValidAccountKey));

    public Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken) =>
        Call(What("playlists"), ImportCallLimits.Job, (s, ct) => s.GetPlaylistsAsync(userConnection, ct), ImportValueChecks.Playlists, cancellationToken);

    public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist) =>
        calls.Run<IImportSelfImport, string>(addon, selfImportType, What("PlaylistImportKey"), s => s.PlaylistImportKey(machineIdentifier, playlist),
            key => ImportValueChecks.Key(key, "playlist import key", ImportRules.IsValidPlaylistImportKey));

    private Task<T> Call<T>(string what, TimeSpan timeout, Func<IImportSelfImport, CancellationToken, Task<T>> call, Func<T, string?> check,
        CancellationToken cancellationToken) =>
        calls.CallAsync(addon, selfImportType, what, timeout, call, check, cancellationToken);

    private string What(string member) => $"{member} of import source '{name}'";
}

/// <summary>
/// The value checks of decision 13 on what an addon import source returned (<see cref="ImportRules"/>); <c>null</c> = valid.
/// Values without a rule of their own that the host keeps or shows (sign-in PIN id and code, tokens) must be non-empty,
/// free of control characters and at most <see cref="ImportRules.MaxOpaqueLength"/> long.
/// </summary>
internal static class ImportValueChecks
{
    public static string? Key(string? value, string what, Func<string?, bool> rule) =>
        rule(value) ? null : $"the {what} '{Shown(value)}' breaks its rule (length or a control character).";

    public static string? SourceInfo(ImportSourceInfo? info)
    {
        if (info is null)
            return "no source info.";
        if (Key(info.SourceInstanceKey, "source instance key", ImportRules.IsValidSourceInstanceKey) is { } problem)
            return problem;
        if (!ImportRules.IsPlatform(info.Platform))
            return $"the platform '{Shown(info.Platform)}' is not one of {string.Join(", ", ImportRules.Platforms)}.";
        foreach (var library in info.Libraries)
        {
            if ((Key(library.Key, "library key", ImportRules.IsValidLibraryKey) ?? Title(library.Name, "library name")) is { } bad)
                return bad;
            if (!ImportItemKinds.IsLibraryKind(library.Kind))
                return $"the kind '{Shown(library.Kind)}' of library '{library.Key}' is not a library kind.";
        }
        return null;
    }

    public static string? Account(ImportAccount? account)
    {
        if (account is null)
            return "no account.";
        if ((Key(account.Key, "account key", ImportRules.IsValidAccountKey) ?? Title(account.Name, "account name")) is { } problem)
            return problem;
        return Enum.IsDefined(account.Access) ? null : $"the access {(int)account.Access} of account '{account.Key}' is not defined.";
    }

    public static string? Item(ImportItem? item)
    {
        if (item is null)
            return "no item.";
        if ((Key(item.Key, "item key", ImportRules.IsValidItemKey) ?? Key(item.LibraryKey, "library key", ImportRules.IsValidLibraryKey)) is { } problem)
            return problem;
        if (!ImportItemKinds.IsKnown(item.Kind))
            return $"the kind '{Shown(item.Kind)}' of item '{item.Key}' is not an item kind.";
        if (item.Title is not null && Title(item.Title, "item title") is { } title)
            return title;
        if (item.Path is { Length: > ImportRules.MaxPathLength })
            return $"the path of item '{item.Key}' is longer than {ImportRules.MaxPathLength} characters.";
        return ExternalIds(item.ExternalIds) ?? (item.Episode is { } episode ? ExternalIds(episode.ShowExternalIds) : null);
    }

    public static string? State(ImportState? state)
    {
        if (state is null)
            return "no state.";
        if (Key(state.SourceItemKey, "source item key", ImportRules.IsValidItemKey) is { } problem)
            return problem;
        if (state.PlayCount < 0 || state.PositionTicks < 0)
            return $"the play count or position of '{state.SourceItemKey}' is negative.";
        if (state.Rating is < 0 or > 100)
            return $"the rating {state.Rating} of '{state.SourceItemKey}' is outside 0 to 100.";
        foreach (var play in state.Plays)
        {
            if (Key(play.SourceKey, "play key", ImportRules.IsValidPlayKey) is { } bad)
                return bad;
        }
        return null;
    }

    public static string? Activities(IReadOnlyList<ImportActivity>? activities)
    {
        foreach (var activity in activities ?? [])
        {
            if ((Key(activity.AccountKey, "account key", ImportRules.IsValidAccountKey)
                ?? Key(activity.SourceItemKey, "source item key", ImportRules.IsValidItemKey)) is { } problem)
                return problem;
            if (activity.PositionTicks < 0)
                return $"the position of '{activity.SourceItemKey}' is negative.";
        }
        return null;
    }

    public static string? Watchlist(ImportWatchlistRead? read)
    {
        if (read is null)
            return "no watchlist.";
        foreach (var entry in read.Entries)
        {
            if (!ImportWatchlistKinds.IsKnown(entry.Kind))
                return $"the watchlist kind '{Shown(entry.Kind)}' is not one of {ImportWatchlistKinds.Movie}, {ImportWatchlistKinds.Series}.";
            if (Title(entry.Title, "watchlist title") is { } problem)
                return problem;
            foreach (var id in entry.ExternalIds)
            {
                if (ExternalId(id.Provider, id.Value) is { } bad)
                    return bad;
            }
        }
        return null;
    }

    public static string? Profile(ImportAccountProfile? profile)
    {
        if (profile is null)
            return null;
        if (Title(profile.Name, "profile name") is { } problem)
            return problem;
        return profile.Picture is null || IsWebUrl(profile.Picture) ? null : "the profile picture is not an absolute http(s) URL.";
    }

    public static string? Pin(ImportPin? pin)
    {
        if (pin is null)
            return "no pin.";
        if ((Opaque(pin.PinId, "pin id") ?? Opaque(pin.Code, "pin code")) is { } problem)
            return problem;
        return IsWebUrl(pin.AuthUrl) ? null : "the sign-in URL is not an absolute http(s) URL.";
    }

    public static string? PinCheck(ImportPinCheck? check) =>
        check is null ? "no pin check." : check.Token is null ? null : Opaque(check.Token, "token");

    public static string? Identity(ImportIdentity? identity)
    {
        if (identity is null)
            return "no identity.";
        return Key(identity.AccountId, "account id", ImportRules.IsValidAccountKey) ?? Title(identity.Name, "identity name");
    }

    public static string? Servers(IReadOnlyList<ImportServer>? servers)
    {
        if (servers is null)
            return "no server list.";
        foreach (var server in servers)
        {
            if ((Key(server.MachineIdentifier, "machine identifier", ImportRules.IsValidSourceInstanceKey) ?? Title(server.Name, "server name")) is { } problem)
                return problem;
            if (server.AccessToken is not null && Opaque(server.AccessToken, "server token") is { } token)
                return token;
        }
        return null;
    }

    public static string? Playlists(IReadOnlyList<ImportPlaylist>? playlists)
    {
        if (playlists is null)
            return "no playlist list.";
        foreach (var playlist in playlists)
        {
            if ((Key(playlist.Key, "playlist key", ImportRules.IsValidItemKey) ?? Title(playlist.Title, "playlist title")) is { } problem)
                return problem;
            foreach (var key in playlist.SourceItemKeys)
            {
                if (Key(key, "source item key", ImportRules.IsValidItemKey) is { } bad)
                    return bad;
            }
        }
        return null;
    }

    private static string? ExternalIds(IReadOnlyDictionary<string, string> ids)
    {
        foreach (var (provider, value) in ids)
        {
            if (ExternalId(provider, value) is { } problem)
                return problem;
        }
        return null;
    }

    private static string? ExternalId(string? provider, string? value) =>
        !ImportRules.IsValidExternalIdProvider(provider)
            ? $"the external id provider '{Shown(provider)}' does not match {ImportRules.ExternalIdProviderPattern}."
            : Key(value, $"external id value of '{provider}'", ImportRules.IsValidExternalIdValue);

    private static string? Title(string? title, string what) =>
        ImportRules.IsValidTitle(title) ? null : $"the {what} is missing or longer than {ImportRules.MaxTitleLength} characters.";

    private static string? Opaque(string? value, string what) =>
        !string.IsNullOrEmpty(value) && value.Length <= ImportRules.MaxOpaqueLength && !value.Any(char.IsControl)
            ? null
            : $"the {what} is empty, longer than {ImportRules.MaxOpaqueLength} characters or holds a control character.";

    private static bool IsWebUrl(Uri? url) => url is { IsAbsoluteUri: true } && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);

    private static string Shown(string? value)
    {
        const int Max = 64;
        var shown = value is null ? "null" : value.Length > Max ? value[..Max] : value;
        return new string([.. shown.Select(c => char.IsControl(c) ? '?' : c)]);
    }
}
