namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Sonarr- oder Radarr-Instanz (D20). Die URL setzt nur ein Admin (darf intern sein, ARCHITECTURE §5 SSRF).
/// Der API-Key liegt mit Data Protection verschlüsselt, das Webhook-Secret nur als Hash.
/// </summary>
public sealed class ArrInstance : Entity, IVersioned
{
    public ArrKind Kind { get; set; }

    public required string Name { get; set; }

    public required string BaseUrl { get; set; }

    public required string ApiKeyEncrypted { get; set; }

    /// <summary>JSON-Liste von <c>PathMapping (From, To)</c>, nie danach gefiltert.</summary>
    public string PathMappings { get; set; } = "[]";

    public bool RemoveEntryAfterDelete { get; set; }

    public string? WebhookSecretHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

public enum ArrKind
{
    Sonarr,
    Radarr,
}
