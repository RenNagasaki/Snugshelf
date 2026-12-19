using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Housekeeping;

// Aufbewahrungsfristen der Tabellen aus M0/M1 (D57, D66, DATA_MODEL Block `Job`, Zeile `housekeeping`). Jeder Schritt
// löscht per ExecuteDeleteAsync in Batches, die Bedingung steht im selben DELETE. Tabellen späterer Meilensteine bringen
// ihre Schritte mit; `devices` keeps API key devices and `device-codes` came with M5 (D138). `media-version-tombstones` lässt seit M4 Versionen mit Kandidat stehen.
// Sessions (M3, D80): `playback-sessions` läuft vor `devices`, beide anderen lassen Zeilen stehen, auf die eine zeigt.

/// <summary>Feste Fristen aus DATA_MODEL (nicht einstellbar).</summary>
public static class HousekeepingPeriods
{
    /// <summary>Bestätigte <c>AdminNotice</c>s.</summary>
    public static readonly TimeSpan AcknowledgedNotices = TimeSpan.FromDays(90);

    /// <summary>Abgelaufene oder eingelöste <c>PasswordResetCode</c>s und <c>Invitation</c>s, <c>DeviceCode</c>s after their <c>ExpiresAt</c>.</summary>
    public static readonly TimeSpan UsedOrExpiredCodes = TimeSpan.FromDays(30);

    /// <summary>A <c>Person</c> without credits stays while its <c>CatalogueSeenAt</c> is younger than this (D149).</summary>
    public static readonly TimeSpan DiscoverPeople = TimeSpan.FromDays(30);
}

/// <summary>Bestätigte Hinweise nach 90 Tagen.</summary>
public sealed class AdminNoticeRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "admin-notices";

    public int Order => 10;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - HousekeepingPeriods.AcknowledgedNotices;
        return HousekeepingDelete.BatchAsync(db.AdminNotices, n => n.AcknowledgedAt != null && n.AcknowledgedAt < cutoff, options.BatchSize, cancellationToken);
    }
}

/// <summary><c>SecurityAudit</c> nach <c>Audit:RetentionDays</c>.</summary>
public sealed class SecurityAuditRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "security-audit";

    public int Order => 20;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Audit.RetentionDays);
        return HousekeepingDelete.BatchAsync(db.SecurityAudits, a => a.At < cutoff, options.BatchSize, cancellationToken);
    }
}

/// <summary>
/// Nach <c>Audit:IpTruncateDays</c>: IPs im Sicherheits-Audit kürzen (IPv4 auf /24, IPv6 auf /48, Schreibweise mit
/// Präfix, daran erkennt der Schritt gekürzte Zeilen), versuchte Namen ohne passenden User (<c>LoginFailed</c>,
/// <c>Detail.name</c>) entfernen (§11). Ändert Zeilen statt sie zu löschen, <c>Deleted</c> zählt die geänderten.
/// </summary>
public sealed class SecurityAuditIpTruncationStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public const int Ipv4PrefixLength = 24;
    public const int Ipv6PrefixLength = 48;

    public string Name => "security-audit-ips";

    public int Order => 25;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Audit.IpTruncateDays);
        var rows = await db.SecurityAudits
            .Where(a => a.At < cutoff
                && ((a.Ip != null && !EF.Functions.Like(a.Ip, "%/%"))
                    || (a.Kind == SecurityAuditKind.LoginFailed && a.UserId == null && EF.Functions.Like(a.Detail, "%\"name\"%"))))
            .OrderBy(a => a.Id).Take(options.BatchSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var changed = 0;
        foreach (var row in rows)
        {
            var dirty = false;
            if (row.Ip is { } ip && !ip.Contains('/', StringComparison.Ordinal))
            {
                row.Ip = Truncate(ip);
                dirty = true;
            }
            if (row.Kind == SecurityAuditKind.LoginFailed && row.UserId is null && JsonNode.Parse(row.Detail) is JsonObject detail && detail.Remove("name"))
            {
                row.Detail = detail.ToJsonString();
                dirty = true;
            }
            if (dirty)
                changed++;
        }
        // Ein voller Batch ohne Änderung käme in der nächsten Runde wieder: dann ist für heute Schluss.
        return new HousekeepingStepResult(changed, More: rows.Count >= options.BatchSize && changed > 0);
    }

    /// <summary>Netz der Adresse mit Präfix (<c>203.0.113.0/24</c>, <c>2001:db8:1::/48</c>), Unlesbares wird <c>null</c>.</summary>
    public static string? Truncate(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address))
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var prefix = address.AddressFamily == AddressFamily.InterNetwork ? Ipv4PrefixLength : Ipv6PrefixLength;
        var bytes = address.GetAddressBytes();
        for (var bit = prefix; bit < bytes.Length * 8; bit++)
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        return $"{new IPAddress(bytes)}/{prefix}";
    }
}

/// <summary><c>RefreshToken</c> erst nach ihrem <c>ExpiresAt</c>, auch ersetzte und widerrufene (Reuse-Erkennung, D29, D57).</summary>
public sealed class RefreshTokenRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "refresh-tokens";

    public int Order => 30;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var now = context.Now;
        return HousekeepingDelete.BatchAsync(db.RefreshTokens, t => t.ExpiresAt < now, options.BatchSize, cancellationToken);
    }
}

/// <summary>
/// Beendete <c>PlaybackSession</c>s nach <c>Playback:SessionRetentionDays</c> (D80), vor <c>devices</c> und
/// <c>media-version-tombstones</c> (FK <c>RESTRICT</c>). PlayEvents bleiben, ihr <c>PlaybackSessionId</c> wird per FK
/// <c>SET NULL</c> leer.
/// </summary>
public sealed class PlaybackSessionRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "playback-sessions";

    public int Order => 35;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Playback.SessionRetentionDays);
        return HousekeepingDelete.BatchAsync(db.PlaybackSessions, s => s.EndedAt != null && s.EndedAt < cutoff,
            options.BatchSize, cancellationToken);
    }
}

/// <summary>
/// <c>Device</c>-Zeilen ohne gültiges <c>RefreshToken</c>, deren <c>LastSeenAt</c> älter als <c>Auth:RefreshDays</c> ist
/// (D57, D66 Punkt 2): Ihre Access-Tokens sind längst abgelaufen. Beide Bedingungen im selben <c>DELETE</c>, so trifft
/// ein eben ausgegebenes Token das Löschen nicht. Ohne <c>PlaybackSession</c> (FK <c>RESTRICT</c>, D80). A device with a
/// not deleted <c>ApiKey</c> stays while it is not revoked; a revoked API key device goes by the normal rule and takes
/// its key along (FK <c>CASCADE</c>, D138).
/// </summary>
public sealed class DeviceRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "devices";

    public int Order => 40;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var now = context.Now;
        var cutoff = now - TimeSpan.FromDays(settings.Auth.RefreshDays);
        var tokens = db.RefreshTokens;
        var sessions = db.PlaybackSessions;
        var keys = db.ApiKeys;
        return HousekeepingDelete.BatchAsync(db.Devices,
            d => d.LastSeenAt < cutoff
                && !tokens.Any(t => t.DeviceId == d.Id && t.ExpiresAt > now && t.RevokedAt == null && t.ReplacedAt == null)
                && !sessions.Any(s => s.DeviceId == d.Id)
                && (d.AccessRevokedAt != null || !keys.Any(k => k.DeviceId == d.Id && k.DeletedAt == null)),
            options.BatchSize, cancellationToken);
    }
}

/// <summary>Abgelaufene oder eingelöste Reset-Codes nach 30 Tagen (fest).</summary>
public sealed class PasswordResetCodeRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "password-reset-codes";

    public int Order => 50;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - HousekeepingPeriods.UsedOrExpiredCodes;
        return HousekeepingDelete.BatchAsync(db.PasswordResetCodes, c => c.ExpiresAt < cutoff || (c.UsedAt != null && c.UsedAt < cutoff),
            options.BatchSize, cancellationToken);
    }
}

/// <summary><c>DeviceCode</c>s 30 days after <c>ExpiresAt</c> (fixed), with them their <c>RequestIp</c> (D138).</summary>
public sealed class DeviceCodeRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "device-codes";

    public int Order => 55;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - HousekeepingPeriods.UsedOrExpiredCodes;
        return HousekeepingDelete.BatchAsync(db.DeviceCodes, c => c.ExpiresAt < cutoff, options.BatchSize, cancellationToken);
    }
}

/// <summary>Abgelaufene oder eingelöste Einladungen nach 30 Tagen (fest).</summary>
public sealed class InvitationRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "invitations";

    public int Order => 60;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - HousekeepingPeriods.UsedOrExpiredCodes;
        return HousekeepingDelete.BatchAsync(db.Invitations, i => i.ExpiresAt < cutoff || (i.UsedAt != null && i.UsedAt < cutoff),
            options.BatchSize, cancellationToken);
    }
}

/// <summary>
/// Beendete <c>Job</c>-Zeilen nach <c>Jobs:RetentionDays</c>. Der jüngste <c>library-delete</c> je Bibliothek mit
/// <c>DeletingAt</c> bleibt (D66 Punkt 3): An ihm erkennt <c>LibraryDeleteRecovery</c>, dass der Admin entscheidet (D53).
/// Der jüngste <c>ImportRun</c> je Quelle kommt mit M3.5 (eigene Tabelle).
/// </summary>
public sealed class JobRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "jobs";

    public int Order => 70;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Jobs.RetentionDays);
        var jobs = db.Jobs;
        var libraries = db.Libraries;
        return HousekeepingDelete.BatchAsync(db.Jobs,
            j => (j.State == JobState.Succeeded || j.State == JobState.Failed || j.State == JobState.Interrupted)
                && j.FinishedAt != null && j.FinishedAt < cutoff
                && !(j.Kind == JobKinds.LibraryDelete
                    && libraries.Any(l => l.Id == j.TargetId && l.DeletingAt != null)
                    && !jobs.Any(o => o.Kind == JobKinds.LibraryDelete && o.TargetId == j.TargetId && o.CreatedAt > j.CreatedAt)),
            options.BatchSize, cancellationToken);
    }
}

/// <summary>
/// <c>MediaVersion</c>-Grabsteine (<c>RemovedAt</c>), auf die keine <c>PlaybackSession</c> mehr zeigt (D80, nach
/// <c>playback-sessions</c>). Kandidaten (M4) kommen mit ihrer Tabelle dazu. Unter <c>scan:{lib}</c> aller Bibliotheken per <c>TryAcquireAsync</c> (D66
/// Punkt 2), ist einer belegt, setzt der Schritt aus. Dateien und Spuren gehen per FK <c>CASCADE</c> mit.
/// </summary>
public sealed class MediaVersionTombstoneStep(IJobLock locks, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "media-version-tombstones";

    public int Order => 80;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!await db.MediaVersions.AnyAsync(v => v.RemovedAt != null, cancellationToken).ConfigureAwait(false))
            return new HousekeepingStepResult(0);
        await using var held = await HousekeepingLocks.TryAcquireEachScanAsync(db, locks, cancellationToken).ConfigureAwait(false);
        var sessions = db.PlaybackSessions;
        var candidates = db.CleanupCandidates;
        return await HousekeepingDelete.BatchAsync(db.MediaVersions,
            v => v.RemovedAt != null && !sessions.Any(s => s.MediaVersionId == v.Id) && !candidates.Any(c => c.MediaVersionId == v.Id),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
    }
}

public static class HousekeepingServices
{
    /// <summary>Die Schritte aus <c>Data</c> (aufgerufen vom Host in <c>JobServices</c>), dazu <see cref="HousekeepingOptions"/>.</summary>
    public static IServiceCollection AddSnugshelfHousekeepingSteps(this IServiceCollection services)
    {
        services.AddSingleton<HousekeepingOptions>();
        services.AddSingleton<IHousekeepingStep, AdminNoticeRetentionStep>();
        services.AddSingleton<IHousekeepingStep, SecurityAuditRetentionStep>();
        services.AddSingleton<IHousekeepingStep, SecurityAuditIpTruncationStep>();
        services.AddSingleton<IHousekeepingStep, RefreshTokenRetentionStep>();
        services.AddSingleton<IHousekeepingStep, PlaybackSessionRetentionStep>();
        services.AddSingleton<IHousekeepingStep, DeviceRetentionStep>();
        services.AddSingleton<IHousekeepingStep, PasswordResetCodeRetentionStep>();
        services.AddSingleton<IHousekeepingStep, DeviceCodeRetentionStep>();
        services.AddSingleton<IHousekeepingStep, InvitationRetentionStep>();
        services.AddSingleton<IHousekeepingStep, JobRetentionStep>();
        services.AddSingleton<IHousekeepingStep, MediaVersionTombstoneStep>();
        return services;
    }
}
