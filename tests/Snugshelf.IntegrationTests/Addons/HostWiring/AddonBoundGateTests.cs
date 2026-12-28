using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons.HostWiring;

/// <summary>Order and end of the calls through one <see cref="AddonBoundGate"/>.</summary>
public sealed class AddonBoundGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Closing_waits_for_the_running_call_and_refuses_every_later_one()
    {
        var gate = new AddonBoundGate();
        var call = await gate.EnterAsync(Ct);

        var closing = gate.CloseAsync();
        var closedWhileRunning = closing.IsCompleted;
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.EnterAsync(Ct));
        call.Dispose();
        await closing.WaitAsync(Ct);

        Assert.False(closedWhileRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.EnterAsync(Ct));
        await gate.CloseAsync().WaitAsync(Ct);
    }

    [Fact]
    public async Task A_call_waiting_at_the_close_is_refused_and_does_not_hold_the_close_up()
    {
        var gate = new AddonBoundGate();
        var call = await gate.EnterAsync(Ct);
        var waiting = gate.EnterAsync(Ct);

        var closing = gate.CloseAsync();
        var states = (waiting.IsCompleted, closing.IsCompleted);
        call.Dispose();

        Assert.Equal((false, false), states);
        await Assert.ThrowsAsync<InvalidOperationException>(() => waiting);
        await closing.WaitAsync(Ct);
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_the_gate_usable_and_a_second_disposal_frees_no_second_turn()
    {
        var gate = new AddonBoundGate();
        var first = await gate.EnterAsync(Ct);
        using var cancelled = new CancellationTokenSource();
        var waiting = gate.EnterAsync(cancelled.Token);
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        first.Dispose();
        first.Dispose();
        var second = await gate.EnterAsync(Ct);
        var third = gate.EnterAsync(Ct);

        Assert.False(third.IsCompleted);
        second.Dispose();
        (await third.WaitAsync(Ct)).Dispose();
    }

    [Fact]
    public async Task Parallel_calls_run_one_after_another_and_none_starts_after_the_close()
    {
        var gate = new AddonBoundGate();
        var inside = 0;
        var most = 0;
        var closed = false;
        var startedAfterClose = 0;
        var ran = 0;
        var tenth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var calls = Enumerable.Range(0, 200).Select(_ => Task.Run(CallAsync, Ct)).ToList();
        await tenth.Task.WaitAsync(Ct);
        await gate.CloseAsync().WaitAsync(Ct);
        Volatile.Write(ref closed, true);
        var insideAtClose = Volatile.Read(ref inside);
        var outcomes = await Task.WhenAll(calls);

        Assert.Equal((1, 0, 0), (most, insideAtClose, startedAfterClose));
        Assert.Equal(ran, outcomes.Count(ok => ok));
        Assert.InRange(ran, 10, 200);

        async Task<bool> CallAsync()
        {
            IDisposable call;
            try
            {
                call = await gate.EnterAsync(Ct);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            using (call)
            {
                most = Math.Max(most, Interlocked.Increment(ref inside));
                if (Volatile.Read(ref closed))
                    Interlocked.Increment(ref startedAfterClose);
                await Task.Yield();
                if (Interlocked.Increment(ref ran) == 10)
                    tenth.SetResult();
                Interlocked.Decrement(ref inside);
            }
            return true;
        }
    }
}
