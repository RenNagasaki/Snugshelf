using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>The global keys of the host's store with its version rules.</summary>
internal sealed class FakeStore : IAddonStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AddonStoreEntry> _entries = new(StringComparer.Ordinal);

    public bool Full { get; init; }

    /// <summary>Awaited after a read has taken its value, so a test can hold readers back.</summary>
    public Func<Task>? AfterRead { get; set; }

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public JsonElement? this[string key]
    {
        get
        {
            lock (_gate)
                return _entries.TryGetValue(key, out var entry) ? entry.Value : null;
        }
    }

    public FakeStore With(string key, JsonElement value)
    {
        lock (_gate)
            _entries[key] = Entry(key, value, 7);
        return this;
    }

    public async Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default)
    {
        Assert.Equal(AddonStoreTarget.Global(), target);
        AddonStoreEntry? entry;
        lock (_gate)
        {
            Reads++;
            entry = _entries.GetValueOrDefault(key);
        }
        if (AfterRead is { } hold)
            await hold();
        return entry;
    }

    public Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        Assert.Equal(AddonStoreTarget.Global(), target);
        lock (_gate)
        {
            if (Full)
                return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.StoreLimit));
            var stored = _entries.GetValueOrDefault(key)?.Version ?? AddonStoreVersions.Absent;
            if (expectedVersion is { } expected && expected != stored)
                return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.Conflict));
            Writes++;
            _entries[key] = Entry(key, value, Math.Max(stored, 0) + 1);
            return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.Ok, _entries[key].Version));
        }
    }

    public Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    private static AddonStoreEntry Entry(string key, JsonElement value, long version) =>
        new(AddonStoreTarget.Global(), key, value, version, DateTimeOffset.UnixEpoch);
}
