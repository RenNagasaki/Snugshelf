using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Abo auf <c>ItemIdentityChanged</c> (D127): gemerkte Discover-Titel werden sofort zum Merker am Item, sobald ein Scan, Refresh
/// oder Fix-Match ihnen eine TMDB-ID gibt, damit auch der Hub <c>watchlist</c> sie gleich zeigt. Ein Fehler erreicht den Absender
/// nie, dann wandelt das nächste <c>GET /discover/watchlist</c> um.
/// </summary>
public sealed partial class WatchlistWishSubscriber(
    IEventBus bus, IServiceProvider services, ILogger<WatchlistWishSubscriber> logger) : IHostedService, IDisposable
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = bus.Subscribe<ItemIdentityChanged>(e => _ = AdoptAsync(e));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    internal async Task AdoptAsync(ItemIdentityChanged changed)
    {
        if (changed.ItemIds.Count == 0)
            return;
        try
        {
            // Erst beim Aufruf auflösen: der OpenAPI-Export startet die Hosted Services ohne DB.
            var discover = services.GetRequiredService<DiscoverService>();
            await discover.AdoptArrivedAsync(changed.ItemIds, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Der Absender (Refresh, Fix-Match) darf nie scheitern, das nächste Lesen der Merkliste wandelt um.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogAdoptFailed(logger, e, changed.LibraryId);
        }
    }

    public void Dispose() => _subscription?.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not move watchlist wishes to items of library {LibraryId}")]
    private static partial void LogAdoptFailed(ILogger logger, Exception exception, Guid libraryId);
}
