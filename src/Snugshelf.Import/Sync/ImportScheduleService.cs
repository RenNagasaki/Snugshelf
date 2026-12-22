using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Sync;

/// <summary>
/// Zeitplan der Quellen (<c>ImportSource.Schedule</c>, Cron in <c>Server:TimeZone</c>, wie <c>ScanTriggerService</c>): jede
/// Minute die Quellen frisch lesen, fällige als <c>import-run</c> einstellen (Trigger <c>Schedule</c>, ausgeführt, kein DryRun).
/// Archivierte Quellen nie, und nichts, solange ein <c>import-run</c> der Quelle wartet oder läuft (R-M5). A source whose type
/// is not available (ADDONS.md 9.2) is logged and skipped, also when it was deferred. Verpasste
/// Zeitpunkte holt er nicht nach. Ein Hosted Service des Moduls, weil Module den Host nicht kennen.
/// <para>
/// Warten vor dem Einstellen (D102): Ein fälliger Lauf, dessen Bibliotheken noch nicht fertig gescannt sind oder während ein
/// <c>backup</c> läuft, wird zurückgestellt und jede Runde neu geprüft, statt als Job einen der Job-Plätze zu belegen. Nach
/// <c>Import:ScanWaitHours</c> seit der Fälligkeit stellt er ihn trotzdem ein, dann meldet der Job <c>import.scan_wait_expired</c>.
/// Zurückgestellte Läufe leben nur im Speicher (ein Neustart vergisst sie wie verpasste Zeitpunkte). Ein Lauf von Hand
/// (<c>POST /import/runs</c>) wartet weiter im Job.
/// </para>
/// </summary>
public sealed partial class ImportScheduleService(IServiceProvider services, TimeProvider time, ImportRunOptions options, ILogger<ImportScheduleService> logger)
    : BackgroundService
{
    private readonly Dictionary<Guid, DateTimeOffset> _deferred = [];
    private readonly Lock _deferredLock = new();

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
        try
        {
            // One timer per round instead of PeriodicTimer: after a clock jump (FakeTimeProvider) PeriodicTimer fires
            // once per missed period, 91 days are 131,040 ticks at the default minute.
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(options.ScheduleInterval, time, stoppingToken).ConfigureAwait(false);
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
        var waitLimit = TimeSpan.FromHours(services.GetRequiredService<SnugshelfSettings>().Import.ScanWaitHours);
        var planned = await db.ImportSources.AsNoTracking().Where(s => s.Schedule != null && s.ArchivedAt == null)
            .Select(s => new { s.Id, s.Schedule, s.Type }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var candidates = new Dictionary<Guid, DateTimeOffset>();
        lock (_deferredLock)
        {
            // Zurückgestellte nur, solange die Quelle noch geplant und nicht archiviert ist.
            foreach (var (id, dueAt) in _deferred)
            {
                if (planned.Any(s => s.Id == id))
                    candidates[id] = dueAt;
            }
            _deferred.Clear();
        }
        foreach (var source in planned.Where(s => CronPlan.IsDue(s.Schedule, zone, after, until)))
            candidates.TryAdd(source.Id, until);

        if (candidates.Count == 0)
            return [];
        var sources = services.GetRequiredService<IImportSources>();
        var snapshot = await services.GetRequiredService<IImportSourceSnapshots>().TakeAsync(cancellationToken).ConfigureAwait(false);
        foreach (var source in planned.Where(s => candidates.ContainsKey(s.Id) && !sources.TryGet(s.Type, snapshot, out _)))
        {
            LogTypeUnavailable(logger, source.Id, source.Type);
            candidates.Remove(source.Id);
        }

        var backupRunning = await db.Jobs.AsNoTracking().AnyAsync(j => j.Kind == JobKinds.Backup && j.State == JobState.Running, cancellationToken)
            .ConfigureAwait(false);
        var queued = new List<Guid>();
        foreach (var (id, dueAt) in candidates.OrderBy(c => c.Key))
        {
            if (await ImportRunService.IsRunActiveAsync(db, id, cancellationToken).ConfigureAwait(false))
                continue;
            var ready = !backupRunning && await ImportRunJob.ScansReadyAsync(contexts, id, cancellationToken).ConfigureAwait(false);
            if (!ready && until - dueAt < waitLimit)
            {
                lock (_deferredLock)
                    _deferred[id] = dueAt;
                continue;
            }
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, JobTargetTypes.ImportSource, id,
                new ImportRunJobParameters(DryRun: false, Trigger: ImportRunTrigger.Schedule)), cancellationToken).ConfigureAwait(false);
            queued.Add(id);
        }
        return queued;
    }

    /// <summary>Zurückgestellte Quellen (D102), für Tests und Diagnose.</summary>
    public IReadOnlyCollection<Guid> Deferred
    {
        get
        {
            lock (_deferredLock)
                return [.. _deferred.Keys];
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import schedule could not queue the due runs")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import schedule skips source {SourceId}: its type {Type} is not available")]
    private static partial void LogTypeUnavailable(ILogger logger, Guid sourceId, string type);
}
