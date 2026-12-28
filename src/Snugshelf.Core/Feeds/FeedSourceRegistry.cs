namespace Snugshelf.Core.Feeds;

/// <summary>
/// The feed sources of this start (decision 12): addons in load order, one source each. Frozen once in start step 8a; every
/// member throws <see cref="InvalidOperationException"/> before. The instances: <c>Snugshelf.Integrations</c>
/// <c>IFeedSources</c>.
/// </summary>
public interface IFeedSourceRegistry
{
    bool IsFrozen { get; }

    IReadOnlyList<FeedSourceInfo> All { get; }

    /// <summary>The feed source of <paramref name="addonId"/> at this start, available or not; <c>null</c> when it registers none.</summary>
    FeedSourceInfo? Find(string addonId);

    /// <summary>The feed sources whose addon is available in <paramref name="snapshot"/>, in registry order.</summary>
    IReadOnlyList<FeedSourceInfo> Available(FeedSourceSnapshot snapshot);

    /// <summary>The feed source of <paramref name="addonId"/> when its addon is available in <paramref name="snapshot"/>; <c>null</c> otherwise.</summary>
    FeedSourceInfo? AvailableFor(FeedSourceSnapshot snapshot, string addonId);

    /// <summary>The available feed sources serving libraries of <paramref name="libraryType"/>, in registry order.</summary>
    IReadOnlyList<FeedSourceInfo> ForLibraryType(string libraryType, FeedSourceSnapshot snapshot);
}

/// <summary>The frozen feed sources; the host freezes it after loading the addons.</summary>
public sealed class FeedSourceRegistry : IFeedSourceRegistry
{
    private Frozen? _frozen;

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<FeedSourceInfo> All => State.Infos;

    public FeedSourceInfo? Find(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return State.ByAddon.GetValueOrDefault(addonId);
    }

    public IReadOnlyList<FeedSourceInfo> Available(FeedSourceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. State.Infos.Where(i => snapshot.IsAddonAvailable(i.AddonId))];
    }

    public FeedSourceInfo? AvailableFor(FeedSourceSnapshot snapshot, string addonId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Find(addonId) is { } info && snapshot.IsAddonAvailable(info.AddonId) ? info : null;
    }

    public IReadOnlyList<FeedSourceInfo> ForLibraryType(string libraryType, FeedSourceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        return [.. Available(snapshot).Where(i => i.Serves(libraryType))];
    }

    /// <summary>Fixes the feed sources of this start; throws for an addon with two sources, a source without library types and when called twice.</summary>
    public void Freeze(IReadOnlyList<FeedSourceInfo> infos)
    {
        ArgumentNullException.ThrowIfNull(infos);
        var byAddon = new Dictionary<string, FeedSourceInfo>(StringComparer.Ordinal);
        foreach (var info in infos)
        {
            ArgumentNullException.ThrowIfNull(info);
            if (info.LibraryTypes.Count == 0)
                throw new InvalidOperationException($"The feed source '{info.Name}' of {info.AddonId} serves no library type.");
            if (!byAddon.TryAdd(info.AddonId, info))
                throw new InvalidOperationException($"The addon {info.AddonId} registers a second feed source '{info.Name}'.");
        }
        if (Interlocked.CompareExchange(ref _frozen, new Frozen([.. infos], byAddon), null) is not null)
            throw new InvalidOperationException("The feed source registry is frozen already.");
    }

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException("The feed source registry is read before start step 8a froze it.");

    private sealed record Frozen(IReadOnlyList<FeedSourceInfo> Infos, IReadOnlyDictionary<string, FeedSourceInfo> ByAddon);
}
