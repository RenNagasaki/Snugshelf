using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Startschritt 15 (vor dem Einlesen der <c>Queued</c>-Jobs): Läufe, die noch <c>Running</c> stehen, hat ein Neustart
/// unterbrochen. Sie enden <c>Failed</c> (D94: kein Abbrechen, ein Lauf ist wiederholbar). Ein noch wartender Job stellt
/// beim Start einen neuen <c>ImportRun</c> an.
/// </summary>
public sealed class ImportRunRecovery(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IModuleJobRecovery
{
    public async Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        await db.ImportRuns.Where(r => r.Status == ImportRunStatus.Running)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ImportRunStatus.Failed).SetProperty(r => r.FinishedAt, now), cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// Aufbewahrung der Läufe (D95, Review M-3): beendete Läufe nach <c>Jobs:RetentionDays</c> löschen, je Quelle bleiben der
/// jüngste Lauf und der jüngste ausgeführte (kein DryRun), damit <c>confirm-baseline</c> und der letzte Bericht bleiben.
/// </summary>
public sealed class ImportRunRetentionStep(SnugshelfSettings settings, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "import-runs";

    public int Order => 70;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - TimeSpan.FromDays(settings.Jobs.RetentionDays);
        var candidates = await db.ImportRuns.AsNoTracking().Where(r => r.FinishedAt != null && r.FinishedAt < cutoff)
            .Select(r => r.ImportSourceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var keep = new HashSet<Guid>();
        foreach (var sourceId in candidates)
        {
            // Nach StartedAt, bei Gleichstand nach Id (GUIDv7, zeitlich geordnet). SQLite sortiert DateTimeOffset nicht, also im Speicher.
            var runs = await db.ImportRuns.AsNoTracking().Where(r => r.ImportSourceId == sourceId)
                .Select(r => new { r.Id, r.StartedAt, r.DryRun }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var ordered = runs.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).ToList();
            if (ordered.FirstOrDefault() is { } newest)
                keep.Add(newest.Id);
            if (ordered.FirstOrDefault(r => !r.DryRun) is { } executed)
                keep.Add(executed.Id);
        }
        var kept = keep.ToList();
        return await HousekeepingDelete.BatchAsync(db.ImportRuns, r => r.FinishedAt != null && r.FinishedAt < cutoff && !kept.Contains(r.Id),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
    }
}
