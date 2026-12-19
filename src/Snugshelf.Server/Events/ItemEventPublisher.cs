using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Server.Events;

/// <summary>
/// Macht aus den Domain-Events <see cref="ItemsScanned"/>, <see cref="ItemsChanged"/> und <see cref="ItemsMerged"/> die
/// Client-Events <c>item</c>, <c>item-merged</c> und <c>library-changed</c> (M2 Welle 0b). Liest Bibliothek und wirksame
/// Altersfreigabe frisch (die Sichtbarkeit prüft <c>EventVisibility</c> je Empfänger). <b>Drossel</b> (Review
/// <c>2026-11-21-m2-plans</c> H-3): mehr als <see cref="MaxItemEvents"/> Items in einem Event → ein <c>library-changed</c>
/// statt einzelner Events, ebenso wenn ein Item inzwischen verborgen ist (entfernt, Bibliothek im Löschen).
/// </summary>
public sealed partial class ItemEventPublisher(
    IEventBus bus,
    IServiceProvider services,
    ILogger<ItemEventPublisher> logger) : IHostedService, IDisposable
{
    public const int MaxItemEvents = 50;

    private readonly List<IDisposable> _subscriptions = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private int _running;
    private TaskCompletionSource? _drained;
    private bool _stopped;
    private bool _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscriptions.Add(bus.Subscribe<ItemsScanned>(e => Run(ct => PublishChangedAsync(e.LibraryId, e.ItemIds, ct))));
        _subscriptions.Add(bus.Subscribe<ItemsChanged>(e => Run(ct => PublishChangedAsync(e.LibraryId, e.ItemIds, ct))));
        _subscriptions.Add(bus.Subscribe<ItemsMerged>(e => Run(ct => PublishMergedAsync(e, ct))));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Abos lösen, laufende Übersetzungen über das Token abbrechen und auf sie warten: Sonst öffnete eine noch nach der
    /// Entsorgung des Hosts eine Verbindung (wie <see cref="CleanupEventPublisher.StopAsync"/>).
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task drained;
        lock (_gate)
        {
            _stopped = true;
            if (_running == 0)
                drained = Task.CompletedTask;
            else
            {
                _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                drained = _drained.Task;
            }
        }
        Dispose();
        await drained.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Atomar einmalig: Der Host kann parallel zu <c>StopAsync</c> entsorgen (siehe <see cref="CleanupEventPublisher.StopAsync"/>).</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = _stopped = true;
        }
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>Für Tests: dieselbe Übersetzung, abwartbar.</summary>
    public async Task PublishChangedAsync(Guid libraryId, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
            return;
        if (itemIds.Count > MaxItemEvents)
        {
            bus.Publish(new LibraryChangedEvent(libraryId));
            return;
        }
        var entries = await EntriesAsync(itemIds, cancellationToken).ConfigureAwait(false);
        foreach (var id in itemIds.Distinct())
        {
            if (entries.TryGetValue(id, out var entry))
                bus.Publish(new ItemChangedEvent(entry.LibraryId, id, entry.EffectiveAgeRating));
        }
        if (entries.Count < itemIds.Distinct().Count())
            bus.Publish(new LibraryChangedEvent(libraryId));
    }

    public async Task PublishMergedAsync(ItemsMerged merged, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(merged);
        if (merged.Items.Count == 0)
            return;
        if (merged.Items.Count > MaxItemEvents)
        {
            bus.Publish(new LibraryChangedEvent(merged.LibraryId));
            return;
        }
        var entries = await EntriesAsync([.. merged.Items.Select(m => m.IntoItemId)], cancellationToken).ConfigureAwait(false);
        foreach (var pair in merged.Items)
        {
            if (entries.TryGetValue(pair.IntoItemId, out var entry))
                bus.Publish(new ItemMergedEvent(entry.LibraryId, pair.FromItemId, pair.IntoItemId, entry.EffectiveAgeRating));
        }
    }

    internal sealed record Entry(Guid Id, Guid LibraryId, int? EffectiveAgeRating);

    private Task<Dictionary<Guid, Entry>> EntriesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        VisibleEntriesAsync(services, itemIds, cancellationToken);

    /// <summary>
    /// Bibliothek und wirksame Altersfreigabe nur nicht verborgener Items (Admin-Sicht von <c>VisibleItemsFor</c>: nicht
    /// entfernt, Bibliothek nicht im Löschen). Auch für <see cref="CleanupEventPublisher"/>.
    /// </summary>
    internal static async Task<Dictionary<Guid, Entry>> VisibleEntriesAsync(IServiceProvider services, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        var ids = itemIds.Distinct().ToList();
        // Erst beim Aufruf auflösen: Der OpenAPI-Export baut den Host ohne DB.
        await using var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty)).Where(i => ids.Contains(i.Id))
            .Select(i => new Entry(i.Id, i.LibraryId, i.EffectiveAgeRating))
            .ToDictionaryAsync(e => e.Id, cancellationToken).ConfigureAwait(false);
    }

    private void Run(Func<CancellationToken, Task> work)
    {
        CancellationToken stopping;
        lock (_gate)
        {
            if (_stopped)
                return;
            _running++;
            stopping = _stopping.Token;
        }
        _ = RunAsync(work, stopping);
    }

    private async Task RunAsync(Func<CancellationToken, Task> work, CancellationToken stopping)
    {
        try
        {
            await work(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Ein Fehler beim Übersetzen darf den Absender (Scan, Refresh) nicht treffen.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogFailed(logger, e);
        }
        finally
        {
            lock (_gate)
            {
                if (--_running == 0)
                    _drained?.TrySetResult();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Translating item events for clients failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
