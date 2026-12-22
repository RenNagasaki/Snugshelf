namespace Snugshelf.Addons.Abstractions.Services;

/// <summary>
/// The calling addon's service rows and their request targets (contract 1.5.0, ADDONS.md 6.3), a host service resolved from
/// the addon's provider. Every member sees only rows of the calling addon; an id of another addon's row behaves like an
/// unknown id. Settings and target settings are JSON the addon's own point implementation validates
/// (<see cref="Requests.IRequestBackend.ValidateTargetSettings"/> for targets). The secret is stored encrypted, the webhook
/// secret only as a hash: <see cref="IssueWebhookSecretAsync"/> returns the plain text once. <see cref="CreateAsync"/>
/// stores the points the addon registered for the kind at this start. An update that changes the base URL or, by the
/// media manager's <see cref="Managers.IMediaManager.IsOwnershipChange"/>, the ownership runs the host's change protocol
/// in the same transaction. Failures throw <see cref="AddonServiceException"/> with one of <see cref="AddonServiceCodes"/>.
/// </summary>
public interface IAddonServices
{
    /// <summary>The addon's services, of <paramref name="kind"/> only when given, ordered by name.</summary>
    Task<IReadOnlyList<ServiceRecord>> ListAsync(string? kind, CancellationToken cancellationToken);

    /// <summary>The service <paramref name="id"/>; <c>null</c> when it is unknown or belongs to another addon.</summary>
    Task<ServiceRecord?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Creates a service of a kind this addon registered at this start (else <see cref="AddonServiceCodes.KindUnknown"/>).</summary>
    Task<ServiceRecord> CreateAsync(ServiceInput input, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces name, base URL, settings and (when <see cref="ServiceInput.Secret"/> is set) the secret; a version other than
    /// <paramref name="expectedVersion"/> answers <see cref="AddonServiceCodes.Conflict"/>.
    /// </summary>
    Task<ServiceRecord> UpdateAsync(Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Deletes the service with its targets through the host's change protocol.</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The decrypted secret; <c>null</c> when the service has none.</summary>
    Task<string?> ReadSecretAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Issues a new webhook secret (256 bits) and returns it once in plain text; the previous one stops working.</summary>
    Task<string> IssueWebhookSecretAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The request targets of the service, ordered by content kind, quality and name.</summary>
    Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(Guid serviceId, CancellationToken cancellationToken);

    Task<ServiceTargetRecord> CreateTargetAsync(Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken);

    /// <summary>A version other than <paramref name="expectedVersion"/> answers <see cref="AddonServiceCodes.Conflict"/>.</summary>
    Task<ServiceTargetRecord> UpdateTargetAsync(Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion,
        CancellationToken cancellationToken);

    Task DeleteTargetAsync(Guid serviceId, Guid targetId, CancellationToken cancellationToken);
}

/// <summary>
/// A service row as the addon sees it: never the secret or the webhook secret, only whether they exist.
/// <see cref="Points"/> holds <see cref="ServiceRules.RequestBackend"/> and/or <see cref="ServiceRules.MediaManager"/>.
/// </summary>
public sealed record ServiceRecord(
    Guid Id,
    string Kind,
    string Name,
    string BaseUrl,
    string SettingsJson,
    IReadOnlyList<string> Points,
    bool HasSecret,
    bool HasWebhookSecret,
    long Version);

/// <summary>A service to create or update; <see cref="Secret"/> <c>null</c> keeps the stored one (none on create).</summary>
public sealed record ServiceInput(string Kind, string Name, string BaseUrl, string SettingsJson, string? Secret = null);

/// <summary>
/// A request target: <see cref="ContentKind"/> one of <see cref="ServiceRules.Movie"/>/<see cref="ServiceRules.Series"/>,
/// <see cref="Quality"/> one of <see cref="ServiceRules.Standard"/>/<see cref="ServiceRules.Uhd"/>; at most one default per
/// content kind and quality.
/// </summary>
public sealed record ServiceTargetRecord(
    Guid Id,
    Guid ServiceId,
    string ContentKind,
    string Name,
    string Quality,
    bool IsDefault,
    string SettingsJson,
    long Version);

public sealed record ServiceTargetInput(string ContentKind, string Name, string Quality, bool IsDefault, string SettingsJson);

/// <summary>The codes of <see cref="AddonServiceException"/>.</summary>
public static class AddonServiceCodes
{
    /// <summary>The service or target is unknown or belongs to another addon.</summary>
    public const string NotFound = "service.not_found";

    /// <summary>The row changed since the expected version.</summary>
    public const string Conflict = "service.conflict";

    /// <summary>The kind is not registered by this addon at this start.</summary>
    public const string KindUnknown = "service.kind_unknown";

    /// <summary>A step that depends on the service runs; retry later.</summary>
    public const string Busy = "service.busy";

    /// <summary>A value breaks a rule (length, URL, settings refused by the point, a second default target).</summary>
    public const string Invalid = "service.invalid";
}

/// <summary>A refused <see cref="IAddonServices"/> call; <see cref="Code"/> is one of <see cref="AddonServiceCodes"/>.</summary>
public sealed class AddonServiceException : Exception
{
    public AddonServiceException()
        : this(AddonServiceCodes.Invalid)
    {
    }

    public AddonServiceException(string code)
        : this(code, (Exception?)null)
    {
    }

    public AddonServiceException(string code, Exception? innerException)
        : this(code, $"The service call failed with code '{code}'.", innerException)
    {
    }

    public AddonServiceException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    public string Code { get; }
}

/// <summary>A webhook call the host verified (HTTP Basic with the service's webhook secret): the raw body and its content type.</summary>
public sealed record ServiceWebhook(ReadOnlyMemory<byte> Body, string? ContentType);
