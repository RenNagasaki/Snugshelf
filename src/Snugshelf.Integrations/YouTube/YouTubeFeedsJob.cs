using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// Job <c>youtube-feeds</c> (D155 (i)): fetches the feed of every channel followed in a YouTube library not being
/// deleted, conditionally with the stored <c>ETag</c>/<c>Last-Modified</c>, four at a time, and applies each result
/// through <see cref="YouTubeFeedStore"/>. Counters: channels, not-modified, failed, new-videos, notifications.
/// </summary>
public sealed class YouTubeFeedsJob(IDbContextFactory<SnugshelfDbContext> contexts, YouTubeApi api, YouTubeFeedStore store) : IJobHandler
{
    private const int Parallelism = 4;

    public string Kind => JobKinds.YouTubeFeeds;

    private sealed record Target(Guid Id, string ChannelId, string? ETag, string? LastModified);

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.SetResult(await FetchAllAsync(context.ReportProgress, cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyDictionary<string, long>> FetchAllAsync(Action<double>? progress, CancellationToken cancellationToken)
    {
        List<Target> targets;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            targets = await FollowedChannels(db).OrderBy(c => c.Id).Select(c => new Target(c.Id, c.ChannelId, c.FeedETag, c.FeedLastModified))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        var counters = new ConcurrentDictionary<string, long>(StringComparer.Ordinal)
        {
            ["channels"] = targets.Count, ["not-modified"] = 0, ["failed"] = 0, ["new-videos"] = 0, ["notifications"] = 0,
        };
        var done = 0;
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken }, async (target, ct) =>
        {
            var fetch = await api.FetchFeedAsync(target.ChannelId, target.ETag, target.LastModified, ct).ConfigureAwait(false);
            var outcome = await store.ApplyAsync(target.Id, fetch, ct).ConfigureAwait(false);
            if (fetch.Status == YouTubeFeedStatus.NotModified)
                counters.AddOrUpdate("not-modified", 1, (_, v) => v + 1);
            if (outcome.Failed)
                counters.AddOrUpdate("failed", 1, (_, v) => v + 1);
            counters.AddOrUpdate("new-videos", outcome.NewVideos, (_, v) => v + outcome.NewVideos);
            counters.AddOrUpdate("notifications", outcome.Notifications, (_, v) => v + outcome.Notifications);
            progress?.Invoke((double)Interlocked.Increment(ref done) / targets.Count);
        }).ConfigureAwait(false);
        return counters.ToDictionary(StringComparer.Ordinal);
    }

    /// <summary>Channels with a follower in a YouTube library not being deleted.</summary>
    public static IQueryable<YouTubeChannel> FollowedChannels(SnugshelfDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.YouTubeChannels.AsNoTracking().Where(c => db.YouTubeFollows.Any(f => f.YouTubeChannelId == c.Id
            && db.Libraries.Any(l => l.Id == f.LibraryId && l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null)));
    }
}

/// <summary>
/// Every <see cref="Tick"/> enqueues <c>youtube-feeds</c> when a followed channel exists and no such job waits or runs
/// (<c>Task.Delay</c> per round, so a clock jump fires once).
/// </summary>
public sealed partial class YouTubeFeedTicker(IServiceProvider services, TimeProvider time, ILogger<YouTubeFeedTicker> logger) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Tick, time, stoppingToken).ConfigureAwait(false);
                await EnqueueIfDueAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary><c>true</c> when a job was enqueued.</summary>
    public async Task<bool> EnqueueIfDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            if (!scheduler.CanRun(JobKinds.YouTubeFeeds))
                return false;
            await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await YouTubeFeedsJob.FollowedChannels(db).AnyAsync(cancellationToken).ConfigureAwait(false))
                    return false;
                if (await db.Jobs.AnyAsync(j => j.Kind == JobKinds.YouTubeFeeds && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken)
                        .ConfigureAwait(false))
                    return false;
            }
            await scheduler.EnqueueAsync(new JobRequest(JobKinds.YouTubeFeeds), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogEnqueueFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enqueue the YouTube feed fetch")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}
