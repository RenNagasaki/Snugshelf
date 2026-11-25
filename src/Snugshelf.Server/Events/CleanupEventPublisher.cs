using System.Threading.Channels;
using Snugshelf.Core.Events;

namespace Snugshelf.Server.Events;

/// <summary>
/// Macht aus <see cref="CleanupCandidateChanged"/> das Client-Event <c>cleanup-candidate</c> und aus
/// <see cref="CleanupRunChanged"/> <c>cleanup-run</c> (M4 Welle 0b, Review M-9). Kandidaten-Events sammelt er kurz
/// (<see cref="BatchWindow"/>) und liest Bibliothek und Altersfreigabe gebündelt; mehr als
/// <see cref="ItemEventPublisher.MaxItemEvents"/> Items einer Bibliothek in einem Bündel → ein <c>library-changed</c>
/// (Drossel wie bei <c>item</c>), ebenso für inzwischen verborgene Items.
/// </summary>
public sealed partial class CleanupEventPublisher(
    IEventBus bus,
    IServiceProvider services,
    ILogger<CleanupEventPublisher> logger) : IHostedService, IDisposable
{
    public static readonly TimeSpan BatchWindow = TimeSpan.FromMilliseconds(200);

    private readonly List<IDisposable> _subscriptions = [];
    private readonly Channel<CleanupCandidateChanged> _candidates = Channel.CreateUnbounded<CleanupCandidateChanged>(new() { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private bool _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscriptions.Add(bus.Subscribe<CleanupCandidateChanged>(e => _candidates.Writer.TryWrite(e)));
        _subscriptions.Add(bus.Subscribe<CleanupRunChanged>(e =>
            bus.Publish(new CleanupRunClientEvent(e.RunId, e.RuleId, e.State, e.PausedReason, e.Items, e.Bytes))));
        _ = Task.Run(() => LoopAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Synchron wie <see cref="ItemEventPublisher"/>: Abos lösen, Kanal schließen, Schleife abbrechen, nicht auf sie warten
    /// (ein wartendes <c>StopAsync</c> ließ die Entsorgung des Hosts parallel laufen). Ein offenes Bündel entfällt.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _candidates.Writer.TryComplete();
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>Für Tests: ein Bündel übersetzen, abwartbar. Je Item zählt der letzte Stand im Bündel.</summary>
    public async Task PublishCandidatesAsync(IReadOnlyList<CleanupCandidateChanged> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
            return;
        var latest = new Dictionary<Guid, CleanupCandidateChanged>();
        foreach (var change in changes)
            latest[change.ItemId] = change;
        var crowded = latest.Values.GroupBy(c => c.LibraryId).Where(g => g.Count() > ItemEventPublisher.MaxItemEvents).Select(g => g.Key).ToHashSet();
        foreach (var library in crowded)
            bus.Publish(new LibraryChangedEvent(library));
        var wanted = latest.Values.Where(c => !crowded.Contains(c.LibraryId)).ToList();
        if (wanted.Count == 0)
            return;
        var ratings = await ItemEventPublisher.VisibleEntriesAsync(services, [.. wanted.Select(c => c.ItemId)]).ConfigureAwait(false);
        var hidden = new HashSet<Guid>();
        foreach (var change in wanted)
        {
            if (ratings.TryGetValue(change.ItemId, out var entry))
                bus.Publish(new CleanupCandidateClientEvent(entry.LibraryId, change.ItemId, entry.EffectiveAgeRating, change.State, change.DeleteAt));
            else
                hidden.Add(change.LibraryId);
        }
        foreach (var library in hidden)
            bus.Publish(new LibraryChangedEvent(library));
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        var reader = _candidates.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stopping).ConfigureAwait(false))
            {
                await Task.Delay(BatchWindow, stopping).ConfigureAwait(false);
                var batch = new List<CleanupCandidateChanged>();
                while (batch.Count < 10_000 && reader.TryRead(out var change))
                    batch.Add(change);
                try
                {
                    await PublishCandidatesAsync(batch).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Ein Fehler beim Übersetzen darf weitere Events nicht aufhalten.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Translating cleanup candidate events for clients failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
