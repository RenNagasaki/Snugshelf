using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Snugshelf.Integrations.Sync;

/// <summary>
/// The hosted loop of a sync timer (<c>request-sync</c>, <c>arr-library-sync</c>): a hosted service of the module, because
/// modules do not know the host's <c>IScheduledTimer</c> (Layering, like <c>ScanTriggerService</c>). It polls
/// <see cref="RequestSyncSchedule"/> and resolves the sync lazily: the OpenAPI export starts the host without settings.
/// </summary>
public abstract class SyncLoopService<TSync, TResult>(
    IServiceProvider services,
    TimeProvider time,
    RequestSyncSchedule schedule,
    TimeSpan pollInterval,
    ILogger logger) : BackgroundService
    where TSync : notnull
{
    /// <summary>Raised after every run of the loop (tests).</summary>
    public event Action<TResult>? RunCompleted;

    public bool TriggerPending => schedule.Triggered;

    public void Trigger() => schedule.Trigger();

    protected abstract string Timer { get; }

    protected abstract Task<TResult> RunAsync(TSync sync, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TSync sync;
        try
        {
            sync = services.GetRequiredService<TSync>();
        }
#pragma warning disable CA1031 // OpenAPI export at build time: without valid settings there is no database to sync.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(pollInterval, time, stoppingToken).ConfigureAwait(false);
                if (!schedule.IsDue())
                    continue;
                schedule.Started();
                try
                {
                    var result = await RunAsync(sync, stoppingToken).ConfigureAwait(false);
                    RunCompleted?.Invoke(result);
                }
#pragma warning disable CA1031 // A failed run is logged; the timer keeps running like IScheduledTimer.
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    SyncLoopLog.RunFailed(logger, e, Timer);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

internal static partial class SyncLoopLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Timer {Timer}: run failed")]
    public static partial void RunFailed(ILogger logger, Exception exception, string timer);
}
