using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Schreibpuffer für <c>User.LastActivityAt</c> und <c>Device.LastSeenAt</c> (M0 T10): Jeder angemeldete Request
/// meldet sich hier, geschrieben wird je User und Device höchstens einmal je <see cref="Interval"/>. Der Timer
/// <c>activity-flush</c> schreibt jede Minute, der Shutdown-Schritt 20 (Fortschrittspuffer, §9) den Rest.
/// Geschrieben wird per <c>ExecuteUpdate</c> ohne <c>Version</c>: Aktivität soll keine Änderung eines Admins
/// in einen Konflikt laufen lassen.
/// </summary>
public sealed partial class ActivityBuffer(IServiceProvider services, TimeProvider time, ILogger<ActivityBuffer> logger) : IScheduledTimer, IShutdownStep
{
    public const string TimerName = "activity-flush";

    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastUser = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastDevice = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _pendingUsers = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _pendingDevices = new();
    private readonly SemaphoreSlim _flush = new(1, 1);

    public string Name => TimerName;

    public string Cron => "* * * * *";

    int IShutdownStep.Order => ShutdownOrder.Progress;

    string IShutdownStep.Name => TimerName;

    internal int PendingCount => _pendingUsers.Count + _pendingDevices.Count;

    public void Touch(Guid userId, Guid deviceId)
    {
        var now = time.GetUtcNow();
        Mark(_lastUser, _pendingUsers, userId, now);
        Mark(_lastDevice, _pendingDevices, deviceId, now);
    }

    public Task RunAsync(CancellationToken cancellationToken) => FlushAsync(cancellationToken);

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        // Wait for a running flush even with nothing pending: it may hold entries touched before this call.
        await _flush.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pendingUsers.IsEmpty && _pendingDevices.IsEmpty)
                return;
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (userId, at) in Drain(_pendingUsers))
            {
                var value = SnugshelfDbContext.TruncateToMicroseconds(at);
                await db.Users.Where(u => u.Id == userId && (u.LastActivityAt == null || u.LastActivityAt < value))
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActivityAt, value), cancellationToken).ConfigureAwait(false);
            }
            foreach (var (deviceId, at) in Drain(_pendingDevices))
            {
                var value = SnugshelfDbContext.TruncateToMicroseconds(at);
                await db.Devices.Where(d => d.Id == deviceId && d.LastSeenAt < value)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, value), cancellationToken).ConfigureAwait(false);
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

    private static void Mark(ConcurrentDictionary<Guid, DateTimeOffset> last, ConcurrentDictionary<Guid, DateTimeOffset> pending, Guid id, DateTimeOffset now)
    {
        if (last.TryGetValue(id, out var written) && now - written < Interval)
            return;
        last[id] = now;
        pending[id] = now;
    }

    private static List<KeyValuePair<Guid, DateTimeOffset>> Drain(ConcurrentDictionary<Guid, DateTimeOffset> pending)
    {
        var items = new List<KeyValuePair<Guid, DateTimeOffset>>();
        foreach (var key in pending.Keys)
        {
            if (pending.TryRemove(key, out var at))
                items.Add(new(key, at));
        }
        return items;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing last activity failed")]
    private static partial void LogFlushFailed(ILogger logger, Exception exception);
}
