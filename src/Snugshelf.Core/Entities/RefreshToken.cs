namespace Snugshelf.Core.Entities;

/// <summary>
/// Ein Refresh-Token (ARCHITECTURE §7, D29). In der DB steht nur <see cref="Hash"/>. Jeder Refresh ersetzt das Token
/// durch einen Nachfolger derselben <see cref="FamilyId"/>. Ersetzte und widerrufene Zeilen bleiben bis
/// <see cref="ExpiresAt"/>, damit ein älteres Token der Familie die Reuse-Erkennung auslöst.
/// </summary>
public sealed class RefreshToken : Entity, IVersioned
{
    public Guid DeviceId { get; set; }

    /// <summary>Alle Nachfolger eines Logins. Die Reuse-Erkennung widerruft die ganze Familie.</summary>
    public Guid FamilyId { get; set; }

    /// <summary>SHA-256 des Klartexts, hex. Unique.</summary>
    public required string Hash { get; set; }

    /// <summary><c>TokenGeneration</c> des Users bei der Ausgabe. Weicht sie ab, ist das Token ungültig.</summary>
    public long UserTokenGeneration { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReplacedAt { get; set; }

    public Guid? ReplacedById { get; set; }

    /// <summary>Widerrufen durch Logout, Reuse-Erkennung oder Widerruf des Devices.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Gleitend: jeder Refresh setzt beim Nachfolger <c>jetzt + Auth:RefreshDays</c>.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public long Version { get; set; }
}
