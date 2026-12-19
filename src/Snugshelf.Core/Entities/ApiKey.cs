namespace Snugshelf.Core.Entities;

/// <summary>
/// API key of a user (D30, D33, D138). Every key has a device of its own (<see cref="DeviceId"/>, platform
/// <c>api-key</c>); only the SHA-256 hex of the key is stored. A deleted key keeps its row, so the hash stays known
/// until the retention removes its revoked device (cascade).
/// </summary>
public sealed class ApiKey : Entity
{
    public const int MaxNameLength = 64;
    public const int HashLength = 64;

    /// <summary>Equals the user of the device.</summary>
    public Guid UserId { get; set; }

    public Guid DeviceId { get; set; }

    public required string Name { get; set; }

    public required string Hash { get; set; }

    /// <summary>The user's <c>TokenGeneration</c> at creation; a raised generation makes the key invalid.</summary>
    public long UserTokenGeneration { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>
    /// The one validity rule of a key (D138 decision 3): not deleted, created in the user's current token generation,
    /// the user neither disabled nor system, and the key device never revoked.
    /// </summary>
    public static bool IsValid(DateTimeOffset? deletedAt, long keyGeneration, long userGeneration, bool userDisabled, bool userIsSystem,
        DateTimeOffset? deviceAccessRevokedAt) =>
        deletedAt is null && keyGeneration == userGeneration && !userDisabled && !userIsSystem && deviceAccessRevokedAt is null;
}
