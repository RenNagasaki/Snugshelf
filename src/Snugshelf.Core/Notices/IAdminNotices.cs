using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;

namespace Snugshelf.Core.Notices;

/// <summary>Admin-Hinweise melden. Jedes Modul darf das, die Deduplizierung über (Code, Scope) liegt hier, nicht beim Aufrufer.</summary>
public interface IAdminNotices
{
    /// <summary>Legt den Hinweis an oder zählt ihn hoch (öffnet einen bestätigten wieder) und sendet <c>notice</c>.</summary>
    Task<AdminNoticeView> RaiseAsync(AdminNoticeSeverity severity, string code, string scope, string message, CancellationToken cancellationToken);
}

/// <summary>Ein Admin-Hinweis, wie ihn API und Event-Stream zeigen.</summary>
public sealed record AdminNoticeView(
    Guid Id,
    AdminNoticeSeverity Severity,
    string Code,
    string Scope,
    string Message,
    int Count,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? AcknowledgedAt,
    Guid? AcknowledgedBy)
{
    public static AdminNoticeView From(AdminNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return new(notice.Id, notice.Severity, notice.Code, notice.Scope, notice.Message, notice.Count,
            notice.CreatedAt, notice.LastSeenAt, notice.AcknowledgedAt, notice.AcknowledgedBy);
    }
}

/// <summary>Ein Hinweis ist neu, wiederholt oder bestätigt (SSE <c>notice</c>, nur Admins).</summary>
public sealed record AdminNoticeChanged(AdminNoticeView Notice) : IClientEvent
{
    public string EventType => ClientEventTypes.Notice;

    public object Data => Notice;
}
