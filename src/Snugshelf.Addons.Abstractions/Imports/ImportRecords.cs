using System.Text;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Imports;

/// <summary>
/// The connection of a configured source, decrypted by the host from <c>ImportSource.ConfigEncrypted</c>. Never sent to
/// clients or logged; <see cref="Token"/> stays out of <see cref="object.ToString"/>.
/// </summary>
public sealed record ImportConnection(Uri Url, string? Token)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Url = ").Append(Url);
        return true;
    }
}

/// <summary>
/// The answer of <see cref="IImportSource.TestAsync"/>: the stable instance key (<see cref="ImportRules.MaxSourceInstanceKeyLength"/>,
/// compared with the stored one), the server version, the platform (<see cref="ImportRules.Posix"/>,
/// <see cref="ImportRules.Windows"/>, <see cref="ImportRules.MacOs"/>; decides the path normalization) and the libraries.
/// </summary>
public sealed record ImportSourceInfo(string SourceInstanceKey, string? Version, string Platform, IReadOnlyList<ImportLibrary> Libraries);

/// <summary>A library of the source; <see cref="Kind"/> is <see cref="ImportItemKinds.Movie"/> or <see cref="ImportItemKinds.Show"/>.</summary>
public sealed record ImportLibrary(string Key, string Name, string Kind, DateTimeOffset? CreatedAt);

/// <summary>How fully an account can be read.</summary>
public enum ImportAccountAccess
{
    /// <summary>Own state and history readable.</summary>
    Full,

    /// <summary>
    /// Permanently only the history through the owner, the state is missing (a read gap; the run sets the history
    /// baseline only after a confirmation).
    /// </summary>
    HistoryOnly,

    /// <summary>
    /// Not fully readable today while the source itself answers: return what the owner can read. The run counts a read gap
    /// and sets no baseline; the history sync reports the source unreachable.
    /// </summary>
    Unavailable,
}

/// <summary>An account of the source for the user mapping. Name and mail only feed the suggestion and are never stored.</summary>
public sealed record ImportAccount(string Key, string Name, string? Email, ImportAccountAccess Access);

/// <summary>
/// Season and episode of an episode with the show's external ids (provider to value). <see cref="Numbering"/> names whom
/// the numbers follow (<c>file</c> for the file numbers, or a pair such as <c>tvdb.aired</c>; <c>null</c> = unknown, then
/// no show keys); <see cref="Ordering"/> names whom the source's own episode ids in <see cref="ImportItem.ExternalIds"/>
/// follow (<c>&lt;provider&gt;.&lt;type&gt;</c>, <c>null</c> = not mappable).
/// </summary>
public sealed record ImportEpisode(IReadOnlyDictionary<string, string> ShowExternalIds, int Season, int Episode, string? Numbering, string? Ordering);

/// <summary>
/// An item of the library query (<see cref="IImportSource.GetItemsAsync"/>), the source image of an item. <see cref="Kind"/>
/// is one of <see cref="ImportItemKinds"/>; <see cref="ExternalIds"/> maps a provider
/// (<see cref="ImportRules.ExternalIdProviderPattern"/>) to its value; <see cref="Path"/> is the raw path as the source
/// sees it; <see cref="AddedAtReliable"/> tells the source's own discovery time from a copied file time.
/// </summary>
public sealed record ImportItem(
    string Key,
    string LibraryKey,
    string Kind,
    IReadOnlyDictionary<string, string> ExternalIds,
    ImportEpisode? Episode,
    string? Path,
    string? Title,
    int? Year,
    DateTimeOffset? AddedAt,
    bool AddedAtReliable);

/// <summary>One play of the source; <see cref="SourceKey"/> is unique per source and user (<see cref="ImportRules.MaxPlayKeyLength"/>).</summary>
public sealed record ImportPlay(string SourceKey, DateTimeOffset PlayedAt);

/// <summary>
/// The state of an account for one source item (<see cref="IImportSource.GetStatesAsync"/>), referring to the item only by
/// <see cref="SourceItemKey"/>. <see cref="WatchedAt"/> is the last change of "watched" (<c>null</c> = unknown, never
/// resets anything); <see cref="Rating"/> is 0 to 100.
/// </summary>
public sealed record ImportState(
    string SourceItemKey,
    bool Watched,
    DateTimeOffset? WatchedAt,
    int PlayCount,
    DateTimeOffset? LastPlayedAt,
    long PositionTicks,
    int? Rating,
    IReadOnlyList<ImportPlay> Plays);

/// <summary>
/// The filter of <see cref="IImportSource.GetStatesAsync"/>: <see cref="Since"/> only changes and plays after it
/// (<c>null</c> = all), <see cref="SourceItemKeys"/> only these items (<c>null</c> = all of the libraries),
/// <see cref="Counters"/> the counters of this query, created by the host and filled by the source (<c>null</c> = none).
/// </summary>
public sealed record ImportStateQuery(
    IReadOnlyCollection<string> LibraryKeys,
    DateTimeOffset? Since = null,
    IReadOnlyCollection<string>? SourceItemKeys = null,
    ImportReadCounters? Counters = null);

/// <summary>
/// The counters of one query. One object per call, never state on the source (several runs of different sources run at
/// once). Thread-safe. The host copies them to the run only when the call succeeded.
/// </summary>
public sealed class ImportReadCounters
{
    private long _playsWithoutSourceItem;
    private long _skippedEntries;

    /// <summary>Plays without a source item (for example of deleted items); they are not in <see cref="ImportState.Plays"/>.</summary>
    public long PlaysWithoutSourceItem => Interlocked.Read(ref _playsWithoutSourceItem);

    /// <summary>Entries of the source the source deliberately does not map (unknown kind, missing required fields).</summary>
    public long SkippedEntries => Interlocked.Read(ref _skippedEntries);

    public void AddPlaysWithoutSourceItem(long count = 1) => Interlocked.Add(ref _playsWithoutSourceItem, count);

    public void AddSkippedEntries(long count = 1) => Interlocked.Add(ref _skippedEntries, count);
}

/// <summary>A running play in the source.</summary>
public sealed record ImportActivity(string AccountKey, string SourceItemKey, long PositionTicks);

/// <summary>An external id of a watchlist title; one title may carry several of one provider.</summary>
public sealed record ImportExternalId(string Provider, string Value);

/// <summary>
/// One watchlist entry: <see cref="Kind"/> (<see cref="ImportWatchlistKinds"/>), title, year, the external ids the source
/// knows and when it was put on the list, if the source says so. The host picks the catalogue id among the ids.
/// </summary>
public sealed record ImportWatchlistEntry(string Kind, string Title, int? Year, IReadOnlyList<ImportExternalId> ExternalIds, DateTimeOffset? AddedAt);

/// <summary>A read watchlist; <see cref="Private"/> = the source refused it (privacy setting of the account).</summary>
public sealed record ImportWatchlistRead(IReadOnlyList<ImportWatchlistEntry> Entries, bool Private)
{
    public static ImportWatchlistRead Hidden { get; } = new([], true);
}

/// <summary>Name and picture of an account for an invitation preset.</summary>
public sealed record ImportAccountProfile(string Name, Uri? Picture);

/// <summary>A new sign-in PIN: the user confirms <see cref="Code"/> at <see cref="AuthUrl"/>.</summary>
public sealed record ImportPin(string PinId, string Code, Uri AuthUrl, DateTimeOffset ExpiresAt);

/// <summary>
/// The answer of a PIN check: the token once the user confirmed, <see cref="Expired"/> when the PIN is gone or timed out.
/// <see cref="Token"/> stays out of <see cref="object.ToString"/>.
/// </summary>
public sealed record ImportPinCheck(string? Token, bool Expired)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Expired = ").Append(Expired);
        return true;
    }
}

/// <summary>The signed-in account of the source.</summary>
public sealed record ImportIdentity(string AccountId, string Name);

/// <summary>
/// A server of the signed-in user. <see cref="AccessToken"/> never leaves the server: not serialized, not in
/// <see cref="object.ToString"/>.
/// </summary>
public sealed record ImportServer(string MachineIdentifier, string Name, bool Owned, [property: JsonIgnore] string? AccessToken)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("MachineIdentifier = ").Append(MachineIdentifier).Append(", Name = ").Append(Name).Append(", Owned = ").Append(Owned);
        return true;
    }
}

/// <summary>A playlist of the signed-in user on a server, its entries as source item keys in order.</summary>
public sealed record ImportPlaylist(string Key, string Title, IReadOnlyList<string> SourceItemKeys);

/// <summary>
/// The outages of a source the host has its own code for (contract 1.11.0): <c>import.source_unreachable</c>,
/// <c>import.source_unauthorized</c>, <c>import.source_bad_response</c>, <c>import.source_rate_limited</c>.
/// </summary>
public enum ImportFailureReason
{
    /// <summary>No connection, no answer in time or an answer that broke off.</summary>
    Unreachable,

    /// <summary>The source refuses the credentials.</summary>
    Unauthorized,

    /// <summary>The source answers something that cannot be read.</summary>
    BadResponse,

    /// <summary>The source still refuses for too many requests after waiting.</summary>
    RateLimited,
}

/// <summary>
/// The source is not reachable or refuses (ADDONS.md 2.1). <see cref="Code"/> is local
/// (<see cref="ImportRules.FailureCodePattern"/>); the host reports it as <c>&lt;addonId&gt;.&lt;code&gt;</c> and fails the
/// run like an unreachable source. Any other exception counts as a failed addon call. Without a code it is
/// <see cref="DefaultCode"/>. With a <see cref="Reason"/> (contract 1.11.0) the host reports its own code and text of that
/// reason instead.
/// </summary>
public sealed class ImportSourceUnavailableException : Exception
{
    public const string DefaultCode = "unreachable";

    public ImportSourceUnavailableException()
        : this(DefaultCode, "The import source is not reachable.")
    {
    }

    public ImportSourceUnavailableException(string message)
        : this(DefaultCode, message)
    {
    }

    public ImportSourceUnavailableException(string message, Exception? innerException)
        : this(DefaultCode, message, innerException)
    {
    }

    public ImportSourceUnavailableException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    /// <summary>
    /// An outage the host has a code and a translated text for (contract 1.11.0). <see cref="Code"/> is
    /// <c>unreachable</c>, <c>unauthorized</c>, <c>bad_response</c> or <c>rate_limited</c>.
    /// </summary>
    public ImportSourceUnavailableException(ImportFailureReason reason, string message, Exception? innerException = null)
        : this(CodeOf(reason), message, innerException)
    {
        Reason = reason;
    }

    /// <summary>Why the source failed, <c>null</c> when only <see cref="Code"/> says it (contract 1.11.0).</summary>
    public ImportFailureReason? Reason { get; }

    private static string CodeOf(ImportFailureReason reason) => reason switch
    {
        ImportFailureReason.Unauthorized => "unauthorized",
        ImportFailureReason.BadResponse => "bad_response",
        ImportFailureReason.RateLimited => "rate_limited",
        _ => DefaultCode,
    };

    public string Code { get; }
}
