using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>
/// Enqueues the timer run of <c>feed-fetch</c> (no target) when a follow exists and no timer run waits or runs; a run for
/// one source (enqueued by <c>followFeed</c>) does not hold it back.
/// </summary>
public sealed partial class FeedFetchScheduler(IServiceProvider services, ILogger<FeedFetchScheduler> logger)
{
    /// <summary><c>true</c> when a job was enqueued.</summary>
    public async Task<bool> EnqueueIfDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            if (!scheduler.CanRun(JobKinds.FeedFetch))
                return false;
            await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await db.FeedFollows.AnyAsync(cancellationToken).ConfigureAwait(false))
                    return false;
                if (await db.Jobs.AnyAsync(j => j.Kind == JobKinds.FeedFetch && j.TargetId == null && (j.State == JobState.Queued || j.State == JobState.Running),
                        cancellationToken).ConfigureAwait(false))
                    return false;
            }
            await scheduler.EnqueueAsync(FeedFetchJobParameters.For(null), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogEnqueueFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enqueue the feed fetch")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Runs <see cref="FeedFetchScheduler"/> <see cref="FirstRun"/> after the start and then every <c>Feeds:FetchInterval</c>
/// (<c>Task.Delay</c> on the injected clock per round, so a clock jump fires once). The settings are read on the first
/// tick, not at construction: the OpenAPI export starts the hosted services without a valid configuration.
/// </summary>
public sealed class FeedFetchTicker(FeedFetchScheduler scheduler, IServiceProvider services, TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var wait = FirstRun;
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(wait, time, stoppingToken).ConfigureAwait(false);
                await scheduler.EnqueueIfDueAsync(stoppingToken).ConfigureAwait(false);
                wait = services.GetRequiredService<SnugshelfSettings>().Feeds.FetchInterval;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
