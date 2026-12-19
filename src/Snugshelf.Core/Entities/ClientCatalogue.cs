namespace Snugshelf.Core.Entities;

/// <summary>
/// A registered client catalogue of blocks and engines (VIEWS.md 6.2), stored once per SHA-256 of its normalized JSON.
/// No user reference, so no purge, merge, export or deletion part.
/// </summary>
public sealed class ClientCatalogue : Entity
{
    public const int HashLength = 64;

    /// <summary>Lowercase hex SHA-256 of <see cref="Document"/>.</summary>
    public required string Hash { get; set; }

    /// <summary>The normalized catalogue JSON.</summary>
    public required string Document { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastUsedAt { get; set; }
}
