using System.Net;
using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexBudgetTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private readonly TaskCompletionSource _plexTvAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> NeverAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return 1;
    }

    private static async IAsyncEnumerable<int> AfterAsync(TestClock clock, TimeSpan[] waits, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < waits.Length; i++)
        {
            await Task.Delay(waits[i], clock, token);
            yield return i;
        }
    }

    private static async Task<ImportFailureReason?> ReasonAsync(Func<Task> call) =>
        (await Assert.ThrowsAsync<ImportSourceUnavailableException>(call)).Reason;

    [Theory]
    [InlineData(nameof(PlexCallKind.Job), 840)]
    [InlineData(nameof(PlexCallKind.Connection), 105)]
    [InlineData(nameof(PlexCallKind.SignIn), 14)]
    [InlineData(nameof(PlexCallKind.Picture), 9)]
    public async Task A_call_ends_with_its_budget_as_an_outage(string kind, int seconds)
    {
        var plex = new PlexFixture();

        var call = plex.Budget.RunAsync(Enum.Parse<PlexCallKind>(kind), NeverAsync, Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(seconds) - Tick);
        Assert.False(call.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.Equal(ImportFailureReason.Unreachable, await ReasonAsync(() => call));
    }

    [Theory]
    [InlineData(nameof(PlexCallKind.Job), 840)]
    [InlineData(nameof(PlexCallKind.Connection), 105)]
    public async Task A_step_of_a_list_ends_with_its_budget_as_an_outage(string kind, int seconds)
    {
        var plex = new PlexFixture();
        await using var list = plex.Budget.EnumerateAsync(Enum.Parse<PlexCallKind>(kind),
            step => AfterAsync(plex.Clock, [TimeSpan.FromDays(1)], step.Token), Ct).GetAsyncEnumerator(Ct);

        var move = list.MoveNextAsync().AsTask();
        plex.Clock.Advance(TimeSpan.FromSeconds(seconds) - Tick);
        Assert.False(move.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.Equal(ImportFailureReason.Unreachable, await ReasonAsync(() => move));
    }

    [Fact]
    public async Task The_time_of_a_list_starts_anew_with_every_element_and_stands_still_between_them()
    {
        var plex = new PlexFixture();
        var minutes = TimeSpan.FromMinutes(13);
        await using var list = plex.Budget.EnumerateAsync(PlexCallKind.Job,
            step => AfterAsync(plex.Clock, [minutes, minutes, TimeSpan.FromMinutes(15)], step.Token), Ct).GetAsyncEnumerator(Ct);

        for (var i = 0; i < 2; i++)
        {
            var move = list.MoveNextAsync().AsTask();
            plex.Clock.Advance(minutes);
            Assert.True(await move);
            Assert.Equal(i, list.Current);
            plex.Clock.Advance(TimeSpan.FromMinutes(30));
        }
        var last = list.MoveNextAsync().AsTask();
        plex.Clock.Advance(TimeSpan.FromMinutes(14));

        Assert.Equal(ImportFailureReason.Unreachable, await ReasonAsync(() => last));
    }

    [Fact]
    public async Task A_list_ends_after_its_last_element()
    {
        var plex = new PlexFixture();
        var read = new List<int>();

        await foreach (var i in plex.Budget.EnumerateAsync(PlexCallKind.Job, step => AfterAsync(plex.Clock, [TimeSpan.Zero, TimeSpan.Zero], step.Token), Ct))
            read.Add(i);

        Assert.Equal([0, 1], read);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation_even_when_the_budget_ends_too()
    {
        var plex = new PlexFixture();
        using var caller = new CancellationTokenSource();
        await using var list = plex.Budget.EnumerateAsync(PlexCallKind.Job,
            step => AfterAsync(plex.Clock, [TimeSpan.FromDays(1)], step.Token), caller.Token).GetAsyncEnumerator(Ct);

        var call = plex.Budget.RunAsync(PlexCallKind.Connection, NeverAsync, caller.Token);
        var picture = plex.Budget.PictureAsync(async token => [(byte)await NeverAsync(token)], caller.Token);
        var move = list.MoveNextAsync().AsTask();
        await caller.CancelAsync();
        plex.Clock.Advance(TimeSpan.FromMinutes(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => picture);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
    }

    [Fact]
    public async Task A_result_and_a_failure_of_the_call_pass_unchanged()
    {
        var plex = new PlexFixture();
        var failure = new ImportSourceUnavailableException(ImportFailureReason.Unauthorized, "no");

        Assert.Equal(7, await plex.Budget.RunAsync(PlexCallKind.Job, _ => Task.FromResult(7), Ct));
        Assert.Same(failure, await Assert.ThrowsAsync<ImportSourceUnavailableException>(() =>
            plex.Budget.RunAsync(PlexCallKind.Job, _ => Task.FromException<int>(failure), Ct)));
    }

    /// <summary>The step takes <paramref name="before"/> seconds first; its plex.tv part then ends <paramref name="after"/> seconds later.</summary>
    [Theory]
    [InlineData(0, 60)]
    [InlineData(40, 60)]
    [InlineData(50, 50)]
    [InlineData(99, 1)]
    public async Task The_plex_tv_part_ends_after_60_seconds_or_5_before_the_end_of_its_step(int before, int after)
    {
        var plex = new PlexFixture();
        await using var list = plex.Budget.EnumerateAsync(PlexCallKind.Connection, PlexTvEndsAsync, Ct).GetAsyncEnumerator(Ct);

        var move = list.MoveNextAsync().AsTask();
        plex.Clock.Advance(TimeSpan.FromSeconds(before));
        await _plexTvAsked.Task.WaitAsync(Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(after) - Tick);
        Assert.False(move.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.True(await move);
        Assert.Equal(ImportFailureReason.Unreachable, list.Current);
        Assert.False(await list.MoveNextAsync());

        async IAsyncEnumerable<ImportFailureReason?> PlexTvEndsAsync(PlexStep step)
        {
            await Task.Delay(TimeSpan.FromSeconds(before), plex.Clock, step.Token);
            yield return await ReasonAsync(() => step.RunPlexTvAsync(token =>
            {
                var never = NeverAsync(token);
                _plexTvAsked.SetResult();
                return never;
            }));
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public async Task Without_time_left_the_plex_tv_part_does_not_start(int before)
    {
        var plex = new PlexFixture();
        var began = false;
        await using var list = plex.Budget.EnumerateAsync(PlexCallKind.Connection, PlexTvAsync, Ct).GetAsyncEnumerator(Ct);

        var move = list.MoveNextAsync().AsTask();
        plex.Clock.Advance(TimeSpan.FromSeconds(before));

        Assert.True(await move);
        Assert.Equal((ImportFailureReason.Unreachable, false), (list.Current, began));

        async IAsyncEnumerable<ImportFailureReason?> PlexTvAsync(PlexStep step)
        {
            await Task.Delay(TimeSpan.FromSeconds(before), plex.Clock, step.Token);
            yield return await ReasonAsync(() => step.RunPlexTvAsync(_ => Task.FromResult(began = true)));
        }
    }

    [Fact]
    public async Task The_wait_after_a_429_counts_into_the_budget()
    {
        var plex = new PlexFixture(retryDelay: TimeSpan.FromSeconds(8));
        plex.Handler.On("plex.tv/api/v2/user", "", HttpStatusCode.TooManyRequests);

        var call = plex.Budget.RunAsync(PlexCallKind.SignIn,
            token => plex.Client.SendAsync(new PlexCall(HttpMethod.Get, PlexClient.PlexTv, "api/v2/user", PlexFixture.Token), token), Ct);
        await plex.Clock.TimerSetAsync(TimeSpan.FromSeconds(8), Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(8));
        await plex.Clock.TimerSetAsync(TimeSpan.FromSeconds(16), Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(ImportFailureReason.Unreachable, await ReasonAsync(() => call));
        Assert.Equal(2, plex.Handler.Requests.Count);
    }

    [Fact]
    public async Task A_picture_that_runs_out_of_time_is_no_picture()
    {
        var plex = new PlexFixture(new SilentHandler());

        var call = plex.Budget.PictureAsync(token => plex.Client.TryGetBytesAsync(new Uri("https://plex.tv/avatar"), 1024, token), Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(9));

        Assert.Null(await call);
        Assert.Equal([1, 2], await plex.Budget.PictureAsync(_ => Task.FromResult<byte[]?>([1, 2]), Ct));
    }
}
