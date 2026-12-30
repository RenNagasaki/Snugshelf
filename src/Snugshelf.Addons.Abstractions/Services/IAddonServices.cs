using System.Globalization;
using System.Text;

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
/// A host since the version a member names always implements it; its default only keeps an addon's own test double compiling.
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
    /// Creates a service like <see cref="CreateAsync(ServiceInput, CancellationToken)"/> together with its webhook secret and the
    /// audit entry <paramref name="audit"/> in one transaction (contract 1.10.0): when one of them fails, none is stored.
    /// </summary>
    /// <exception cref="ArgumentException">The audit kind is not registered by this addon; nothing is written.</exception>
    Task<ServiceCreated> CreateAsync(ServiceInput input, ServiceSecretAudit audit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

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

    /// <summary>
    /// Issues a new webhook secret like <see cref="IssueWebhookSecretAsync(Guid, CancellationToken)"/> and writes the audit entry
    /// <paramref name="audit"/> in the same transaction in place of the host's own (contract 1.10.0).
    /// </summary>
    /// <exception cref="ArgumentException">The audit kind is not registered by this addon; nothing is written.</exception>
    Task<string> IssueWebhookSecretAsync(Guid id, ServiceSecretAudit audit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>
    /// Every library that is not being deleted, ordered by id, whoever may see it (contract 1.10.0), for work on paths outside a
    /// user's view.
    /// </summary>
    Task<IReadOnlyList<ServiceLibrary>> ListLibrariesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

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
    long Version)
{
    /// <summary>When the service was created, UTC (contract 1.10.0).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// A created service and its webhook secret in plain text, which the host shows only this once (contract 1.10.0).
/// <see cref="WebhookSecret"/> stays out of <see cref="object.ToString"/>.
/// </summary>
public sealed record ServiceCreated(ServiceRecord Service, string WebhookSecret)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Service = ").Append(Service);
        return true;
    }
}

/// <summary>
/// The audit entry of an issued webhook secret (contract 1.10.0): <see cref="Kind"/> is the local name of an audit kind the addon
/// registered (<c>IAddonBuilder.AddAuditKind</c>), <see cref="ActorId"/> the user who acted. The host adds the detail
/// <c>serviceId</c> and <c>renewed</c> (<c>false</c> on create) and the client address of the current request.
/// </summary>
public sealed record ServiceSecretAudit(string Kind, Guid? ActorId);

/// <summary>
/// A library with its folders (local paths, ordinal order) (contract 1.10.0). <see cref="ContentKind"/> is
/// <see cref="ServiceRules.Movie"/> or <see cref="ServiceRules.Series"/>, <c>null</c> for a type without one and for a type not
/// registered at this start.
/// </summary>
public sealed record ServiceLibrary(Guid Id, string? ContentKind, IReadOnlyList<string> Folders);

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
    long Version)
{
    /// <summary>When the target was created, UTC (contract 1.10.0).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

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

/// <summary>
/// The host's own values of <see cref="AddonServiceException.RefusedCode"/> (contract 1.10.0). A core module that refuses a
/// change of a service in use adds its own code.
/// </summary>
public static class AddonServiceRefusals
{
    /// <summary><see cref="AddonServiceCodes.Busy"/>: a cleanup run holds the services.</summary>
    public const string RunInProgress = "cleanup.run_in_progress";

    /// <summary><see cref="AddonServiceCodes.Busy"/>: <see cref="AddonServiceException.PendingActions"/> follow-up actions still need the service.</summary>
    public const string ActionsPending = "service.actions_pending";

    /// <summary><see cref="AddonServiceCodes.Invalid"/>: another target of the service has the name.</summary>
    public const string TargetNameTaken = "service.target_name_taken";

    /// <summary><see cref="AddonServiceCodes.Conflict"/>: another default of the same content kind and quality was saved at the same time.</summary>
    public const string TargetDefaultConflict = "service.target_default_conflict";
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

    /// <summary>
    /// What refused the call when <see cref="Code"/> leaves it open (contract 1.10.0): one of <see cref="AddonServiceRefusals"/> or
    /// the code of the core module that uses the service; <c>null</c> when <see cref="Code"/> says it all.
    /// </summary>
    public string? RefusedCode { get; init; }

    /// <summary>The number of open follow-up actions with <see cref="AddonServiceRefusals.ActionsPending"/>, else <c>null</c> (contract 1.10.0).</summary>
    public int? PendingActions { get; init; }

    public override string ToString()
    {
        var text = base.ToString();
        if (RefusedCode is not null)
            text += $"{Environment.NewLine}RefusedCode: {RefusedCode}";
        if (PendingActions is { } pending)
            text += string.Create(CultureInfo.InvariantCulture, $"{Environment.NewLine}PendingActions: {pending}");
        return text;
    }
}

/// <summary>A webhook call the host verified (HTTP Basic with the service's webhook secret): the raw body and its content type.</summary>
public sealed record ServiceWebhook(ReadOnlyMemory<byte> Body, string? ContentType);
