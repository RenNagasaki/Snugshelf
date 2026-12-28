using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// Which addons serve an extension point (work package scope item 6, host-only): loaded in this start, still enabled
/// (an addon disabled since the start keeps running until the restart, but no longer counts) and listing the key in
/// <c>contributes</c>. Wave 2 builds the rules of ADDONS.md 9.2 on it.
/// </summary>
public interface IAddonAvailability
{
    /// <summary>Addon ids in load order for a <c>contributes</c> key (<c>hubs</c>, <c>libraryTypes</c>, ...).</summary>
    Task<IReadOnlyList<string>> ForAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// One answer for every key at once (a view request takes one, D168 (5)); no database read while no loaded addon
    /// contributes any of <paramref name="keys"/>.
    /// </summary>
    Task<AddonAvailabilitySnapshot> SnapshotAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default);
}

/// <summary>The loaded and enabled addons at one moment; <see cref="Has"/> adds the <c>contributes</c> key.</summary>
public sealed class AddonAvailabilitySnapshot(AddonRegistry? registry, IReadOnlySet<string> enabled)
{
    public static AddonAvailabilitySnapshot None { get; } = new(null, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Loaded in this start and enabled now.</summary>
    public bool IsEnabled(string addonId) => enabled.Contains(addonId);

    /// <summary>Enabled now and listing <paramref name="key"/> in <c>contributes</c>.</summary>
    public bool Has(string addonId, string key) =>
        enabled.Contains(addonId) && registry?.Find(addonId) is { } addon && addon.Manifest.Contributed(key).Count > 0;
}

public sealed class AddonAvailability(AddonRegistry registry, IDbContextFactory<SnugshelfDbContext> contexts) : IAddonAvailability
{
    public async Task<IReadOnlyList<string>> ForAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var candidates = registry.Addons.Where(a => a.Manifest.Contributed(key).Count > 0).Select(a => a.Id).ToList();
        if (candidates.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var enabled = await db.AddonStates.AsNoTracking().Where(a => candidates.Contains(a.AddonId) && a.Enabled).Select(a => a.AddonId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. candidates.Where(enabled.Contains)];
    }

    public async Task<AddonAvailabilitySnapshot> SnapshotAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var candidates = registry.Addons.Where(a => keys.Any(k => a.Manifest.Contributed(k).Count > 0)).Select(a => a.Id).ToList();
        if (candidates.Count == 0)
            return AddonAvailabilitySnapshot.None;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var enabled = await db.AddonStates.AsNoTracking().Where(a => candidates.Contains(a.AddonId) && a.Enabled).Select(a => a.AddonId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AddonAvailabilitySnapshot(registry, enabled.ToHashSet(StringComparer.Ordinal));
    }
}
