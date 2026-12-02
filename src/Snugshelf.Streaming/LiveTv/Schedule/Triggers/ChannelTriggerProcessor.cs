using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.Streaming.LiveTv.Schedule.Triggers;

/// <summary>
/// Drains <see cref="ChannelTriggerQueue"/> (LIVE_TV "Rating, access and visibility", work package "Materialization,
/// rating and job"): maps the items to channels, takes <c>channel:{id}</c> of all of them, and only then reads the stored
/// rating, so it serializes with the job and the API writes. Sets <c>RatingStale</c> where a rise is possible, commits,
/// releases, publishes the audience change and requests <c>RebuildFrom(now)</c> for every affected channel. Batches run
/// one at a time; a failure is logged and the batch is dropped (the next run of the channel recomputes anyway).
/// </summary>
public sealed partial class ChannelTriggerProcessor(ChannelTriggerQueue queue, IServiceProvider services, TimeProvider time,
    ILogger<ChannelTriggerProcessor> logger) : IDisposable
{
    private const int ChunkSize = 500;

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Processes what is pending now; returns after every batch taken before or by this call is done.</summary>
    public async Task ProcessPendingAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var batch = queue.Take();
            if (batch.IsEmpty)
                return;
            try
            {
                await ProcessAsync(batch, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, e, batch.ItemIds.Count, batch.LibraryIds.Count);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ProcessAsync(ChannelTriggerBatch batch, CancellationToken cancellationToken)
    {
        // Resolved on the call: the OpenAPI export starts the hosted services without a database.
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var calculator = services.GetRequiredService<ChannelRatingCalculator>();
        var audiences = services.GetRequiredService<ChannelAudienceLoader>();
        var visibility = services.GetRequiredService<IItemVisibilityCache>();
        var locks = services.GetRequiredService<IJobLock>();

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var affected = new Dictionary<Guid, AffectedChannel>();
        if (batch.ItemIds.Count > 0)
        {
            foreach (var channel in await calculator.AffectedChannelsAsync(db, batch.ItemIds, cancellationToken).ConfigureAwait(false))
                affected[channel.ChannelId] = channel;
        }
        if (batch.LibraryIds.Count > 0 || batch.AnyClipLibrary)
        {
            var collapsed = await ChannelRatingCalculator.AffectedChannelsOfLibrariesAsync(db, batch.LibraryIds, batch.AnyClipLibrary, cancellationToken)
                .ConfigureAwait(false);
            foreach (var channel in collapsed)
                affected[channel.ChannelId] = channel;
        }
        if (affected.Count == 0)
            return;

        IReadOnlyDictionary<Guid, ChannelAudience> before;
        IReadOnlyDictionary<Guid, ChannelAudience> after = new Dictionary<Guid, ChannelAudience>();
        var flagged = new List<Guid>();
        await using (await locks.AcquireAllAsync(affected.Keys.Order().Select(JobLockKeys.Channel), cancellationToken).ConfigureAwait(false))
        {
            before = await audiences.LoadAsync(db, affected.Keys, cancellationToken).ConfigureAwait(false);
            foreach (var (channelId, audience) in before.OrderBy(b => b.Key))
            {
                if (audience.RatingStale)
                    continue;
                var owner = await visibility.GetViewerAsync(audience.OwnerUserId, cancellationToken).ConfigureAwait(false);
                if (affected[channelId].CanRaise(audience, owner))
                    flagged.Add(channelId);
            }
            if (flagged.Count > 0)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                foreach (var chunk in flagged.Chunk(ChunkSize))
                {
                    await db.Channels.Where(c => chunk.Contains(c.Id))
                        .ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true), cancellationToken).ConfigureAwait(false);
                }
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                after = await audiences.LoadAsync(db, flagged, cancellationToken).ConfigureAwait(false);
            }
        }

        var events = services.GetRequiredService<ChannelEvents>();
        foreach (var channelId in flagged.Where(after.ContainsKey))
            events.Updated(channelId, before[channelId], after[channelId]);
        var now = time.GetUtcNow();
        var requests = services.GetRequiredService<IChannelScheduleRequests>();
        await requests.RequestAsync([.. before.Keys.Order().Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.RebuildFrom, now))],
            cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _gate.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Channel triggers for {Items} items and {Libraries} libraries failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, int items, int libraries);
}
