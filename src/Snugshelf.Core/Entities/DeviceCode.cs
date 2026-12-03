namespace Snugshelf.Core.Entities;

/// <summary>
/// Device code login modeled on RFC 8628 (D9, D138). Device code and user code are stored only as SHA-256 hex.
/// <see cref="RequestIp"/> is personal data and goes with the row 30 days after <see cref="ExpiresAt"/>.
/// </summary>
public sealed class DeviceCode : Entity, IVersioned
{
    public const int HashLength = 64;
    public const int MaxRequestIpLength = 45;
    public const int MaxRequestPartitionLength = 64;

    public required string DeviceCodeHash { get; set; }

    /// <summary>Unique among open codes only, so the index is not unique.</summary>
    public required string UserCodeHash { get; set; }

    public required string DeviceName { get; set; }

    public required string Platform { get; set; }

    public string? AppVersion { get; set; }

    public required string RequestIp { get; set; }

    public required string RequestPartition { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? LastPolledAt { get; set; }

    /// <summary><c>null</c> after the approver was deleted; such a code is invalid.</summary>
    public Guid? ApprovedBy { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    public long? ApprovedUserGeneration { get; set; }

    public DateTimeOffset? DeniedAt { get; set; }

    public DateTimeOffset? RedeemedAt { get; set; }

    public Guid? DeviceId { get; set; }

    public long Version { get; set; }
}
