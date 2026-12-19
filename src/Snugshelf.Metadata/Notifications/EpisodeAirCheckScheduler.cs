using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Notifications;

/// <summary>
/// Daily trigger of <c>episode-air-check</c> (D155 (e)): every <see cref="Tick"/> it enqueues the job when
/// <c>EpisodeAirCheckedThrough</c> is before today in <c>Server:TimeZone</c> and no such job waits or runs, so a day
/// missed while the server was off is caught up on the next tick.
/// </summary>
public sealed partial class EpisodeAirCheckScheduler(IServiceProvider services, TimeProvider time, ILogger<EpisodeAirCheckScheduler> logger) : BackgroundService
{
    internal static readonly TimeSpan Tick = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeZoneInfo zone;
        try
        {
            zone = CronPlan.Zone(services.GetRequiredService<SnugshelfSettings>().Server.TimeZone);
        }
#pragma warning disable CA1031 // OpenAPI export at build time: without valid settings there is nothing to schedule.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Tick, time, stoppingToken).ConfigureAwait(false);
                await EnqueueIfDueAsync(zone, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary><c>true</c> when a job was enqueued.</summary>
    internal async Task<bool> EnqueueIfDueAsync(TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            if (!scheduler.CanRun(JobKinds.EpisodeAirCheck))
                return false;
            var today = EpisodeAirRules.DateIn(time.GetUtcNow(), zone);
            await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                var checkedThrough = await db.ServerSettings.AsNoTracking().Where(s => s.Id == Snugshelf.Core.Entities.ServerSettings.SingletonId)
                    .Select(s => s.EpisodeAirCheckedThrough).SingleAsync(cancellationToken).ConfigureAwait(false);
                if (checkedThrough is { } done && done >= today)
                    return false;
                if (await db.Jobs.AnyAsync(j => j.Kind == JobKinds.EpisodeAirCheck && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken)
                        .ConfigureAwait(false))
                    return false;
            }
            await scheduler.EnqueueAsync(new JobRequest(JobKinds.EpisodeAirCheck), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogEnqueueFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enqueue the episode air check")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}
