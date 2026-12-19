using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Cleanup;

// Aufbewahrung der Lösch-Regeln (Review Restplan M-1, Review M-6, DATA_MODEL `housekeeping`): alles nach
// `Cleanup:AuditRetentionDays`, abgelaufene Behalten-Markierungen nach fest 30 Tagen. Alle vor `media-version-tombstones`
// (Order 80), damit ein Grabstein mit Kandidat im Endzustand in derselben Nacht wegfällt. `ExternalPendingAction` hat keine
// Frist (D106 (3)). Verweise auf gelöschte Zeilen setzt das `ON DELETE SET NULL` der DB.

/// <summary>Feste Frist für abgelaufene Behalten-Markierungen (DATA_MODEL).</summary>
public static class CleanupRetentionPeriods
{
    public static readonly TimeSpan ExpiredKeepMarks = TimeSpan.FromDays(30);
}

/// <summary>Kandidaten in Endzuständen samt <c>CleanupCandidateRule</c> (<c>CASCADE</c>).</summary>
public sealed class CleanupCandidateRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "cleanup-candidates";

    public int Order => 72;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Cleanup.AuditRetentionDays);
        return HousekeepingDelete.BatchAsync(db.CleanupCandidates,
            c => c.State != CleanupCandidateState.Pending && c.State != CleanupCandidateState.Executing && c.ChangedAt < cutoff,
            options.BatchSize, cancellationToken);
    }
}

/// <summary>Beendete Läufe samt <c>CleanupRunItem</c> (<c>CASCADE</c>). Angehaltene und laufende bleiben.</summary>
public sealed class CleanupRunRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "cleanup-runs";

    public int Order => 74;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Cleanup.AuditRetentionDays);
        return HousekeepingDelete.BatchAsync(db.CleanupRuns,
            r => r.State != CleanupRunState.Running && r.State != CleanupRunState.Paused && r.FinishedAt != null && r.FinishedAt < cutoff,
            options.BatchSize, cancellationToken);
    }
}

/// <summary>Lösch-Audit nach <c>Cleanup:AuditRetentionDays</c>.</summary>
public sealed class CleanupAuditRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "cleanup-audit";

    public int Order => 76;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Cleanup.AuditRetentionDays);
        return HousekeepingDelete.BatchAsync(db.CleanupAuditEntries, a => a.At < cutoff, options.BatchSize, cancellationToken);
    }
}

/// <summary>Erledigte Papierkorb-Zeilen (geleert oder wiederhergestellt).</summary>
public sealed class TrashEntryRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "trash-entries";

    public int Order => 77;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Cleanup.AuditRetentionDays);
        return HousekeepingDelete.BatchAsync(db.TrashEntries,
            t => (t.PurgedAt != null && t.PurgedAt < cutoff) || (t.RestoredAt != null && t.RestoredAt < cutoff),
            options.BatchSize, cancellationToken);
    }
}

/// <summary>Behalten-Markierungen, deren <c>ExpiresAt</c> mehr als 30 Tage zurückliegt.</summary>
public sealed class ExpiredKeepMarkRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "keep-marks-expired";

    public int Order => 78;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - CleanupRetentionPeriods.ExpiredKeepMarks;
        return HousekeepingDelete.BatchAsync(db.KeepMarks, k => k.ExpiresAt != null && k.ExpiresAt < cutoff, options.BatchSize, cancellationToken);
    }
}
