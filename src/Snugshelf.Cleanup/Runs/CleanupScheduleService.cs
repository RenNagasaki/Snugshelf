using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// Zeitplan der Lösch-Regeln (Plan <c>m4-candidates</c>, D106 (1)): jede Minute die Regeln frisch lesen (Regeländerungen ohne
/// Domain-Event, Review N-5), je eingeschalteter Regel (scharf oder DryRun) nach <c>Schedule</c> (leer = <see cref="DefaultSchedule"/>)
/// in <c>Server:TimeZone</c> ein <c>cleanup-run</c> mit Trigger <c>Schedule</c>. Nichts für eine Regel mit angehaltenem Lauf
/// (sie wartet auf die Freigabe). Wie D102: Ein fälliger Lauf wartet im Speicher, solange ein <c>backup</c> oder ein Scan einer
/// seiner Bibliotheken läuft, und wird jede Runde neu geprüft; ein Neustart vergisst ihn wie verpasste Zeitpunkte. Er wartet
/// höchstens bis zum nächsten Termin der Regel, dann fällt er mit Hinweis <c>cleanup.schedule_skipped</c> aus (D112).
/// </summary>
public sealed partial class CleanupScheduleService(IServiceProvider services, TimeProvider time, ILogger<CleanupScheduleService> logger) : BackgroundService
{
    /// <summary>Standard-Zeitplan: täglich 04:00, nach der nächtlichen Kette.</summary>
    public const string DefaultSchedule = "0 4 * * *";

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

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
            // once per missed period, 91 days are 131,040 ticks at one minute.
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Interval, time, stoppingToken).ConfigureAwait(false);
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

    /// <summary>Stellt die in (<paramref name="after"/>, <paramref name="until"/>] fälligen Regeln ein, gibt ihre Ids zurück.</summary>
    public async Task<IReadOnlyList<Guid>> EnqueueDueAsync(TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var scheduler = services.GetRequiredService<IJobScheduler>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rules = await db.CleanupRules.AsNoTracking().Where(r => r.Enabled).Select(r => new { r.Id, r.Schedule })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var plans = new Dictionary<Guid, CronPlan>();
        foreach (var rule in rules)
        {
            if (CronPlan.TryParse(string.IsNullOrWhiteSpace(rule.Schedule) ? DefaultSchedule : rule.Schedule, out var plan, out _))
                plans[rule.Id] = plan;
        }
        // Termin je fälliger Regel; ein zurückgestellter wartet höchstens bis zum nächsten Termin (D112).
        var due = new Dictionary<Guid, DateTimeOffset>();
        var skipped = new List<Guid>();
        lock (_deferredLock)
        {
            foreach (var (id, occurrence) in _deferred)
            {
                if (!plans.TryGetValue(id, out var plan))
                    continue;
                if (plan.Next(occurrence, zone) is { } next && next <= until)
                    skipped.Add(id);
                else
                    due[id] = occurrence;
            }
            _deferred.Clear();
        }
        foreach (var (id, plan) in plans)
        {
            if (plan.IsDue(zone, after, until))
                due[id] = plan.Next(after, zone)!.Value;
        }
        if (skipped.Count > 0)
        {
            var notices = services.GetRequiredService<IAdminNotices>();
            foreach (var id in skipped.Order())
            {
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.ScheduleSkipped, "cleanup-schedule:" + id.ToString("D"),
                    $"A scheduled run of cleanup rule {id} waited for a backup or scan until its next scheduled time and was skipped.", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        if (due.Count == 0)
            return [];

        var backupRunning = await db.Jobs.AsNoTracking().AnyAsync(j => j.Kind == JobKinds.Backup && j.State == JobState.Running, cancellationToken)
            .ConfigureAwait(false);
        var ids = due.Keys.ToList();
        var paused = await db.CleanupRuns.AsNoTracking().Where(r => r.State == CleanupRunState.Paused && r.RuleId != null && ids.Contains(r.RuleId.Value))
            .Select(r => r.RuleId!.Value).ToListAsync(cancellationToken).ConfigureAwait(false);
        var libraries = (await db.CleanupRuleLibraries.AsNoTracking().Where(l => ids.Contains(l.RuleId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(l => l.RuleId, l => (Guid?)l.LibraryId);
        var scanning = (await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan && (j.State == JobState.Running || j.State == JobState.Queued))
            .Select(j => j.TargetId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();

        var queued = new List<Guid>();
        foreach (var id in ids.Order())
        {
            if (paused.Contains(id))
                continue;
            if (backupRunning || libraries[id].Any(scanning.Contains))
            {
                lock (_deferredLock)
                    _deferred[id] = due[id];
                continue;
            }
            await scheduler.EnqueueAsync(CleanupRunJobParameters.ForRule(id, CleanupRunTrigger.Schedule), cancellationToken).ConfigureAwait(false);
            queued.Add(id);
        }
        return queued;
    }

    /// <summary>Zurückgestellte Regeln (für Tests und Diagnose).</summary>
    public IReadOnlyCollection<Guid> Deferred
    {
        get
        {
            lock (_deferredLock)
                return [.. _deferred.Keys];
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup schedule could not queue the due runs")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
