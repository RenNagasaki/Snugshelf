using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>
/// A clock only the test moves. Timers up to <see cref="FireAtOnce"/> (retry waits) fire when they are set and are kept in
/// <see cref="Waits"/>; the longer ones (budgets, the limit of a call) wait for the clock.
/// </summary>
internal sealed class TestClock() : FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero))
{
    private readonly ConcurrentQueue<TimeSpan> _waits = new();
    private readonly ConcurrentDictionary<TimeSpan, TaskCompletionSource> _set = new();

    public TimeSpan FireAtOnce { get; init; }

    public IReadOnlyList<TimeSpan> Waits => [.. _waits];

    /// <summary>Completes when a timer of <paramref name="dueTime"/> has been created.</summary>
    public Task TimerSetAsync(TimeSpan dueTime, CancellationToken cancellationToken) => Signal(dueTime).Task.WaitAsync(cancellationToken);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime > TimeSpan.Zero && dueTime <= FireAtOnce)
        {
            _waits.Enqueue(dueTime);
            // Not inline: the caller has not stored its timer yet.
            ThreadPool.QueueUserWorkItem(_ => callback(state));
            return base.CreateTimer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        var timer = base.CreateTimer(callback, state, dueTime, period);
        Signal(dueTime).TrySetResult();
        return timer;
    }

    private TaskCompletionSource Signal(TimeSpan dueTime) =>
        _set.GetOrAdd(dueTime, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}
