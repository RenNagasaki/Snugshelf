using System.Collections.Concurrent;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Timers;

/// <summary>
/// Ein Timer (D54): Kurzes und Wiederholbares ohne Job-Zeile, ohne <c>IJobLock</c> und ohne <c>Interrupted</c>, z. B.
/// <c>session-timeout</c>, <c>key-rotation</c>, <c>certificate-check</c>. Was Dateien löscht oder lange läuft, ist ein Job (M1).
/// </summary>
public interface IScheduledTimer
{
    /// <summary>Name im Log, eindeutig.</summary>
    string Name { get; }

    /// <summary>Cron-Ausdruck mit fünf Feldern in <c>Server:TimeZone</c>, mit sechs Feldern Sekunden vorn.</summary>
    string Cron { get; }

    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Startet jeden <see cref="IScheduledTimer"/> zu seinen Zeitpunkten (Startschritt 15, ARCHITECTURE §9). Ein Lauf
/// überlappt sich nie mit dem eigenen nächsten. Dauert er länger als bis zum nächsten Zeitpunkt, fällt der verpasste
/// aus, verpasste Zeitpunkte während eines Stillstands holt der Start nicht nach. Ein Fehler wird geloggt, der Timer
/// läuft weiter.
/// </summary>
public sealed partial class TimerScheduler : BackgroundService
{
    /// <summary>Längstes einzelnes Warten. Danach wird neu gerechnet, so stört weder das Limit von Task.Delay noch eine verstellte Uhr.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<IScheduledTimer> _timers;
    private readonly TimeZoneInfo _zone;
    private readonly TimeProvider _time;
    private readonly ILogger<TimerScheduler> _logger;

    public TimerScheduler(IEnumerable<IScheduledTimer> timers, SettingsLoadResult settings, TimeProvider time, ILogger<TimerScheduler> logger)
        : this(timers, settings?.TimeZone ?? TimeZoneInfo.Utc, time, logger)
    {
    }

    internal TimerScheduler(IEnumerable<IScheduledTimer> timers, TimeZoneInfo zone, TimeProvider time, ILogger<TimerScheduler> logger)
    {
        _timers = timers.ToList();
        var duplicate = _timers.GroupBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Timer name '{duplicate.Key}' is registered twice.");
        _zone = zone;
        _time = time;
        _logger = logger;
    }

    /// <summary>Nächster geplanter Lauf je Timer (UTC), für Tests und Diagnose.</summary>
    internal ConcurrentDictionary<string, DateTimeOffset> NextRuns { get; } = new(StringComparer.Ordinal);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Ausdrücke vor dem ersten Warten prüfen: Ein ungültiger ist ein Programmierfehler und stoppt den Start.
        var schedules = _timers.Select(t => (Timer: t, Schedule: CronSchedule.Parse(t.Cron, _zone))).ToList();
        return Task.WhenAll(schedules.Select(s => RunLoopAsync(s.Timer, s.Schedule, stoppingToken)));
    }

    private async Task RunLoopAsync(IScheduledTimer timer, CronSchedule schedule, CancellationToken stoppingToken)
    {
        var from = _time.GetUtcNow();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (schedule.Next(from) is not { } next)
                {
                    NextRuns.TryRemove(timer.Name, out _);
                    return;
                }
                NextRuns[timer.Name] = next;
                await WaitUntilAsync(next, stoppingToken).ConfigureAwait(false);
                await RunOnceAsync(timer, stoppingToken).ConfigureAwait(false);
                var now = _time.GetUtcNow();
                from = now > next ? now : next;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Herunterfahren.
        }
    }

    private async Task WaitUntilAsync(DateTimeOffset due, CancellationToken stoppingToken)
    {
        while (true)
        {
            var remaining = due - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                return;
            // Task.Delay truncates to whole milliseconds; a cut remainder below 1 ms would spin.
            var wait = TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
            await Task.Delay(wait < MaxWait ? wait : MaxWait, _time, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunOnceAsync(IScheduledTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            await timer.RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Ein fehlgeschlagener Lauf darf den Timer nicht beenden.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogTimerFailed(_logger, e, timer.Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Timer {Timer} failed")]
    private static partial void LogTimerFailed(ILogger logger, Exception exception, string timer);
}
