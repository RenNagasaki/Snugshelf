using Microsoft.Extensions.Hosting;
using Snugshelf.Core.Events;

namespace Snugshelf.Streaming.LiveTv.Schedule.Triggers;

/// <summary>
/// Module hosted service of the rating triggers: subscribes to <c>ItemsScanned</c>, <c>ItemsChanged</c>,
/// <c>ItemsRemoved</c>, <c>ItemsMerged</c> (target ids) and <c>ClipTagsChanged</c>, adds the ids to
/// <see cref="ChannelTriggerQueue"/> and lets <see cref="ChannelTriggerProcessor"/> drain it after a short quiet time,
/// so a scan's events form one batch. No database access at subscription time (OpenAPI export without a database).
/// </summary>
public sealed class ChannelTriggerService(IEventBus bus, ChannelTriggerQueue queue, ChannelTriggerProcessor processor, TimeProvider time)
    : BackgroundService
{
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    private IDisposable[] _subscriptions = [];

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _subscriptions =
        [
            bus.Subscribe<ItemsScanned>(e => queue.Add(e.LibraryId, e.ItemIds)),
            bus.Subscribe<ItemsChanged>(e => queue.Add(e.LibraryId, e.ItemIds)),
            bus.Subscribe<ItemsRemoved>(e => queue.Add(e.LibraryId, e.ItemIds)),
            bus.Subscribe<ItemsMerged>(e => queue.Add(e.LibraryId, e.Items.Select(m => m.IntoItemId))),
            bus.Subscribe<ClipTagsChanged>(e => queue.Add(null, e.ItemIds)),
        ];
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Unsubscribe();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await queue.WaitAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Quiet, time, stoppingToken).ConfigureAwait(false);
                await processor.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: what is pending is lost, the ticker's first round after the start recomputes every channel.
        }
    }

    public override void Dispose()
    {
        Unsubscribe();
        base.Dispose();
    }

    // Under WebApplicationFactory the factory dispose and Program's own shutdown stop the host at the same time.
    private void Unsubscribe()
    {
        foreach (var subscription in Interlocked.Exchange(ref _subscriptions, []))
            subscription.Dispose();
    }
}
