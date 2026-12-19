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
    /// <summary>Addon ids in id order for a <c>contributes</c> key (<c>hubs</c>, <c>libraryTypes</c>, ...).</summary>
    Task<IReadOnlyList<string>> ForAsync(string key, CancellationToken cancellationToken = default);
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
}
