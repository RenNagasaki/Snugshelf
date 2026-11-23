using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Playback;

/// <summary>
/// Fortschrittspuffer (D81, H-1, ARCHITECTURE §9 Shutdown-Schritt 2): <c>LastStreamedAt</c>, <c>PausedSince</c> und
/// <c>PositionTicks</c> je Session, der letzte Wert gewinnt. Timer <c>progress-flush</c> alle 30 s, Shutdown-Schritt 20.
/// Geschrieben per <c>ExecuteUpdate</c> nur auf offene Sessions, ohne <c>Version</c> (wie <c>ActivityBuffer</c>).
/// </summary>
public sealed partial class PlaybackWriteBuffer(IServiceProvider services, ILogger<PlaybackWriteBuffer> logger)
    : IPlaybackWriteBuffer, IScheduledTimer, IShutdownStep
{
    public const string TimerName = "progress-flush";

    private readonly ConcurrentDictionary<Guid, PlaybackActivity> _pending = new();
    private readonly SemaphoreSlim _flush = new(1, 1);

    public string Name => TimerName;

    /// <summary>Alle 30 s (sechs Felder, Sekunden vorn).</summary>
    public string Cron => "*/30 * * * * *";

    int IShutdownStep.Order => ShutdownOrder.Progress;

    string IShutdownStep.Name => TimerName;

    internal int PendingCount => _pending.Count;

    public void Write(PlaybackActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        _pending.AddOrUpdate(activity.SessionId, activity, (_, previous) => activity with
        {
            LastStreamedAt = activity.LastStreamedAt > previous.LastStreamedAt ? activity.LastStreamedAt : previous.LastStreamedAt,
            PositionTicks = activity.PositionTicks ?? previous.PositionTicks,
            PausedChanged = activity.PausedChanged || previous.PausedChanged,
            PausedSince = activity.PausedChanged ? activity.PausedSince : previous.PausedSince,
        });
    }

    public Task RunAsync(CancellationToken cancellationToken) => FlushAsync(cancellationToken);

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        // Erst die Sperre, dann prüfen: Ein laufender Flush hat Einträge schon entnommen, aber noch nicht geschrieben.
        // Wer danach liest (Timeout setzt EndedAt = LastStreamedAt), muss auf ihn warten (verify 2026-11-23, Postgres).
        await _flush.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pending.IsEmpty)
                return;
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            foreach (var key in _pending.Keys)
            {
                if (!_pending.TryRemove(key, out var a))
                    continue;
                var at = SnugshelfDbContext.TruncateToMicroseconds(a.LastStreamedAt);
                var paused = a.PausedSince is { } p ? SnugshelfDbContext.TruncateToMicroseconds(p) : (DateTimeOffset?)null;
                var open = db.PlaybackSessions.Where(s => s.Id == a.SessionId && s.EndedAt == null);
                if (a.PositionTicks is { } position)
                {
                    await open.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastStreamedAt, at).SetProperty(s => s.PositionTicks, position),
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await open.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastStreamedAt, at), cancellationToken).ConfigureAwait(false);
                }
                if (a.PausedChanged)
                    await open.ExecuteUpdateAsync(u => u.SetProperty(s => s.PausedSince, paused), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException or System.Data.Common.DbException)
        {
            LogFlushFailed(logger, e);
        }
        finally
        {
            _flush.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing playback progress failed")]
    private static partial void LogFlushFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Timer <c>session-timeout</c> (kein <c>Job</c>, D54, H-9), alle 30 s: meldet Übergänge aktiv ↔ ruhend als Client-Event
/// <c>session</c> und schließt Sessions ohne Aktivität seit <c>Playback:StreamIdleHours</c> mit <c>Timeout</c>. Der Takt
/// betrifft nur die Meldung, Limits rechnen den Zustand live.
/// </summary>
public sealed class SessionTimeoutTimer(IServiceProvider services) : IScheduledTimer
{
    public string Name => "session-timeout";

    /// <summary>Alle 30 s (sechs Felder, Sekunden vorn), wie <c>progress-flush</c>.</summary>
    public string Cron => "*/30 * * * * *";

    public Task RunAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<ISessionRegistry>().CloseIdleAsync(cancellationToken);
}
