using System.Text.Json.Nodes;

namespace Snugshelf.Core.Security;

/// <summary>Art eines Eintrags im Sicherheits-Audit (DATA_MODEL <c>SecurityAudit.Kind</c>, D51).</summary>
public enum SecurityAuditKind
{
    Login,
    LoginFailed,
    RefreshReuse,
    ResetCodeCreated,
    ResetViaCli,
    ResetRedeemed,
    KeysRotated,
    RoleChanged,
    UserDisabled,
    UserEnabled,
    UserDeleted,
    PasswordChanged,
    LogoutAll,
    InviteCreated,
    InviteRedeemed,
    ApiKeyCreated,
    ApiKeyDeleted,
    DeviceRevoked,
    DeviceCodeApproved,
    SetupCompleted,
    DatabaseRestored,
    ItemPurged,
    LibraryDeleted,
    LibraryDeleteCancelled,

    /// <summary>Bibliotheken eines Users ersetzt (<c>PUT /users/{id}/libraries</c>), <c>Detail.added</c>/<c>removed</c> mit IDs.</summary>
    LibraryAccessChanged,

    /// <summary><c>MaxAge</c> oder <c>UnratedPolicy</c> eines Users geändert, <c>Detail</c> mit altem und neuem Wert (Plan <c>m1-age</c>).</summary>
    UserRestrictionsChanged,

    /// <summary>Webhook-Secret einer *arr-Instanz ausgegeben (Anlegen oder Neusetzen), <c>Detail.renewed</c> unterscheidet.</summary>
    ArrWebhookSecretIssued,
}

/// <summary>
/// Ein Eintrag im Sicherheits-Audit. <see cref="Detail"/> enthält nie Namen oder Mails (D37).
/// </summary>
public sealed record SecurityAuditEntry(SecurityAuditKind Kind, JsonObject Detail, Guid? UserId = null, Guid? ActorId = null, string? Ip = null);

/// <summary>
/// Schreibt ins Sicherheits-Audit (Tabelle <c>SecurityAudit</c>, D51) in einer eigenen Transaktion. Einträge, die zu
/// einer fachlichen Änderung gehören, schreibt der Aufrufer in deren Transaktion (<c>SecurityAuditService.Add</c>).
/// </summary>
public interface ISecurityAudit
{
    Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken);
}
