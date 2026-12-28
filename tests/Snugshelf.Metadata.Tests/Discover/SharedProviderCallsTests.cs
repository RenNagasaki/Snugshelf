using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Tests.Discover;

/// <summary>
/// Shared provider calls of the title details (contract 1.7.0): one call per cache key, an answer nobody waits for is
/// still cached, at most eight such calls run on, and all end with the host.
/// </summary>
public sealed class SharedProviderCallsTests : IDisposable
{
    private readonly StoppableLifetime _lifetime = new();
    private readonly HeldProvider _provider = new();
    private readonly TitleDetailsCache _cache;

    public SharedProviderCallsTests() => _cache = new TitleDetailsCache(TimeProvider.System, new SharedProviderCalls(_lifetime));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _lifetime.Dispose();

    private Task<CatalogueTitleDetails?> AskAsync(string key, CancellationToken cancellationToken) =>
        _cache.GetAsync("bookdb", _provider, new CatalogueDetailsQuery { Key = key, ContentKind = "movie", Language = "en-US", RatingCountry = "US" }, cancellationToken);

    /// <summary>Asks for <paramref name="key"/> and gives up once the provider has the call.</summary>
    private async Task<HeldCall> AbandonAsync(string key)
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asked = AskAsync(key, caller.Token);
        var call = await _provider.NextAsync(Ct);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        return call;
    }

    [Fact]
    public async Task Callers_of_one_title_share_one_call_and_each_gets_its_answer()
    {
        var first = AskAsync("1", Ct);
        var call = await _provider.NextAsync(Ct);
        var second = AskAsync("1", Ct);

        call.Answer("One");

        Assert.Equal(("One", "One"), ((await first)?.Title.Title, (await second)?.Title.Title));
        Assert.Equal(["1"], _provider.Asked);
    }

    [Fact]
    public async Task A_caller_that_gives_up_leaves_the_others_their_answer()
    {
        var staying = AskAsync("1", Ct);
        var call = await _provider.NextAsync(Ct);
        using var caller = new CancellationTokenSource();
        var leaving = AskAsync("1", caller.Token);

        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);

        Assert.False(call.Token.IsCancellationRequested);
        call.Answer("One");
        Assert.Equal("One", (await staying)?.Title.Title);
    }

    [Fact]
    public async Task An_abandoned_call_runs_on_and_answers_the_next_caller_without_a_second_call()
    {
        var call = await AbandonAsync("1");
        Assert.False(call.Token.IsCancellationRequested);

        var next = AskAsync("1", Ct);
        call.Answer("One");

        Assert.Equal("One", (await next)?.Title.Title);
        Assert.Equal("One", (await AskAsync("1", Ct))?.Title.Title);
        Assert.Equal(["1"], _provider.Asked);
    }

    [Fact]
    public async Task The_ninth_abandoned_call_is_cancelled_and_its_title_is_asked_again()
    {
        var running = new List<HeldCall>();
        for (var i = 1; i <= 8; i++)
            running.Add(await AbandonAsync($"{i}"));

        var ninth = await AbandonAsync("9");

        Assert.True(ninth.Token.IsCancellationRequested);
        Assert.All(running, c => Assert.False(c.Token.IsCancellationRequested));
        var again = AskAsync("9", Ct);
        (await _provider.NextAsync(Ct)).Answer("Nine");
        Assert.Equal("Nine", (await again)?.Title.Title);
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8", "9", "9"], _provider.Asked);
    }

    [Fact]
    public async Task An_answered_or_rejoined_call_frees_its_place()
    {
        var running = new List<HeldCall>();
        for (var i = 1; i <= 8; i++)
            running.Add(await AbandonAsync($"{i}"));

        var first = AskAsync("1", Ct);
        running[0].Answer("One");
        Assert.Equal("One", (await first)?.Title.Title);
        Assert.False((await AbandonAsync("9")).Token.IsCancellationRequested);
        Assert.True((await AbandonAsync("10")).Token.IsCancellationRequested);

        var second = AskAsync("2", Ct);
        Assert.False((await AbandonAsync("11")).Token.IsCancellationRequested);

        running[1].Answer("Two");
        Assert.Equal("Two", (await second)?.Title.Title);
    }

    [Fact]
    public async Task A_stopping_host_ends_waited_and_abandoned_calls()
    {
        var abandoned = await AbandonAsync("1");
        var waiting = AskAsync("2", Ct);
        var waited = await _provider.NextAsync(Ct);

        _lifetime.StopApplication();

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => waiting);
        Assert.True(abandoned.Token.IsCancellationRequested);
        Assert.True(waited.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_failed_call_fails_its_callers_and_is_not_cached()
    {
        var first = AskAsync("1", Ct);
        (await _provider.NextAsync(Ct)).Fail(new ProviderUnavailableException("down"));
        Assert.Equal("down", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => first)).Message);

        var second = AskAsync("1", Ct);
        (await _provider.NextAsync(Ct)).Answer("One");

        Assert.Equal("One", (await second)?.Title.Title);
    }

    [Fact]
    public async Task The_call_does_not_see_the_context_of_the_request_that_started_it()
    {
        HeldProvider.RequestUser.Value = "alice";

        var asked = AskAsync("1", Ct);
        var call = await _provider.NextAsync(Ct);
        call.Answer("One");
        await asked;

        Assert.Null(call.SeenUser);
    }

    private sealed class StoppableLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }

    /// <summary>One call that waits for the test; it ends with its token like an HTTP request.</summary>
    private sealed class HeldCall(string key, CancellationToken token)
    {
        private readonly TaskCompletionSource<CatalogueTitleDetails?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken Token { get; } = token;

        public string? SeenUser { get; } = HeldProvider.RequestUser.Value;

        public Task<CatalogueTitleDetails?> Result => _answer.Task.WaitAsync(Token);

        public void Answer(string title) => _answer.SetResult(new CatalogueTitleDetails { Title = new CatalogueTitle(key, "movie", title) });

        public void Fail(Exception exception) => _answer.SetException(exception);
    }

    private sealed class HeldProvider : ICatalogueProvider
    {
        public static readonly AsyncLocal<string?> RequestUser = new();

        private readonly Channel<HeldCall> _calls = Channel.CreateUnbounded<HeldCall>();
        private readonly List<string> _asked = [];

        public IReadOnlyList<string> Asked
        {
            get
            {
                lock (_asked)
                    return [.. _asked];
            }
        }

        public IReadOnlyList<CatalogueList> Lists => [];

        public ValueTask<HeldCall> NextAsync(CancellationToken cancellationToken) => _calls.Reader.ReadAsync(cancellationToken);

        public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken)
        {
            lock (_asked)
                _asked.Add(query.Key);
            var call = new HeldCall(query.Key, cancellationToken);
            _calls.Writer.TryWrite(call);
            return call.Result;
        }

        public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
