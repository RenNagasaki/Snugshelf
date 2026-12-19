using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Events;
using Snugshelf.Data;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Themes;

/// <summary>
/// Subscriber of <see cref="ThemeFilesChanged"/> (D155 (c)): re-applies only the theme of the named movies, no full
/// refresh. The event handler only queues (no writing in an event handler, review E-4); a background loop takes
/// <c>scan:{lib}</c> like the refresh, writes in blocks of <see cref="MetadataRefreshJobHandler.IdChunk"/> and reports
/// changed movies as <see cref="ItemsChanged"/>. A queued event lost on shutdown is caught by the next scan, which
/// compares the stored theme with the files again.
/// </summary>
public sealed partial class ThemeFilesChangedHandler(IEventBus bus, IServiceProvider services, ILogger<ThemeFilesChangedHandler> logger) : BackgroundService
{
    private readonly Channel<ThemeFilesChanged> _queue = Channel.CreateUnbounded<ThemeFilesChanged>(new UnboundedChannelOptions { SingleReader = true });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var subscription = bus.Subscribe<ThemeFilesChanged>(e => _queue.Writer.TryWrite(e));
        try
        {
            await foreach (var changed in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await ApplyAsync(changed, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, e, changed.LibraryId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: see the class summary for what happens to queued events.
        }
    }

    internal async Task ApplyAsync(ThemeFilesChanged changed, CancellationToken cancellationToken)
    {
        if (changed.ItemIds.Count == 0)
            return;
        // Resolved on use: the OpenAPI export starts hosted services without a database.
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var locks = services.GetRequiredService<IJobLock>();
        var refresher = services.GetRequiredService<MetadataRefresher>();
        var libraryId = changed.LibraryId;
        var updated = new List<Guid>();
        await using (await locks.AcquireAllAsync([JobLockKeys.Scan(libraryId)], cancellationToken).ConfigureAwait(false))
        {
            foreach (var chunk in changed.ItemIds.Distinct().Chunk(MetadataRefreshJobHandler.IdChunk))
            {
                await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var library = await db.Libraries.AsNoTracking().SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false);
                if (library is null || library.DeletingAt is not null)
                    return;
                var chunkChanged = await refresher.ReapplyMovieThemesAsync(db, library, chunk, cancellationToken).ConfigureAwait(false);
                if (chunkChanged.Count == 0)
                    continue;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                updated.AddRange(chunkChanged);
            }
        }
        if (updated.Count > 0)
            bus.Publish(new ItemsChanged(libraryId, updated));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not re-apply changed theme files of library {LibraryId}")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid libraryId);
}
