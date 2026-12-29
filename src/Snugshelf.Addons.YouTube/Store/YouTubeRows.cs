using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube;

/// <summary>How a write of a store row ended.</summary>
internal enum YouTubeWrite
{
    /// <summary>The stored state is the wanted one, also when it already was.</summary>
    Done,

    /// <summary>The link is not the one the operation started with; nothing is written.</summary>
    Refused,

    /// <summary>The value or the addon's total is over its limit; nothing is written.</summary>
    Full,

    /// <summary>Other writers were faster <see cref="YouTubeRows.MaxAttempts"/> times; nothing is written.</summary>
    Busy,
}

/// <summary>What a writer decides about the row it has just read.</summary>
internal readonly record struct YouTubeChange<T>
    where T : class
{
    private YouTubeChange(YouTubeWrite outcome, bool isWrite, T? value)
    {
        Outcome = outcome;
        IsWrite = isWrite;
        Value = value;
    }

    /// <summary>The outcome without a write.</summary>
    public YouTubeWrite Outcome { get; }

    public bool IsWrite { get; }

    /// <summary>The new value of a write, <c>null</c> deletes the row.</summary>
    public T? Value { get; }

    public static YouTubeChange<T> Keep { get; } = new(YouTubeWrite.Done, false, null);

    public static YouTubeChange<T> Refuse { get; } = new(YouTubeWrite.Refused, false, null);

    public static YouTubeChange<T> Delete { get; } = new(YouTubeWrite.Done, true, null);

    public static YouTubeChange<T> Write(T value) => new(YouTubeWrite.Done, true, value);
}

/// <summary>
/// Reads and versioned writes of the addon's rows on any <see cref="IAddonStore"/>, the own one or one bound to a transaction.
/// The JSON is that of the host's data copy: camelCase, null members written, times in UTC with at most microseconds.
/// </summary>
internal static class YouTubeRows
{
    public const int MaxAttempts = 20;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static async Task<T?> ReadAsync<T>(IAddonStore store, AddonStoreTarget target, string key, CancellationToken cancellationToken)
        where T : class
    {
        var entry = await store.GetAsync(target, key, cancellationToken).ConfigureAwait(false);
        return entry is null ? null : Parse<T>(entry);
    }

    /// <summary>
    /// Reads the row, asks <paramref name="decide"/> and writes with the version just read; after a conflict everything
    /// repeats, so <paramref name="decide"/> always sees the row it replaces and may run several times.
    /// </summary>
    public static async Task<YouTubeWrite> ChangeAsync<T>(IAddonStore store, AddonStoreTarget target, string key, Func<T?, YouTubeChange<T>> decide,
        CancellationToken cancellationToken)
        where T : class
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var entry = await store.GetAsync(target, key, cancellationToken).ConfigureAwait(false);
            var change = decide(entry is null ? null : Parse<T>(entry));
            if (!change.IsWrite || (change.Value is null && entry is null))
                return change.Outcome;
            switch (await WriteAsync(store, target, key, change.Value, entry, cancellationToken).ConfigureAwait(false))
            {
                case AddonStoreStatus.Ok:
                    return YouTubeWrite.Done;
                case AddonStoreStatus.StoreLimit:
                    return YouTubeWrite.Full;
            }
        }
        return YouTubeWrite.Busy;
    }

    /// <summary>
    /// <see cref="ChangeAsync"/> for a row that others may delete and create again meanwhile. Versions start at 1 again then,
    /// so a write can hit a later row with the version it expects; such a row is told by its committed value, put back, and
    /// everything repeats. The row stays locked until the transaction of <paramref name="bound"/> ends.
    /// </summary>
    /// <param name="committed">The addon's own store, which does not see the transaction of <paramref name="bound"/>.</param>
    public static async Task<YouTubeWrite> ChangeExactAsync<T>(IAddonStore committed, IAddonStore bound, AddonStoreTarget target, string key,
        Func<T?, YouTubeChange<T>> decide, CancellationToken cancellationToken)
        where T : class
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var read = await bound.GetAsync(target, key, cancellationToken).ConfigureAwait(false);
            var change = decide(read is null ? null : Parse<T>(read));
            if (!change.IsWrite || (change.Value is null && read is null))
                return change.Outcome;
            var status = await WriteAsync(bound, target, key, change.Value, read, cancellationToken).ConfigureAwait(false);
            if (status == AddonStoreStatus.StoreLimit)
                return YouTubeWrite.Full;
            if (status != AddonStoreStatus.Ok)
                continue;
            var replaced = read is null ? null : await committed.GetAsync(target, key, cancellationToken).ConfigureAwait(false);
            // Another version = this transaction had written the row before, so nobody else could.
            if (replaced is null || replaced.Version != read!.Version || replaced.Value.GetRawText() == read.Value.GetRawText())
                return YouTubeWrite.Done;
            await bound.SetAsync(target, key, replaced.Value, null, cancellationToken).ConfigureAwait(false);
        }
        return YouTubeWrite.Busy;
    }

    public static JsonElement ToJson<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    public static int SizeInBytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options).Length;

    public static T Parse<T>(AddonStoreEntry entry)
        where T : class
    {
        try
        {
            return entry.Value.Deserialize<T>(Options) ?? throw Unreadable(entry, null);
        }
        catch (JsonException e)
        {
            // The host answers a JsonException of a handler as a bad request of the caller.
            throw Unreadable(entry, e);
        }
    }

    /// <summary><see cref="Parse"/> for lists over several users: <c>null</c> for a row that cannot be read, so the others go on.</summary>
    public static T? TryParse<T>(AddonStoreEntry entry)
        where T : class
    {
        try
        {
            return entry.Value.Deserialize<T>(Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The current time as the store keeps it.</summary>
    public static DateTimeOffset Now(TimeProvider time) => Truncate(time.GetUtcNow());

    public static DateTimeOffset Truncate(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }

    private static async Task<AddonStoreStatus> WriteAsync<T>(IAddonStore store, AddonStoreTarget target, string key, T? value, AddonStoreEntry? read,
        CancellationToken cancellationToken)
        where T : class =>
        value is null
            ? await store.DeleteAsync(target, key, read!.Version, cancellationToken).ConfigureAwait(false)
            : (await store.SetAsync(target, key, ToJson(value), read?.Version ?? AddonStoreVersions.Absent, cancellationToken).ConfigureAwait(false)).Status;

    private static InvalidOperationException Unreadable(AddonStoreEntry entry, Exception? cause) =>
        new($"The store row {entry.Key} cannot be read.", cause);
}
