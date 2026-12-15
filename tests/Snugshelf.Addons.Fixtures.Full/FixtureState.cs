using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>Run counters and behaviour switches of the fixture, kept as global store rows.</summary>
public static class FixtureState
{
    /// <summary><c>count:&lt;name&gt;</c> holds a JSON number, raised by one per run of a handler.</summary>
    public const string CounterPrefix = "count:";

    /// <summary><c>last:&lt;name&gt;</c> holds the last event or call a handler saw.</summary>
    public const string LastPrefix = "last:";

    /// <summary>A row <c>switch:&lt;name&gt;</c> (any value) turns a behaviour on; tests may also write it before a start.</summary>
    public const string SwitchPrefix = "switch:";

    public const string HealthThrows = "health-throws";
    public const string HealthDegraded = "health-degraded";
    public const string FailUserDeletion = "fail-user-deletion";
    public const string FailPurge = "fail-purge";
    public const string FailMerge = "fail-merge";
    public const string FailUpgrade = "fail-upgrade";
    public const string ThemeThrows = "theme-throws";

    /// <summary><c>throw-&lt;event&gt;</c> makes the subscription to that event throw (<c>item-purged</c>, ...).</summary>
    public static string ThrowOn(string eventName) => "throw-" + eventName;

    public static async Task IncrementAsync(IAddonStore store, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var entryName = CounterPrefix + name;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var entry = await store.GetAsync(AddonStoreTarget.Global(), entryName, cancellationToken);
            var next = (entry?.Value.GetInt32() ?? 0) + 1;
            var result = await store.SetAsync(
                AddonStoreTarget.Global(), entryName, FullAddon.ToElement(next), entry?.Version ?? AddonStoreVersions.Absent, cancellationToken);
            if (result.IsOk)
                return;
            if (result.Status is not (AddonStoreStatus.Conflict or AddonStoreStatus.NotFound))
                throw new InvalidOperationException($"Counter '{name}' could not be written: {result.Status}.");
        }
        throw new InvalidOperationException($"Counter '{name}' stayed contended.");
    }

    public static async Task SetLastAsync<T>(IAddonStore store, string name, T value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var result = await store.SetAsync(AddonStoreTarget.Global(), LastPrefix + name, FullAddon.ToElement(value), null, cancellationToken);
        if (!result.IsOk)
            throw new InvalidOperationException($"'{LastPrefix}{name}' could not be written: {result.Status}.");
    }

    public static async Task<bool> IsOnAsync(IAddonStore store, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return await store.GetAsync(AddonStoreTarget.Global(), SwitchPrefix + name, cancellationToken) is not null;
    }

    public static async Task<IReadOnlyDictionary<string, int>> CountersAsync(IAddonStore store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var counters = new SortedDictionary<string, int>(StringComparer.Ordinal);
        string? after = null;
        do
        {
            var page = await store.ListAsync(AddonStoreTarget.Global(), CounterPrefix, after, IAddonStore.MaxPageSize, cancellationToken);
            foreach (var entry in page.Entries)
                counters[entry.Key[CounterPrefix.Length..]] = entry.Value.GetInt32();
            after = page.NextAfterKey;
        }
        while (after is not null);
        return counters;
    }
}
