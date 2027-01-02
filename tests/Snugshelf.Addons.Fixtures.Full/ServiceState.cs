using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The store rows behind <c>bookshop</c> and <c>vault</c> (global scope, camel-case JSON). Tests write them through
/// <c>PUT state</c> and read them through <c>GET store/global/{key}</c>.
/// </summary>
public static class ServiceState
{
    /// <summary>A list of <see cref="BookshopEntry"/>: the entries sends added.</summary>
    public const string BookshopEntries = "bookshop:entries";

    /// <summary>A number from 0 to 1: the download progress of every known entry; absent means no download.</summary>
    public const string BookshopProgress = "bookshop:progress";

    /// <summary>A list of <see cref="BookshopHolding"/>: the titles every bookshop service holds.</summary>
    public const string BookshopHoldings = "bookshop:holdings";

    /// <summary>A list of <see cref="VaultFile"/>: the files the vault knows.</summary>
    public const string VaultFiles = "vault:files";

    /// <summary>A list of entry keys <c>RemoveEntryAfterDeleteAsync</c> removed, in call order.</summary>
    public const string VaultRemoved = "vault:removed";

    // Own options: JsonSerializerOptions.Default caches addon types process-wide and keeps the load context alive.
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<T?> ReadAsync<T>(IAddonStore store, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var entry = await store.GetAsync(AddonStoreTarget.Global(), key, cancellationToken);
        return entry is null ? default : entry.Value.Deserialize<T>(Json);
    }

    public static async Task<IReadOnlyList<T>> ReadListAsync<T>(IAddonStore store, string key, CancellationToken cancellationToken) =>
        await ReadAsync<List<T>>(store, key, cancellationToken) ?? [];

    public static async Task WriteAsync<T>(IAddonStore store, string key, T value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var result = await store.SetAsync(AddonStoreTarget.Global(), key, JsonSerializer.SerializeToElement(value, Json), null, cancellationToken);
        if (!result.IsOk)
            throw new InvalidOperationException($"'{key}' could not be written: {result.Status}.");
    }

    /// <summary>Reads the list under <paramref name="key"/>, changes it and writes it back with the read version (retried on a conflict).</summary>
    public static async Task<TResult> UpdateListAsync<T, TResult>(IAddonStore store, string key, Func<List<T>, TResult> change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(change);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var entry = await store.GetAsync(AddonStoreTarget.Global(), key, cancellationToken);
            var list = entry?.Value.Deserialize<List<T>>(Json) ?? [];
            var result = change(list);
            var write = await store.SetAsync(AddonStoreTarget.Global(), key, JsonSerializer.SerializeToElement(list, Json),
                entry?.Version ?? AddonStoreVersions.Absent, cancellationToken);
            if (write.IsOk)
                return result;
            if (write.Status is not (AddonStoreStatus.Conflict or AddonStoreStatus.NotFound))
                throw new InvalidOperationException($"'{key}' could not be written: {write.Status}.");
        }
        throw new InvalidOperationException($"'{key}' stayed contended.");
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies below it (ordinal, either separator).</summary>
    public static bool IsUnder(string path, string folder)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(folder);
        var root = folder.TrimEnd('/', '\\');
        if (root.Length == 0)
            return path.StartsWith('/') || path.StartsWith('\\');
        return string.Equals(path.TrimEnd('/', '\\'), root, StringComparison.Ordinal)
            || (path.Length > root.Length && path.StartsWith(root, StringComparison.Ordinal) && path[root.Length] is '/' or '\\');
    }
}

/// <summary>
/// An entry of <c>bookshop</c>: its key, the content kind and catalogue id it was sent for, and its <see cref="State"/>
/// (<c>incomplete</c>, <c>complete</c> or <c>gone</c>).
/// </summary>
public sealed record BookshopEntry(string EntryKey, string ContentKind, string CatalogueProviderId, string CatalogueKey, string State = BookshopEntry.Incomplete)
{
    public const string Incomplete = "incomplete";
    public const string Complete = "complete";
    public const string Gone = "gone";

    public static bool IsState(string? value) => value is Incomplete or Complete or Gone;
}

/// <summary>A title every <c>bookshop</c> service holds; <see cref="HeldSeasons"/> is <c>null</c> for a movie.</summary>
public sealed record BookshopHolding(
    string EntryKey,
    string ContentKind,
    IReadOnlyDictionary<string, string> CatalogueIds,
    string QualityKey,
    IReadOnlyList<int>? HeldSeasons = null);

/// <summary>
/// A file the <c>vault</c> knows: a local path owned by the vault service whose roots contain it, with its entry and file
/// key, the monitored flag, the date added, the size (the file's size on disk when absent) and an optional season and episode.
/// </summary>
public sealed record VaultFile(
    string LocalPath,
    string EntryKey,
    string FileKey,
    bool Monitored = true,
    DateTimeOffset? DateAdded = null,
    long? Size = null,
    int? Season = null,
    int? Episode = null);

/// <summary>
/// The failure modes of the service, import and feed members, an addon singleton set through <c>PUT state</c> (<c>modes</c>,
/// member to mode; the whole set is replaced). <see cref="Throw"/> throws, <see cref="Slow"/> waits on the injected clock past
/// the host's limit (asynchronous members only), <see cref="BadKey"/> returns an invalid value (an invalid key where the member
/// returns one), <see cref="AfterPrefix"/> plus a number of seconds waits that long on the injected clock and then answers
/// normally, <see cref="EachPrefix"/> (only <see cref="FullImportSource.Lists"/>) waits that long before every element and
/// before the end of the list. <see cref="BadEngine"/> (only <c>fullfeed.play</c>) returns an engine the manifest does not declare,
/// <see cref="Invalid"/> (only <c>fullfeed.resolve</c>) returns <c>Invalid("bad-input")</c>. Kept in memory, so a restart
/// clears them.
/// </summary>
public sealed class ServiceModes
{
    public const string Throw = "throw";
    public const string Slow = "slow";
    public const string BadKey = "badKey";
    public const string BadEngine = "badEngine";
    public const string Invalid = "invalid";

    public const string AfterPrefix = "after:";
    public const string EachPrefix = "each:";

    /// <summary>An entry or file key outside the contract's key rule.</summary>
    public const string InvalidKey = "bad key!";

    /// <summary>An import key outside every <c>ImportRules</c> key rule (a control character).</summary>
    public const string InvalidImportKey = "bad\u0007key";

    public static readonly TimeSpan SlowDelay = TimeSpan.FromHours(1);

    public static IReadOnlySet<string> ModeNames { get; } = new HashSet<string>(StringComparer.Ordinal) { Throw, Slow, BadKey, BadEngine, Invalid };

    /// <summary>The member each mode outside <see cref="Throw"/>, <see cref="Slow"/> and <see cref="BadKey"/> is limited to.</summary>
    public static IReadOnlyDictionary<string, string> OnlyFor { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [BadEngine] = FullFeedSource.PlayMember,
        [Invalid] = FullFeedSource.ResolveMember,
    };

    public static IReadOnlySet<string> Members { get; } = new HashSet<string>(
    [
        BookshopBackend.ValidateTargetMember, BookshopBackend.ValidateOverridesMember, BookshopBackend.IsActiveMember,
        BookshopBackend.SendMember, BookshopBackend.EntryStatesMember, BookshopBackend.QueueMember, BookshopBackend.HoldingsMember,
        BookshopBackend.HoldingQualityMember, BookshopBackend.AdvancedOptionsMember, BookshopBackend.WebhookMember,
        VaultManager.OwnershipChangeMember, VaultManager.CoverageMember, VaultManager.SnapshotMember, VaultManager.ResolveMember,
        VaultManager.MonitoredMember, VaultManager.MonitoredRefsMember, VaultManager.EntryFilesMember, VaultManager.DeleteMember,
        VaultManager.ActionMember, VaultManager.RemoveEntryMember, VaultManager.DateAddedMember, VaultManager.WebhookMember,
        .. FullImportSource.Members,
        FullFeedSource.ResolveMember, FullFeedSource.FetchMember, FullFeedSource.PlayMember,
    ], StringComparer.Ordinal);

    /// <summary>Whether <paramref name="mode"/> may be set on <paramref name="member"/>.</summary>
    public static bool Allows(string member, string mode) =>
        Members.Contains(member)
        && (ModeNames.Contains(mode) || Delay(mode, AfterPrefix) is not null || (Delay(mode, EachPrefix) is not null && FullImportSource.Lists.Contains(member)))
        && (!OnlyFor.TryGetValue(mode, out var only) || only == member);

    private static TimeSpan? Delay(string? mode, string prefix) =>
        mode?.StartsWith(prefix, StringComparison.Ordinal) == true
        && int.TryParse(mode.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private readonly ConcurrentDictionary<string, string> _modes = new(StringComparer.Ordinal);

    public void Replace(IReadOnlyDictionary<string, string> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        _modes.Clear();
        foreach (var (member, mode) in modes)
            _modes[member] = mode;
    }

    public IReadOnlyDictionary<string, string> Current => new SortedDictionary<string, string>(_modes, StringComparer.Ordinal);

    /// <summary>Applies the mode of an asynchronous member; <c>true</c> when it is to return an invalid value.</summary>
    public async Task<bool> BehaveAsync(string member, TimeProvider time, CancellationToken cancellationToken) =>
        await ApplyAsync(member, time, cancellationToken) == BadKey;

    /// <summary>
    /// Applies <see cref="Throw"/> and <see cref="Slow"/> of an asynchronous member and returns the mode the member still acts
    /// on (<see cref="BadKey"/>, <see cref="BadEngine"/>, <see cref="Invalid"/>), else <c>null</c>.
    /// </summary>
    public async Task<string?> ApplyAsync(string member, TimeProvider time, CancellationToken cancellationToken)
    {
        switch (_modes.GetValueOrDefault(member))
        {
            case Throw:
                throw new InvalidOperationException($"{member} is switched to fail.");
            case Slow:
                await Task.Delay(SlowDelay, time, cancellationToken);
                return null;
            case { } mode when (Delay(mode, AfterPrefix) ?? Delay(mode, EachPrefix)) is { } delay:
                await Task.Delay(delay, time, cancellationToken);
                return null;
            case { } mode:
                return mode;
            default:
                return null;
        }
    }

    /// <summary>The wait of <see cref="EachPrefix"/> after an element of a list, read anew each time.</summary>
    public Task PaceAsync(string member, TimeProvider time, CancellationToken cancellationToken) =>
        Delay(_modes.GetValueOrDefault(member), EachPrefix) is { } delay ? Task.Delay(delay, time, cancellationToken) : Task.CompletedTask;

    /// <summary>Applies the mode of a synchronous member (<see cref="Slow"/> has no effect); <c>true</c> for an invalid value.</summary>
    public bool Behave(string member) => _modes.GetValueOrDefault(member) switch
    {
        Throw => throw new InvalidOperationException($"{member} is switched to fail."),
        BadKey => true,
        _ => false,
    };
}
