namespace Snugshelf.Core.Entities;

/// <summary>Reset-Code eines Users (D42). Gilt einmal, ein neuer Code macht ältere ungültig. Ab M0 T11.</summary>
public sealed class PasswordResetCode : Entity, IVersioned
{
    public Guid UserId { get; set; }

    public required string CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public long Version { get; set; }
}
