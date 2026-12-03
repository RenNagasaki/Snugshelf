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
    private Task? _loop;
    private int _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscriptions.Add(bus.Subscribe<CleanupCandidateChanged>(e => _candidates.Writer.TryWrite(e)));
        _subscriptions.Add(bus.Subscribe<CleanupRunChanged>(e =>
            bus.Publish(new CleanupRunClientEvent(e.RunId, e.RuleId, e.State, e.PausedReason, e.Items, e.Bytes))));
        // Read before Task.Run: a stop right after the start may dispose the source before the loop runs.
        var stopping = _stopping.Token;
        _loop = Task.Run(() => LoopAsync(stopping), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Abos lösen, Kanal schließen, Schleife abbrechen und auf sie warten: Eine laufende Abfrage bricht über das Token ab,
    /// sonst öffnete sie nach der Entsorgung des Hosts noch eine Verbindung (unter SQLite legt das die DB-Datei neu an).
    /// Ein offenes Bündel entfällt. Unter <c>WebApplicationFactory</c> entsorgt der Host parallel, während hier gewartet
    /// wird, deshalb ist <see cref="Dispose"/> atomar einmalig.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var loop = _loop;
        Dispose();
        if (loop is not null)
            await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _candidates.Writer.TryComplete();
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>Für Tests: ein Bündel übersetzen, abwartbar. Je Item zählt der letzte Stand im Bündel.</summary>
    public async Task PublishCandidatesAsync(IReadOnlyList<CleanupCandidateChanged> changes, CancellationToken cancellationToken = default)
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
        var ratings = await ItemEventPublisher.VisibleEntriesAsync(services, [.. wanted.Select(c => c.ItemId)], cancellationToken).ConfigureAwait(false);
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
                    await PublishCandidatesAsync(batch, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    return;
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
