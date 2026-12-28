using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons.HostWiring;

/// <summary>Who sees an open <see cref="AddonTransactionScope"/>: the callback's own flow and what it started, nobody else.</summary>
public sealed class AddonTransactionScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Refused()
    {
        try
        {
            AddonTransactionScope.ThrowIfActive();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    [Fact]
    public async Task A_scope_covers_its_flow_with_awaits_and_started_tasks_and_ends_with_its_disposal()
    {
        bool inside, afterAwait, inTask;
        var before = Refused();
        using (AddonTransactionScope.Enter())
        {
            inside = Refused();
            await Task.Yield();
            afterAwait = Refused();
            inTask = await Task.Run(Refused, Ct);
        }

        Assert.Equal((false, true, true, true, false), (before, inside, afterAwait, inTask, Refused()));
    }

    [Fact]
    public void The_end_of_an_inner_scope_leaves_the_outer_one_open()
    {
        bool inner, afterInner;
        using (AddonTransactionScope.Enter())
        {
            using (AddonTransactionScope.Enter())
                inner = Refused();
            afterInner = Refused();
        }

        Assert.Equal((true, true, false), (inner, afterInner, Refused()));
    }

    [Fact]
    public async Task A_scope_entered_in_an_async_method_is_not_seen_by_its_caller_or_a_parallel_flow()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = CallbackAsync();
        await entered.Task.WaitAsync(Ct);
        var caller = Refused();
        var parallel = await Task.Run(Refused, Ct);
        release.SetResult();

        Assert.Equal((false, false, true, false), (caller, parallel, await running, Refused()));

        async Task<bool> CallbackAsync()
        {
            using var scope = AddonTransactionScope.Enter();
            entered.SetResult();
            await release.Task;
            return Refused();
        }
    }

    [Fact]
    public async Task A_task_the_callback_left_running_is_free_again_once_the_scope_ended()
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(bool Before, bool After)> left;
        using (AddonTransactionScope.Enter())
            left = LeftRunningAsync();
        ended.SetResult();

        Assert.Equal((true, false), await left);

        async Task<(bool, bool)> LeftRunningAsync()
        {
            var before = Refused();
            await ended.Task;
            return (before, Refused());
        }
    }
}
