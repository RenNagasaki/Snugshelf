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
            var notice = await UpsertAsync(db, severity, code, scope, message, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// Legt den Hinweis im Kontext des Aufrufers an oder zählt ihn hoch, ohne zu speichern und ohne Event <c>notice</c>
    /// (wie beim CLI, D38: Er erscheint beim nächsten Laden von <c>/admin/notices</c>). Für Teilnehmer und Löschschritte,
    /// die in einer fremden Transaktion arbeiten (M4 Welle 0a). Nicht serialisiert: Zwei gleichzeitige neue Hinweise mit
    /// demselben Code und Scope scheitern am Unique-Index, dann rollt der Aufrufer zurück.
    /// </summary>
    public static async Task<AdminNotice> UpsertAsync(SnugshelfDbContext db, AdminNoticeSeverity severity, string code, string scope, string message,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length > MaxMessageLength)
            message = message[..MaxMessageLength];
        var notice = db.AdminNotices.Local.SingleOrDefault(n => n.Code == code && n.Scope == scope)
            ?? await db.AdminNotices.SingleOrDefaultAsync(n => n.Code == code && n.Scope == scope, cancellationToken).ConfigureAwait(false);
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
        return notice;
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
