using System.Text.Json;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// The addon's own key-value store over the core table <c>AddonData</c> (ADDONS.md 6.2, host service). Keys are at most
/// 200 characters and never start with <c>$</c> (reserved for the host); an invalid key or target is a programming
/// error (<see cref="ArgumentException"/>). Limits and conflicts come back as results, never as exceptions. Inside a
/// lifecycle callback the store is bound to the core transaction.
/// </summary>
public interface IAddonStore
{
    public const int MaxKeyLength = 200;

    /// <summary>The largest value in UTF-8 bytes (256 KiB).</summary>
    public const int MaxValueBytes = 256 * 1024;

    /// <summary>The largest page of <see cref="ListAsync"/> and <see cref="ListUsersAsync"/>.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The entry, or <c>null</c> when the key does not exist.</summary>
    Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Entries whose key starts with <paramref name="keyPrefix"/> (taken literally, no wildcards), ordered by key, after
    /// <paramref name="afterKey"/> when given, at most <paramref name="limit"/> (1..<see cref="MaxPageSize"/>).
    /// </summary>
    Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// The entries of exactly <paramref name="key"/> in the user scope of every user that has it (contract 1.8.0), ordered
    /// by user id, after <paramref name="afterUserId"/> when given, at most <paramref name="limit"/> (1..<see cref="MaxPageSize"/>).
    /// User-item entries are not part of it, and secrets are never listed.
    /// </summary>
    Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the value. <paramref name="expectedVersion"/> <c>null</c> writes unconditionally, a version writes only when
    /// the stored row has it, <see cref="AddonStoreVersions.Absent"/> only when the key does not exist.
    /// </summary>
    Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes the key; with <paramref name="expectedVersion"/> only when the stored row has it.</summary>
    Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default);
}
