using Microsoft.Extensions.Time.Testing;

namespace Snugshelf.Tests.Shared;

/// <summary>
/// <see cref="FakeTimeProvider"/> that counts how often its timers fire. Shows whether a clock jump wakes a hosted service
/// once or once per missed period (rule in <c>src/Snugshelf.Server/CLAUDE.md</c>, "No PeriodicTimer").
/// </summary>
public sealed class TimerCountingTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly TaskCompletionSource _timerCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _firings;

    public int Firings => Volatile.Read(ref _firings);

    public Task TimerCreated => _timerCreated.Task;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = base.CreateTimer(s =>
        {
            Interlocked.Increment(ref _firings);
            callback(s);
        }, state, dueTime, period);
        _timerCreated.TrySetResult();
        return timer;
    }
}
