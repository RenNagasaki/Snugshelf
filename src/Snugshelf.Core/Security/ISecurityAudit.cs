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
}

/// <summary>
/// Ein Eintrag im Sicherheits-Audit. <see cref="Detail"/> enthält nie Namen oder Mails (D37).
/// </summary>
public sealed record SecurityAuditEntry(SecurityAuditKind Kind, JsonObject Detail, Guid? UserId = null, Guid? ActorId = null, string? Ip = null);

/// <summary>
/// Schreibt ins Sicherheits-Audit. Die Tabelle <c>SecurityAudit</c> kommt mit M0 T10, bis dahin protokolliert der
/// Host die Einträge nur im Log.
/// </summary>
public interface ISecurityAudit
{
    Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken);
}
