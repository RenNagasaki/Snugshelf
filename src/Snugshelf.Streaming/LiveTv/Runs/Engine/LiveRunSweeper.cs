using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Hosted service of the channel runs: <see cref="ChannelRuns.SweepAsync"/> every second on the injected
/// <see cref="TimeProvider"/> (<c>Task.Delay</c>, never <c>PeriodicTimer</c>, so tests drive it with the fake clock), and
/// the channel client event (<c>removed</c>, <c>updated</c>) handed to <see cref="ChannelRuns.ChannelChangedAsync"/> through a
/// queue (the bus handler only enqueues). The runtime is resolved on the run, so the OpenAPI export starts without settings.
/// </summary>
public sealed partial class LiveRunSweeper(IServiceProvider services, IEventBus events, TimeProvider time, ILogger<LiveRunSweeper> logger) : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ChannelRuns runs;
        try
        {
            runs = services.GetRequiredService<ChannelRuns>();
        }
#pragma warning disable CA1031 // Without settings (OpenAPI export) the service stays idle; a real start fails earlier.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogInactive(logger, e.GetType().Name);
            return;
        }
        var changes = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
        using var subscription = events.Subscribe<ChannelClientEvent>(e =>
        {
            if (e.Change is ChannelChange.Removed or ChannelChange.Updated)
                changes.Writer.TryWrite(e.ChannelId);
        });
        var handler = HandleChangesAsync(runs, changes.Reader, stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Round, time, stoppingToken).ConfigureAwait(false);
                try
                {
                    await runs.SweepAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A failed round does not stop the service.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        changes.Writer.TryComplete();
        await handler.ConfigureAwait(false);
    }

    private async Task HandleChangesAsync(ChannelRuns runs, ChannelReader<Guid> changes, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var channelId in changes.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await runs.ChannelChangedAsync(channelId, stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // One channel change must not hold up the others.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Live run sweeper inactive: {Reason}")]
    private static partial void LogInactive(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Live run sweeper round failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
