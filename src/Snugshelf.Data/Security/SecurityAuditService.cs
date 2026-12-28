using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;

namespace Snugshelf.Data.Security;

/// <summary>
/// Sicherheits-Audit in der Tabelle <c>SecurityAudit</c> (D51). Einträge, die zu einer fachlichen Änderung gehören,
/// gehen über <see cref="Add"/> in deren Transaktion. <c>LoginFailed</c> wird je (User bzw. versuchter Name, IP) und
/// Stunde zu einer Zeile mit <c>Detail.count</c> zusammengefasst. Die Zuordnung zur offenen Zeile liegt im Speicher
/// (eine Instanz, D26), nach einem Neustart beginnt eine neue Zeile.
/// </summary>
public sealed class SecurityAuditService(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : ISecurityAudit, IDisposable
{
    private const int MaxOpenFailures = 10_000;

    private readonly SemaphoreSlim _failures = new(1, 1);
    private readonly Dictionary<string, (Guid RowId, DateTimeOffset Hour)> _openFailures = new(StringComparer.Ordinal);

    /// <summary>Fügt den Eintrag dem Kontext hinzu, gespeichert wird mit der Änderung des Aufrufers.</summary>
    public static SecurityAudit Add(SnugshelfDbContext db, SecurityAuditEntry entry, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(entry);
        var row = new SecurityAudit
        {
            Kind = entry.Kind,
            UserId = entry.UserId,
            ActorId = entry.ActorId,
            Ip = entry.Ip,
            Detail = entry.Detail.ToJsonString(),
            At = at,
        };
        db.SecurityAudits.Add(row);
        return row;
    }

    /// <summary>
    /// Saves the entry at once on <paramref name="db"/> and its open transaction. It never stays tracked, so a refused or
    /// cancelled entry does not go in with a later save.
    /// </summary>
    public static async Task WriteAsync(SnugshelfDbContext db, SecurityAuditEntry entry, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var row = Add(db, entry, at);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
    }

    public async Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        Add(db, entry, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fehlversuch beim Login. Mit bekanntem User über <paramref name="userId"/>, sonst mit dem versuchten Namen in
    /// <c>Detail.name</c> (die einzige Ausnahme von „keine Namen im Audit“, entfernt nach <c>Audit:IpTruncateDays</c>).
    /// </summary>
    public async Task RecordLoginFailedAsync(Guid? userId, string? attemptedName, string? ip, string reason, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        var subject = userId is { } id ? "u:" + id.ToString("N") : "n:" + User.NormalizeName(attemptedName ?? string.Empty);
        var key = subject + "|" + ip + "|" + reason;

        await _failures.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (_openFailures.TryGetValue(key, out var open) && open.Hour == hour
                && await db.SecurityAudits.FindAsync([open.RowId], cancellationToken).ConfigureAwait(false) is { } row)
            {
                var detail = JsonNode.Parse(row.Detail) as JsonObject ?? [];
                detail["count"] = (detail["count"]?.GetValue<int>() ?? 1) + 1;
                row.Detail = detail.ToJsonString();
                row.At = now;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            var newDetail = new JsonObject { ["count"] = 1, ["reason"] = reason };
            if (userId is null && !string.IsNullOrWhiteSpace(attemptedName))
                newDetail["name"] = attemptedName.Trim();
            var added = Add(db, new SecurityAuditEntry(SecurityAuditKind.LoginFailed, newDetail, userId, Ip: ip), now);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (_openFailures.Count >= MaxOpenFailures)
            {
                foreach (var stale in _openFailures.Where(e => e.Value.Hour != hour).Select(e => e.Key).ToList())
                    _openFailures.Remove(stale);
                if (_openFailures.Count >= MaxOpenFailures)
                    _openFailures.Clear();
            }
            _openFailures[key] = (added.Id, hour);
        }
        finally
        {
            _failures.Release();
        }
    }

    public void Dispose() => _failures.Dispose();
}
