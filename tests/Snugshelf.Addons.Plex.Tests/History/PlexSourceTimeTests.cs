using System.Net;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.HistoryKit;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>A slow or silent Plex and plex.tv within the time limits (work package, scope 5).</summary>
public sealed class PlexSourceTimeTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private static readonly ImportAccount Owner = new("1", "Owner", null, ImportAccountAccess.Full);

    private static readonly ImportLibrary Movies = new("1", "Movies", ImportItemKinds.Movie, null);

    private static (PlexFixture Plex, TimedHandler Handler) Timed(PlexFakeServer server, Func<HttpRequestMessage, TimeSpan?> takes)
    {
        var handler = new TimedHandler(server.CreateHandler(), takes);
        var plex = new PlexFixture(handler, RetryDelay, RetryDelay);
        handler.Clock = plex.Clock;
        return (plex, handler);
    }

    private static bool IsPlexTv(HttpRequestMessage request) => request.RequestUri!.Host == PlexFakeServer.PlexTvHost;

    private static bool IsAccounts(HttpRequestMessage request) => request.RequestUri!.AbsolutePath == "/accounts";

    /// <summary>The account list takes <paramref name="list"/> seconds, plex.tv never answers and is given up <paramref name="after"/> seconds later.</summary>
    [Theory]
    [InlineData(0, 60)]
    [InlineData(50, 50)]
    public async Task A_hanging_plex_tv_leaves_the_owner_full_and_the_others_unavailable(int list, int after)
    {
        var scenario = new PlexScenario();
        var (plex, handler) = Timed(scenario.Server, r => IsPlexTv(r) ? null : TimeSpan.FromSeconds(IsAccounts(r) ? list : 0));
        var log = new SourceLog();

        var read = Source(plex, log).GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();
        await handler.Hanging.WaitAsync(Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(after) - Tick);
        Assert.False(read.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.Equal(
            [("1", ImportAccountAccess.Full), ("1001", ImportAccountAccess.Unavailable), ("1002", ImportAccountAccess.Unavailable), ("1003", ImportAccountAccess.Unavailable)],
            (await read).Select(a => (a.Key, a.Access)));
        Assert.Contains("(import.source_unreachable)", Assert.Single(log.Lines).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_identity_call_counts_into_the_plex_tv_part()
    {
        var scenario = new PlexScenario();
        var (plex, handler) = Timed(scenario.Server, r => IsAccounts(r) ? TimeSpan.Zero : null);

        var read = Source(plex).GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();
        await handler.Hanging.WaitAsync(Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal([ImportAccountAccess.Full, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable], (await read).Select(a => a.Access));
    }

    [Fact]
    public async Task After_an_account_list_of_101_seconds_plex_tv_is_not_asked()
    {
        var scenario = new PlexScenario();
        var tries = 0;
        scenario.Server.On(r => r.Path == "accounts" && ++tries == 1 ? new PlexResponse(HttpStatusCode.TooManyRequests, "") : null);
        var (plex, _) = Timed(scenario.Server, _ => TimeSpan.FromSeconds(tries == 0 ? 50 : 51));
        var started = plex.Clock.GetUtcNow();

        var accounts = await Source(plex).GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();

        Assert.Equal([ImportAccountAccess.Full, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable], accounts.Select(a => a.Access));
        Assert.Equal(["accounts", "accounts"], scenario.Server.Requests.Select(r => r.Path));
        Assert.Equal(TimeSpan.FromSeconds(101), plex.Clock.GetUtcNow() - started);
    }

    [Fact]
    public async Task A_plex_tv_that_fails_forgets_the_tokens_read_before()
    {
        var scenario = new PlexScenario();
        var plex = new PlexFixture(scenario.Server.CreateHandler());
        var source = Source(plex);
        await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();
        Assert.Equal(PlexScenario.HomeToken, plex.Connections.AccountTokens(scenario.ContractConnection)!["1001"]);

        scenario.Server.PlexTvDown = true;
        await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();

        Assert.Null(plex.Connections.AccountTokens(scenario.ContractConnection));
    }

    /// <summary>The first state needs ten requests: the libraries, their four lists, the history and the four lists of the account.</summary>
    [Fact]
    public async Task A_first_state_after_10_minutes_is_read()
    {
        var scenario = new PlexScenario();
        string[] libraries = ["1", "2", "3", "6"];
        var expected = await Source(scenario.Server).GetStatesAsync(scenario.ContractConnection, Owner, new ImportStateQuery(libraries), Ct).ToListAsync();
        var (plex, _) = Timed(scenario.Server, _ => TimeSpan.FromMinutes(1));
        var started = plex.Clock.GetUtcNow();
        await using var states = Source(plex).GetStatesAsync(scenario.ContractConnection, Owner, new ImportStateQuery(libraries), Ct).GetAsyncEnumerator(Ct);

        Assert.True(await states.MoveNextAsync());
        Assert.Equal(TimeSpan.FromMinutes(10), plex.Clock.GetUtcNow() - started);
        List<string> read = [states.Current.SourceItemKey];
        while (await states.MoveNextAsync())
            read.Add(states.Current.SourceItemKey);

        Assert.Equal(expected.Select(s => s.SourceItemKey), read);
    }

    [Fact]
    public async Task States_that_need_more_than_14_minutes_to_the_first_one_are_an_outage()
    {
        var scenario = new PlexScenario();
        var (plex, _) = Timed(scenario.Server, _ => TimeSpan.FromSeconds(90));

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(async () =>
            await Source(plex).GetStatesAsync(scenario.ContractConnection, Owner, new ImportStateQuery(["1", "2", "3", "6"]), Ct).ToListAsync());

        Assert.Equal((ImportFailureReason.Unreachable, "Plex did not answer in time."), (error.Reason, error.Message));
    }

    [Theory]
    [InlineData("test")]
    [InlineData("accounts")]
    [InlineData("items")]
    [InlineData("states")]
    [InlineData("sessions")]
    public async Task A_silent_plex_is_an_outage_after_100_seconds(string member)
    {
        var plex = new PlexFixture(new SilentHandler());
        var connection = new ImportConnection(PlexFixture.Server, PlexFixture.Token);
        var source = Source(plex);

        Task call = member switch
        {
            "test" => source.TestAsync(connection, Ct),
            "accounts" => source.GetAccountsAsync(connection, Ct).ToListAsync(),
            "items" => source.GetItemsAsync(connection, Movies, Ct).ToListAsync(),
            "states" => source.GetStatesAsync(connection, Owner, new ImportStateQuery(["1"]), Ct).ToListAsync(),
            _ => source.GetActiveSessionsAsync(connection, Ct),
        };
        plex.Clock.Advance(TimeSpan.FromSeconds(100) - Tick);
        Assert.False(call.IsCompleted);
        plex.Clock.Advance(Tick);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => call);
        Assert.Equal(ImportFailureReason.Unreachable, error.Reason);
        Assert.DoesNotContain(PlexFixture.Token, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_page_that_never_ends_is_an_outage_after_the_first_items_and_leaves_no_map()
    {
        var plex = new PlexFixture();
        var body = new BrokenBody(null);
        plex.Handler.On("plex.example.org/library/sections/1/all", """{"MediaContainer":{"totalSize":2,"Metadata":[{"type":"movie","ratingKey":"7","guid":"plex://movie/7"}]}}""")
            .On("plex.example.org/library/sections/1/all", () => body.Answer());
        var connection = new ImportConnection(PlexFixture.Server, PlexFixture.Token);
        await using var items = Source(plex, pageSize: 1).GetItemsAsync(connection, Movies, Ct).GetAsyncEnumerator(Ct);

        Assert.True(await items.MoveNextAsync());
        Assert.Equal("1:plex://movie/7", items.Current.Key);
        var second = items.MoveNextAsync().AsTask();
        await body.Waiting.WaitAsync(Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(100));

        Assert.Equal(ImportFailureReason.Unreachable, (await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => second)).Reason);
        Assert.Null(plex.Connections.Index(connection, "1"));
    }

    [Fact]
    public async Task A_cancelled_job_stays_a_cancellation_while_plex_tv_hangs()
    {
        var scenario = new PlexScenario();
        var (plex, handler) = Timed(scenario.Server, r => IsPlexTv(r) ? null : TimeSpan.Zero);
        var log = new SourceLog();
        using var caller = new CancellationTokenSource();
        await using var accounts = Source(plex, log).GetAccountsAsync(scenario.ContractConnection, caller.Token).GetAsyncEnumerator(Ct);

        var move = accounts.MoveNextAsync().AsTask();
        await handler.Hanging.WaitAsync(Ct);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
        Assert.Empty(log.Lines);
    }
}
