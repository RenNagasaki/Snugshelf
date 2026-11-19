using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;

namespace Snugshelf.Data.Notices;

/// <summary>
/// Admin-Hinweise (DATA_MODEL): Anlegen mit Dedupe über (Code, Scope), Liste und Bestätigen. Schreibzugriffe laufen
/// nacheinander (eine Instanz, D26), so legen zwei gleichzeitige Meldungen nie zwei Zeilen an. Das Event
/// <c>notice</c> geht erst nach dem Commit raus.
/// </summary>
public sealed class AdminNoticeService(IDbContextFactory<SnugshelfDbContext> contexts, IEventBus events, TimeProvider time) : IAdminNotices, IDisposable
{
    public const int MaxMessageLength = 4000;

    private readonly SemaphoreSlim _writes = new(1, 1);

    public async Task<AdminNoticeView> RaiseAsync(AdminNoticeSeverity severity, string code, string scope, string message, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length > MaxMessageLength)
            message = message[..MaxMessageLength];

        AdminNoticeView view;
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var now = time.GetUtcNow();
            var notice = await db.AdminNotices
                .SingleOrDefaultAsync(n => n.Code == code && n.Scope == scope, cancellationToken).ConfigureAwait(false);
            if (notice is null)
            {
                notice = new AdminNotice { Severity = severity, Code = code, Scope = scope, Message = message, CreatedAt = now, LastSeenAt = now };
                db.Add(notice);
            }
            else
            {
                notice.Severity = severity;
                notice.Message = message;
                notice.Count++;
                notice.LastSeenAt = now;
                notice.AcknowledgedAt = null;
                notice.AcknowledgedBy = null;
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            view = AdminNoticeView.From(notice);
        }
        finally
        {
            _writes.Release();
        }

        events.Publish(new AdminNoticeChanged(view));
        return view;
    }

    /// <summary>Offene Hinweise zuerst, darin der zuletzt gesehene oben.</summary>
    public async Task<IReadOnlyList<AdminNoticeView>> ListAsync(bool includeAcknowledged, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.AdminNotices.AsNoTracking();
        if (!includeAcknowledged)
            query = query.Where(n => n.AcknowledgedAt == null);
        var rows = await query
            .OrderBy(n => n.AcknowledgedAt != null)
            .ThenByDescending(n => n.LastSeenAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(AdminNoticeView.From).ToList();
    }

    /// <summary>Bestätigt den Hinweis. <c>null</c>, wenn es ihn nicht gibt. Ein schon bestätigter bleibt unverändert.</summary>
    public async Task<AdminNoticeView?> AcknowledgeAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        AdminNoticeView view;
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var notice = await db.AdminNotices.FindAsync([id], cancellationToken).ConfigureAwait(false);
            if (notice is null)
                return null;
            if (notice.AcknowledgedAt is not null)
                return AdminNoticeView.From(notice);
            notice.AcknowledgedAt = time.GetUtcNow();
            notice.AcknowledgedBy = userId;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            view = AdminNoticeView.From(notice);
        }
        finally
        {
            _writes.Release();
        }

        events.Publish(new AdminNoticeChanged(view));
        return view;
    }

    public void Dispose() => _writes.Dispose();
}
