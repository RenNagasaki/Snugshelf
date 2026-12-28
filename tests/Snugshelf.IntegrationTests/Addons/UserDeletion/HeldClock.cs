using System.Collections.Concurrent;

namespace Snugshelf.IntegrationTests.Addons.UserDeletion;

/// <summary>
/// The system clock, except that timers with one of the held due times run only when the test fires them. A fake clock of
/// the whole host would also fire the host's timers, whose writes wait for the open deletion transaction on SQLite.
/// </summary>
internal sealed class HeldClock(params TimeSpan[] held) : TimeProvider
{
    private readonly ConcurrentQueue<HeldTimer> _timers = new();
    private readonly ConcurrentDictionary<TimeSpan, TaskCompletionSource> _created = new();

    /// <summary>Completes when the first timer with <paramref name="due"/> exists.</summary>
    public Task Created(TimeSpan due) => Signal(due).Task;

    public void Fire(TimeSpan due)
    {
        foreach (var timer in _timers.Where(t => t.Due == due))
            timer.Fire();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (!held.Contains(dueTime))
            return base.CreateTimer(callback, state, dueTime, period);
        var timer = new HeldTimer(dueTime, () => callback(state));
        _timers.Enqueue(timer);
        Signal(dueTime).TrySetResult();
        return timer;
    }

    private TaskCompletionSource Signal(TimeSpan due) =>
        _created.GetOrAdd(due, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    private sealed class HeldTimer(TimeSpan due, Action callback) : ITimer
    {
        private int _ended;

        public TimeSpan Due => due;

        public void Fire()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
                callback();
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => Volatile.Read(ref _ended) == 0;

        public void Dispose() => Interlocked.Exchange(ref _ended, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
