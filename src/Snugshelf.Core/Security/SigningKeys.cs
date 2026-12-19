namespace Snugshelf.Core.Security;

/// <summary>Wofür ein eigener Schlüssel signiert (ARCHITECTURE §9 „Schlüssel“). Jeder Zweck hat seinen eigenen Ring.</summary>
public enum SigningKeyPurpose
{
    /// <summary>JWT-Signatur der Access-Tokens (T10), <c>kid</c> im Header.</summary>
    AccessToken,

    /// <summary>HMAC der signierten Medien-URLs <c>?st=</c> und der Bild-Tokens (D17, T13).</summary>
    MediaUrl,
}

/// <summary>
/// Ein eigener Schlüssel mit <c>kid</c>. <see cref="RetiresAt"/> ist leer, solange er der aktuelle ist. Nach einer
/// regulären Rotation bleibt er bis <see cref="RetiresAt"/> zum Prüfen gültig (48 h Überlappung).
/// </summary>
public sealed record SigningKey(string Kid, ReadOnlyMemory<byte> Material, DateTimeOffset CreatedAt, DateTimeOffset? RetiresAt)
{
    public bool IsValidAt(DateTimeOffset now) => RetiresAt is not { } retires || now < retires;
}

/// <summary>
/// Lesender Zugriff auf die eigenen Schlüssel in <c>/config/keys</c>. Signiert wird immer mit <see cref="Current"/>,
/// geprüft wird über <see cref="Find"/> mit der <c>kid</c> aus dem Token.
/// </summary>
public interface ISigningKeys
{
    /// <summary>Der Schlüssel, mit dem neue Tokens signiert werden.</summary>
    SigningKey Current(SigningKeyPurpose purpose);

    /// <summary>Der Schlüssel zu <paramref name="kid"/>, falls er jetzt noch gültig ist, sonst <c>null</c>.</summary>
    SigningKey? Find(SigningKeyPurpose purpose, string kid);

    /// <summary>Alle jetzt gültigen Schlüssel, der aktuelle zuerst.</summary>
    IReadOnlyList<SigningKey> Valid(SigningKeyPurpose purpose);
}

/// <summary>Wie eine Rotation mit den bisherigen Schlüsseln umgeht.</summary>
public enum KeyRotationMode
{
    /// <summary>Regulär (Timer <c>key-rotation</c>): Der bisherige Schlüssel bleibt 48 h gültig.</summary>
    Overlapping,

    /// <summary>Sofort-Rotation (D33, T12): Alle bisherigen Schlüssel sind sofort ungültig.</summary>
    Immediate,
}

/// <summary>Neue <c>kid</c>s nach einer Rotation.</summary>
public sealed record KeyRotationResult(string AccessTokenKid, string MediaUrlKid, DateTimeOffset RotatedAt);

/// <summary>
/// Rotiert JWT- und HMAC-Schlüssel gemeinsam unter dem Lock <c>keys</c>. Der Pseudonym-Schlüssel rotiert nie (D37).
/// </summary>
public interface IKeyRotation
{
    Task<KeyRotationResult> RotateAsync(KeyRotationMode mode, CancellationToken cancellationToken);
}
