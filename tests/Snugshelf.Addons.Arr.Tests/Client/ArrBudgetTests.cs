namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrBudgetTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> NeverAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return 1;
    }

    [Theory]
    [InlineData(nameof(ArrCallKind.Work), 105)]
    [InlineData(nameof(ArrCallKind.Dates), 840)]
    [InlineData(nameof(ArrCallKind.Options), 14)]
    public async Task A_call_ends_with_its_budget_as_an_outage(string kind, int seconds)
    {
        var arr = new ArrFixture();

        var call = arr.Budget.RunAsync(Enum.Parse<ArrCallKind>(kind), NeverAsync, Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(seconds) - Tick);
        Assert.False(call.IsCompleted);
        arr.Clock.Advance(Tick);

        Assert.Equal("arr.unreachable", (await Assert.ThrowsAsync<ArrApiException>(() => call)).Code);
    }

    [Fact]
    public async Task A_running_arr_call_ends_with_the_budget_as_an_outage()
    {
        var arr = new ArrFixture(new SilentHandler());

        var call = arr.Budget.RunAsync(ArrCallKind.Options, token => arr.Api.GetTagsAsync(ArrFixture.Radarr, token), Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(14));

        Assert.Equal("arr.unreachable", (await Assert.ThrowsAsync<ArrApiException>(() => call)).Code);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation_even_when_the_budget_ends_too()
    {
        var arr = new ArrFixture();
        using var caller = new CancellationTokenSource();

        var call = arr.Budget.RunAsync(ArrCallKind.Work, NeverAsync, caller.Token);
        await caller.CancelAsync();
        arr.Clock.Advance(TimeSpan.FromSeconds(105));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task A_result_and_a_failure_of_the_call_pass_unchanged()
    {
        var arr = new ArrFixture();
        var failure = new ArrApiException(ArrErrors.Unauthorized, "no");

        Assert.Equal(7, await arr.Budget.RunAsync(ArrCallKind.Work, _ => Task.FromResult(7), Ct));
        Assert.Same(failure, await Assert.ThrowsAsync<ArrApiException>(() =>
            arr.Budget.RunAsync(ArrCallKind.Work, _ => Task.FromException<int>(failure), Ct)));
    }

    [Fact]
    public async Task The_calls_of_one_budget_share_its_time_and_a_call_after_the_end_does_not_start()
    {
        var arr = new ArrFixture();
        using var scope = arr.Budget.Start(ArrCallKind.Work, Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(60));

        var first = scope.RunAsync(NeverAsync);
        var second = scope.RunAsync(NeverAsync);
        Assert.False(scope.Ended);
        arr.Clock.Advance(TimeSpan.FromSeconds(45));

        Assert.True(scope.Ended);
        await Assert.ThrowsAsync<ArrApiException>(() => first);
        await Assert.ThrowsAsync<ArrApiException>(() => second);
        var started = false;
        await Assert.ThrowsAsync<ArrApiException>(() => scope.RunAsync(_ => Task.FromResult(started = true)));
        Assert.False(started);
    }

    [Fact]
    public async Task The_rest_of_the_time_goes_until_one_second_before_the_limit_of_the_host()
    {
        var arr = new ArrFixture();
        using var scope = arr.Budget.Start(ArrCallKind.Work, Ct);
        arr.Clock.Advance(TimeSpan.FromSeconds(105));

        Assert.Equal(5, await scope.RunInRestAsync(_ => Task.FromResult(5)));
        var last = scope.RunInRestAsync(NeverAsync);
        arr.Clock.Advance(TimeSpan.FromSeconds(14) - Tick);
        Assert.False(last.IsCompleted);
        arr.Clock.Advance(Tick);

        Assert.Equal("arr.unreachable", (await Assert.ThrowsAsync<ArrApiException>(() => last)).Code);
        await Assert.ThrowsAsync<ArrApiException>(() => scope.RunInRestAsync(_ => Task.FromResult(6)));
    }
}
