using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>
/// Abonnent von <c>ItemsScanned</c> (D126): stellt nur einen <c>trickplay</c> der Bibliothek mit den gemeldeten Items ein,
/// wartende Aufträge werden zusammengeführt. Ohne FFmpeg nichts (der Job scheiterte sonst nach jedem Scan).
/// </summary>
public sealed partial class TrickplayScanSubscriber(IEventBus bus, IServiceProvider services, ILogger<TrickplayScanSubscriber> logger) : IHostedService, IDisposable
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = bus.Subscribe<ItemsScanned>(e => _ = EnqueueAsync(e));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    internal async Task EnqueueAsync(ItemsScanned scanned)
    {
        if (scanned.ItemIds.Count == 0 || FfmpegTools.Ffmpeg is null)
            return;
        try
        {
            // Erst beim Aufruf auflösen: der OpenAPI-Export startet die Hosted Services ohne DB.
            var scheduler = services.GetRequiredService<IJobScheduler>();
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Trickplay, JobTargetTypes.Library, scanned.LibraryId,
                TrickplayJobParameters.ForItems(scanned.ItemIds)), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ein Fehler beim Einstellen darf den Scan nicht erreichen, die nächtliche Kette holt fehlende nach.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogEnqueueFailed(logger, e, scanned.LibraryId);
        }
    }

    public void Dispose() => _subscription?.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not queue trickplay for library {LibraryId}")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}
