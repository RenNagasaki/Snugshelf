using Snugshelf.Core.Security;

namespace Snugshelf.Core.Entities;

/// <summary>
/// Sicherheits-Audit (D51, DATA_MODEL). <see cref="Detail"/> ist JSON und enthält nie Namen oder Mails, einzige
/// Ausnahme ist der versuchte Name bei <c>LoginFailed</c> ohne passenden User. Beim Löschen eines Users werden
/// <see cref="UserId"/> und <see cref="ActorId"/> <c>null</c> (FK <c>SET NULL</c>).
/// </summary>
public sealed class SecurityAudit : Entity, IVersioned
{
    public SecurityAuditKind Kind { get; set; }

    public Guid? UserId { get; set; }

    public Guid? ActorId { get; set; }

    /// <summary>Client-Adresse, leer beim CLI. Wird nach <c>Audit:IpTruncateDays</c> gekürzt.</summary>
    public string? Ip { get; set; }

    public string Detail { get; set; } = "{}";

    public DateTimeOffset At { get; set; }

    public long Version { get; set; }
}
