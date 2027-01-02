using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;
using ContractKinds = Snugshelf.Addons.Abstractions.Imports.ImportItemKinds;

namespace Snugshelf.Import.Registries;

/// <summary>
/// The one conversion between the contract's import records (<c>Snugshelf.Addons.Abstractions.Imports</c>) and the
/// Core and Import records the consumers use (decision 12), both ways. A kind, platform or access value the other side
/// does not know is refused with <see cref="SourceUnavailableException"/> <see cref="ImportErrors.SourceFailed"/>, never
/// dropped. Counters are never copied by the record mapping: <see cref="AddTo(ImportReadCounters, SourceReadCounters)"/>
/// copies them once the call succeeded (decision 13).
/// </summary>
public static class ImportSourceMapping
{
    private const int MaxValueInMessage = 64;

    public static ImportConnection ToContract(SourceConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new(connection.Url, connection.Token);
    }

    public static SourceConnection ToCore(ImportConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new(connection.Url, connection.Token);
    }

    public static ImportSourceInfo ToContract(SourceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new(info.SourceInstanceKey, info.Version, ToContractPlatform(info.Platform), [.. info.Libraries.Select(ToContract)]);
    }

    public static SourceInfo ToCore(ImportSourceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new(info.SourceInstanceKey, info.Version, ToCorePlatform(info.Platform), [.. info.Libraries.Select(ToCore)]);
    }

    public static ImportLibrary ToContract(SourceLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return new(library.Key, library.Name, ToContractItemKind(library.Kind), library.CreatedAt);
    }

    public static SourceLibrary ToCore(ImportLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return new(library.Key, library.Name, ToCoreItemKind(library.Kind), library.CreatedAt);
    }

    public static ImportAccount ToContract(SourceAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new(account.Key, account.Name, account.Email, ToContractAccess(account.Access));
    }

    public static SourceAccount ToCore(ImportAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new(account.Key, account.Name, account.Email, ToCoreAccess(account.Access));
    }

    public static ImportItem ToContract(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(item.Key, item.LibraryKey, ToContractItemKind(item.Kind), item.ExternalIds,
            item.Episode is { } episode ? ToContract(episode) : null, item.Path, item.Title, item.Year, item.AddedAt, item.AddedAtReliable);
    }

    public static SourceItem ToCore(ImportItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(item.Key, item.LibraryKey, ToCoreItemKind(item.Kind), item.ExternalIds,
            item.Episode is { } episode ? ToCore(episode) : null, item.Path, item.Title, item.Year, item.AddedAt, item.AddedAtReliable);
    }

    public static ImportEpisode ToContract(SourceEpisode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        return new(episode.ShowExternalIds, episode.Season, episode.Episode, episode.Numbering, episode.Ordering);
    }

    public static SourceEpisode ToCore(ImportEpisode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        return new(episode.ShowExternalIds, episode.Season, episode.Episode, episode.Numbering, episode.Ordering);
    }

    public static ImportState ToContract(ImportedState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(state.SourceItemKey, state.Watched, state.WatchedAt, state.PlayCount, state.LastPlayedAt, state.PositionTicks,
            state.Rating, [.. state.Plays.Select(p => new ImportPlay(p.SourceKey, p.PlayedAt))]);
    }

    public static ImportedState ToCore(ImportState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(state.SourceItemKey, state.Watched, state.WatchedAt, state.PlayCount, state.LastPlayedAt, state.PositionTicks,
            state.Rating, [.. state.Plays.Select(p => new SourcePlay(p.SourceKey, p.PlayedAt))]);
    }

    /// <summary>The query with fresh, empty counters when <paramref name="query"/> has counters (one object per call).</summary>
    public static ImportStateQuery ToContract(StateQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new(query.LibraryKeys, query.Since, query.SourceItemKeys, query.Counters is null ? null : new ImportReadCounters());
    }

    /// <summary>The query with fresh, empty counters when <paramref name="query"/> has counters (one object per call).</summary>
    public static StateQuery ToCore(ImportStateQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new(query.LibraryKeys, query.Since, query.SourceItemKeys, query.Counters is null ? null : new SourceReadCounters());
    }

    /// <summary>Adds the counters of a finished call to the caller's counters.</summary>
    public static void AddTo(ImportReadCounters read, SourceReadCounters target)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(target);
        target.AddPlaysWithoutSourceItem(read.PlaysWithoutSourceItem);
        target.AddSkippedEntries(read.SkippedEntries);
    }

    /// <summary>Adds the counters of a finished call to the caller's counters.</summary>
    public static void AddTo(SourceReadCounters read, ImportReadCounters target)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(target);
        target.AddPlaysWithoutSourceItem(read.PlaysWithoutSourceItem);
        target.AddSkippedEntries(read.SkippedEntries);
    }

    public static ImportActivity ToContract(SourceActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return new(activity.AccountKey, activity.SourceItemKey, activity.PositionTicks);
    }

    public static SourceActivity ToCore(ImportActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return new(activity.AccountKey, activity.SourceItemKey, activity.PositionTicks);
    }

    public static ImportWatchlistEntry ToContract(WatchlistEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(ToContractWatchlistKind(entry.Kind), entry.Title, entry.Year,
            [.. entry.ExternalIds.Select(i => new ImportExternalId(i.Provider, i.Value))], entry.AddedAt);
    }

    public static WatchlistEntry ToCore(ImportWatchlistEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(ToCoreWatchlistKind(entry.Kind), entry.Title, entry.Year,
            [.. entry.ExternalIds.Select(i => new WatchlistExternalId(i.Provider, i.Value))], entry.AddedAt);
    }

    public static ImportWatchlistRead ToContract(WatchlistRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return new([.. read.Entries.Select(ToContract)], read.Private);
    }

    public static WatchlistRead ToCore(ImportWatchlistRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return new([.. read.Entries.Select(ToCore)], read.Private);
    }

    public static ImportAccountProfile ToContract(SourceAccountProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new(profile.Name, profile.Picture);
    }

    public static SourceAccountProfile ToCore(ImportAccountProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new(profile.Name, profile.Picture);
    }

    public static ImportPin ToContract(SelfImportPin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return new(pin.PinId, pin.Code, pin.AuthUrl, pin.ExpiresAt);
    }

    public static SelfImportPin ToCore(ImportPin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return new(pin.PinId, pin.Code, pin.AuthUrl, pin.ExpiresAt);
    }

    public static ImportPinCheck ToContract(SelfImportPinCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return new(check.Token, check.Expired);
    }

    public static SelfImportPinCheck ToCore(ImportPinCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return new(check.Token, check.Expired);
    }

    public static ImportIdentity ToContract(SelfImportIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new(identity.AccountId, identity.Name);
    }

    public static SelfImportIdentity ToCore(ImportIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new(identity.AccountId, identity.Name);
    }

    public static ImportServer ToContract(SelfImportServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new(server.MachineIdentifier, server.Name, server.Owned, server.AccessToken);
    }

    public static SelfImportServer ToCore(ImportServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new(server.MachineIdentifier, server.Name, server.Owned, server.AccessToken);
    }

    public static ImportPlaylist ToContract(SourcePlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return new(playlist.Key, playlist.Title, playlist.SourceItemKeys);
    }

    public static SourcePlaylist ToCore(ImportPlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        return new(playlist.Key, playlist.Title, playlist.SourceItemKeys);
    }

    /// <summary>
    /// An addon's own outage report as the run sees it: the host's code of its reason (contract 1.11.0), without a reason
    /// <c>&lt;addonId&gt;.&lt;code&gt;</c> (decision 13), or <see cref="ImportErrors.SourceFailed"/> when the reason is not
    /// defined or the local code breaks <see cref="ImportRules.FailureCodePattern"/>.
    /// </summary>
    public static SourceUnavailableException ToCore(string addonId, ImportSourceUnavailableException exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(addonId);
        ArgumentNullException.ThrowIfNull(exception);
        var code = exception.Reason switch
        {
            null => ImportRules.IsValidFailureCode(exception.Code) ? $"{addonId}.{exception.Code}" : ImportErrors.SourceFailed,
            ImportFailureReason.Unreachable => ImportErrors.SourceUnreachable,
            ImportFailureReason.Unauthorized => ImportErrors.SourceUnauthorized,
            ImportFailureReason.BadResponse => ImportErrors.SourceBadResponse,
            ImportFailureReason.RateLimited => ImportErrors.SourceRateLimited,
            _ => ImportErrors.SourceFailed,
        };
        return new SourceUnavailableException(code, exception.Message, exception);
    }

    public static string ToContractItemKind(ImportItemKind kind) => kind switch
    {
        ImportItemKind.Movie => ContractKinds.Movie,
        ImportItemKind.Show => ContractKinds.Show,
        ImportItemKind.Season => ContractKinds.Season,
        ImportItemKind.Episode => ContractKinds.Episode,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an import item kind."),
    };

    public static ImportItemKind ToCoreItemKind(string kind) => kind switch
    {
        ContractKinds.Movie => ImportItemKind.Movie,
        ContractKinds.Show => ImportItemKind.Show,
        ContractKinds.Season => ImportItemKind.Season,
        ContractKinds.Episode => ImportItemKind.Episode,
        _ => throw Refused("item kind", kind),
    };

    public static string ToContractPlatform(SourcePlatform platform) => platform switch
    {
        SourcePlatform.Posix => ImportRules.Posix,
        SourcePlatform.Windows => ImportRules.Windows,
        SourcePlatform.MacOs => ImportRules.MacOs,
        _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Not a source platform."),
    };

    public static SourcePlatform ToCorePlatform(string platform) => platform switch
    {
        ImportRules.Posix => SourcePlatform.Posix,
        ImportRules.Windows => SourcePlatform.Windows,
        ImportRules.MacOs => SourcePlatform.MacOs,
        _ => throw Refused("platform", platform),
    };

    public static ImportAccountAccess ToContractAccess(SourceAccountAccess access) => access switch
    {
        SourceAccountAccess.Full => ImportAccountAccess.Full,
        SourceAccountAccess.HistoryOnly => ImportAccountAccess.HistoryOnly,
        SourceAccountAccess.Unavailable => ImportAccountAccess.Unavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(access), access, "Not an account access."),
    };

    public static SourceAccountAccess ToCoreAccess(ImportAccountAccess access) => access switch
    {
        ImportAccountAccess.Full => SourceAccountAccess.Full,
        ImportAccountAccess.HistoryOnly => SourceAccountAccess.HistoryOnly,
        ImportAccountAccess.Unavailable => SourceAccountAccess.Unavailable,
        _ => throw Refused("account access", access.ToString()),
    };

    public static string ToContractWatchlistKind(DiscoverKind kind) => kind switch
    {
        DiscoverKind.Movie => ImportWatchlistKinds.Movie,
        DiscoverKind.Show => ImportWatchlistKinds.Series,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a watchlist kind."),
    };

    public static DiscoverKind ToCoreWatchlistKind(string kind) => kind switch
    {
        ImportWatchlistKinds.Movie => DiscoverKind.Movie,
        ImportWatchlistKinds.Series => DiscoverKind.Show,
        _ => throw Refused("watchlist kind", kind),
    };

    private static SourceUnavailableException Refused(string what, string? value)
    {
        var shown = value is null ? "null" : value.Length > MaxValueInMessage ? value[..MaxValueInMessage] : value;
        return new SourceUnavailableException(ImportErrors.SourceFailed, $"The import source returned the unknown {what} '{shown}'.");
    }
}
