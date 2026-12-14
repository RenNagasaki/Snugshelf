namespace Snugshelf.Addons.Abstractions.Security;

/// <summary>
/// Secrets of the addon (host service): encrypted with the server's keys under a purpose of this addon, never listed by
/// the store, never exported and not counted against the store limit. Names follow <see cref="AddonNames"/>.
/// </summary>
public interface IAddonSecrets
{
    /// <summary>The secret, or <c>null</c> when none is stored under <paramref name="name"/>.</summary>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    Task SetAsync(string name, string value, CancellationToken cancellationToken = default);

    /// <summary>True when a secret was deleted.</summary>
    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default);
}
