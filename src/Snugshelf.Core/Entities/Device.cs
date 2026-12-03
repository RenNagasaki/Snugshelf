namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine App oder ein Browser eines Users (DATA_MODEL). Refresh-Tokens hängen am Device (FK <c>CASCADE</c>, D57).
/// <see cref="AccessRevokedAt"/> (D56): Widerruf, Reuse-Erkennung und Logout setzen ihn, Access-Tokens des Devices mit
/// <c>iatms</c> bis dahin sind ungültig.
/// </summary>
public sealed class Device : Entity, IVersioned
{
    public const int MaxNameLength = 100;
    public const int MaxPlatformLength = 40;
    public const int MaxAppVersionLength = 40;

    public Guid UserId { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// e.g. <c>web</c>, <c>ios</c>, <c>android-tv</c>; <c>api-key</c> only for the device of an <see cref="ApiKey"/>,
    /// a login never stores it (D138).
    /// </summary>
    public required string Platform { get; set; }

    public string? AppVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Über den Schreibpuffer, höchstens einmal je Stunde.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset? AccessRevokedAt { get; set; }

    /// <summary>D56: gültig nur, was nach dem Widerruf ausgestellt wurde, in Millisekunden.</summary>
    public static bool AccessAllowed(DateTimeOffset? accessRevokedAt, long issuedAtMs) =>
        accessRevokedAt is not { } revoked || issuedAtMs > revoked.ToUnixTimeMilliseconds();

    public long Version { get; set; }
}
