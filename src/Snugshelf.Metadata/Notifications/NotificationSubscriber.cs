using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;

namespace Snugshelf.Metadata.Notifications;

/// <summary>
/// Subscribes the notifiers to <see cref="RequestBecameAvailable"/> and <see cref="ItemsCreated"/> (D155). A failure never
/// reaches the publisher (request sync, scan); the entry is then missing, nothing retries it.
/// </summary>
public sealed partial class NotificationSubscriber(IEventBus bus, IServiceProvider services, ILogger<NotificationSubscriber> logger)
    : IHostedService, IDisposable
{
    private readonly List<IDisposable> _subscriptions = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscriptions.Add(bus.Subscribe<RequestBecameAvailable>(e => _ = RequestAsync(e)));
        _subscriptions.Add(bus.Subscribe<ItemsCreated>(e => _ = EpisodesAsync(e)));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private async Task RequestAsync(RequestBecameAvailable available)
    {
        try
        {
            // Resolved at the event: the OpenAPI export starts hosted services without a database.
            await services.GetRequiredService<RequestAvailableNotifier>().NotifyAsync(available, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The request sync must never fail because of a notification.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogRequestFailed(logger, e, available.RequestId);
        }
    }

    private async Task EpisodesAsync(ItemsCreated created)
    {
        if (created.ItemIds.Count == 0)
            return;
        try
        {
            await services.GetRequiredService<EpisodeOnShelfNotifier>().NotifyAsync(created, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The scan must never fail because of a notification.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogEpisodesFailed(logger, e, created.LibraryId);
        }
    }

    public void Dispose()
    {
        // Host shutdown and the container can dispose concurrently.
        IDisposable[] subscriptions;
        lock (_subscriptions)
        {
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }
        foreach (var subscription in subscriptions)
            subscription.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not notify the requester of request {RequestId}")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception, Guid requestId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not notify watchers of new episodes in library {LibraryId}")]
    private static partial void LogEpisodesFailed(ILogger logger, Exception exception, Guid libraryId);
}
