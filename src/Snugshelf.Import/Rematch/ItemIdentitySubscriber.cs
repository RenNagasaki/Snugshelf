using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Import.Rematch;

/// <summary>
/// Abo auf <c>ItemIdentityChanged</c> (ARCHITECTURE §3, D40, D48): stellt <c>import-rematch</c> mit den Items ein, wartende
/// Aufträge führt der Scheduler zusammen (die Events eines Scans oder Refreshs je Bibliothek in einem Job). Ohne ein einziges
/// Quell-Item (kein Import) nichts. Ein Fehler beim Einstellen erreicht den Absender nie.
/// </summary>
public sealed partial class ItemIdentitySubscriber(
    IEventBus bus, IServiceProvider services, ILogger<ItemIdentitySubscriber> logger) : IHostedService, IDisposable
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = bus.Subscribe<ItemIdentityChanged>(e => _ = EnqueueAsync(e));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    internal async Task EnqueueAsync(ItemIdentityChanged changed)
    {
        if (changed.ItemIds.Count == 0)
            return;
        try
        {
            // Erst beim Aufruf auflösen: der OpenAPI-Export startet die Hosted Services ohne DB.
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            var scheduler = services.GetRequiredService<IJobScheduler>();
            await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (!await db.ImportSourceItems.AnyAsync(CancellationToken.None).ConfigureAwait(false))
                    return;
            }
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRematch, null, null,
                ImportRematchJobParameters.ForItems(changed.LibraryId, changed.ItemIds)), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Der Absender (Refresh, Fix-Match) darf nie scheitern, der nächste Lauf gleicht ab.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogEnqueueFailed(logger, e, changed.LibraryId);
        }
    }

    public void Dispose() => _subscription?.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not queue import rematch for library {LibraryId}")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}
