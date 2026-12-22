namespace Snugshelf.Addons.Abstractions.Security;

/// <summary>
/// Secrets of the addon (host service): encrypted with the server's keys under a purpose of this addon, never listed by
/// the store, never exported and not counted against the store limit. Names follow <see cref="AddonNames"/>.
/// <para>A user secret (for example a per-user token of an external service) belongs to one user: another user's
/// secret of the same name is a different value, and the host deletes every secret of a user with that user.</para>
/// </summary>
public interface IAddonSecrets
{
    /// <summary>The secret, or <c>null</c> when none is stored under <paramref name="name"/>.</summary>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    Task SetAsync(string name, string value, CancellationToken cancellationToken = default);

    /// <summary>True when a secret was deleted.</summary>
    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>The user's secret, or <c>null</c> when none is stored under <paramref name="name"/> for that user.</summary>
    Task<string?> GetForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default);

    /// <summary>Stores the user's secret; false, and nothing written, when the user does not exist.</summary>
    Task<bool> SetForUserAsync(Guid userId, string name, string value, CancellationToken cancellationToken = default);

    /// <summary>True when a secret of the user was deleted.</summary>
    Task<bool> DeleteForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default);
}
