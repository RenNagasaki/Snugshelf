using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Sync;

/// <summary>
/// Zeitplan der Quellen (<c>ImportSource.Schedule</c>, Cron in <c>Server:TimeZone</c>, wie <c>ScanTriggerService</c>): jede
/// Minute die Quellen frisch lesen, fällige als <c>import-run</c> einstellen (Trigger <c>Schedule</c>, ausgeführt, kein DryRun).
/// Archivierte Quellen nie, und nichts, solange ein <c>import-run</c> der Quelle wartet oder läuft (R-M5). Verpasste
/// Zeitpunkte holt er nicht nach. Ein Hosted Service des Moduls, weil Module den Host nicht kennen.
/// </summary>
public sealed partial class ImportScheduleService(IServiceProvider services, TimeProvider time, ImportRunOptions options, ILogger<ImportScheduleService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SnugshelfSettings settings;
        try
        {
            settings = services.GetRequiredService<SnugshelfSettings>();
        }
#pragma warning disable CA1031 // OpenAPI-Export beim Build: ohne gültige Einstellungen gibt es nichts zu planen.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }
        var zone = CronPlan.Zone(settings.Server.TimeZone);
        var checkedUntil = time.GetUtcNow();
        using var timer = new PeriodicTimer(options.ScheduleInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var now = time.GetUtcNow();
                try
                {
                    await EnqueueDueAsync(zone, checkedUntil, now, stoppingToken).ConfigureAwait(false);
                    checkedUntil = now;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Stellt die in (<paramref name="after"/>, <paramref name="until"/>] fälligen Quellen ein, gibt ihre Ids zurück.</summary>
    public async Task<IReadOnlyList<Guid>> EnqueueDueAsync(TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var scheduler = services.GetRequiredService<IJobScheduler>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var planned = await db.ImportSources.AsNoTracking().Where(s => s.Schedule != null && s.ArchivedAt == null)
            .Select(s => new { s.Id, s.Schedule }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var queued = new List<Guid>();
        foreach (var source in planned.Where(s => CronPlan.IsDue(s.Schedule, zone, after, until)))
        {
            if (await ImportRunService.IsRunActiveAsync(db, source.Id, cancellationToken).ConfigureAwait(false))
                continue;
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, JobTargetTypes.ImportSource, source.Id,
                new ImportRunJobParameters(DryRun: false, Trigger: ImportRunTrigger.Schedule)), cancellationToken).ConfigureAwait(false);
            queued.Add(source.Id);
        }
        return queued;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import schedule could not queue the due runs")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
