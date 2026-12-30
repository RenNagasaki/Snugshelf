using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbBudgetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> NeverAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return 1;
    }

    [Theory]
    [InlineData(nameof(TmdbCallKind.Refresh), 28)]
    [InlineData(nameof(TmdbCallKind.Request), 4.5)]
    [InlineData(nameof(TmdbCallKind.List), 14)]
    [InlineData(nameof(TmdbCallKind.AiredEpisodes), 9)]
    public async Task A_call_ends_with_its_budget_as_an_outage(string kind, double seconds)
    {
        var tmdb = new TmdbFixture();

        var call = tmdb.Budget.RunAsync(Enum.Parse<TmdbCallKind>(kind), NeverAsync, Ct);
        tmdb.Clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        Assert.False(call.IsCompleted);
        tmdb.Clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => call);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation_even_when_the_budget_ends_too()
    {
        var tmdb = new TmdbFixture();
        using var caller = new CancellationTokenSource();

        var call = tmdb.Budget.RunAsync(TmdbCallKind.Refresh, NeverAsync, caller.Token);
        await caller.CancelAsync();
        tmdb.Clock.Advance(TimeSpan.FromSeconds(28));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task A_result_and_a_failure_of_the_call_pass_unchanged()
    {
        var tmdb = new TmdbFixture();
        var failure = new InvalidOperationException("broken");

        Assert.Equal(7, await tmdb.Budget.RunAsync(TmdbCallKind.List, _ => Task.FromResult(7), Ct));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tmdb.Budget.RunAsync(TmdbCallKind.List, _ => Task.FromException<int>(failure), Ct)));
    }
}
