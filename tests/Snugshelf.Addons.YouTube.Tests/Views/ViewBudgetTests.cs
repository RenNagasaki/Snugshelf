using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>A YouTube that does not answer: the page is there after 4 seconds, and nobody else notices that it stopped waiting.</summary>
public sealed class ViewBudgetTests
{
    private const string ChannelA = LibraryFixture.ChannelA;
    private const string Unreachable = "YouTube is not answering right now. Try again later.";

    /// <summary>Ends a test that waits for a request nobody sends.</summary>
    private const int HangsAfterMs = 10_000;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private readonly ViewFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeYouTube YouTube => _fixture.YouTube;

    [Fact(Timeout = HangsAfterMs)]
    public async Task All_lists_share_four_seconds_and_the_next_request_has_the_answers()
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        var (asked, release) = HoldAll("subscriptions", "playlists");

        var building = _fixture.LibraryAsync();
        // Both on their way before anything is answered: the lists do not wait for each other.
        await asked.WaitAsync(stop);
        Advance(Budget - Tick);
        Assert.False(building.IsCompleted);
        Advance(Tick);
        var late = await building.WaitAsync(stop);
        release();
        var next = await _fixture.LibraryAsync();

        Assert.Equal([("subscriptions", Unreachable), ("videos", Unreachable), ("playlists", Unreachable)], ViewFixture.EmptyTexts(late));
        Assert.Equal(("Channel 0", "vidAAAAAAA1", "Later"), Content(next));
        Assert.Equal([$"feed {ChannelA}", "playlists", "subscriptions"], YouTube.Requests.Order(StringComparer.Ordinal));
    }

    [Fact(Timeout = HangsAfterMs)]
    public async Task A_slow_list_leaves_the_others_their_content()
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        await FeedAsync();
        var (arrived, release) = YouTube.Hold("playlists");
        var read = _fixture.Data.States.Reads.Count;

        var building = _fixture.LibraryAsync();
        await arrived.WaitAsync(stop);
        while (_fixture.Data.States.Reads.Count == read)
        {
            stop.ThrowIfCancellationRequested();
            await Task.Yield();
        }
        Advance(Budget);
        var page = await building.WaitAsync(stop);
        release();

        Assert.Equal(("Channel 0", "vidAAAAAAA1", ""), Content(page));
        Assert.Equal([("subscriptions", "Your YouTube account has no subscriptions."), ("videos", "No new videos."), ("playlists", Unreachable)],
            ViewFixture.EmptyTexts(page));
    }

    [Theory(Timeout = HangsAfterMs)]
    [InlineData("videos", "de")]
    [InlineData("uploads", "en")]
    [InlineData("entries", "en")]
    public async Task A_page_with_one_list_ends_with_the_budget_too(string section, string language)
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        var (arrived, release) = YouTube.Hold(section == "entries" ? "playlists" : "subscriptions");

        var building = section switch
        {
            "videos" => _fixture.VideosAsync(language: language),
            "uploads" => _fixture.ChannelAsync(ChannelA, language: language),
            _ => _fixture.PlaylistAsync("PLmine", language),
        };
        await arrived.WaitAsync(stop);
        Advance(Budget);
        var page = await building.WaitAsync(stop);
        release();

        Assert.Equal("My videos", page!.Title);
        Assert.Equal([(section, language == "de" ? "YouTube antwortet gerade nicht. Versuch es sp\u00e4ter noch einmal." : Unreachable)], ViewFixture.EmptyTexts(page));
    }

    [Fact(Timeout = HangsAfterMs)]
    public async Task The_end_of_the_budget_leaves_another_caller_of_the_same_load_its_answer()
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        var (arrived, release) = YouTube.Hold("playlists");

        var building = _fixture.LibraryAsync();
        await arrived.WaitAsync(stop);
        var other = _fixture.Data.Service.PlaylistsAsync(_fixture.Data.Viewer, _fixture.Data.Library, stop);
        Advance(Budget);
        await building.WaitAsync(stop);
        Assert.False(other.IsCompleted);
        release();

        Assert.Equal(["Later"], (await other.WaitAsync(stop)).Value!.Items.Select(p => p.Title));
        Assert.Single(YouTube.Requests, "playlists");
    }

    [Fact(Timeout = HangsAfterMs)]
    public async Task The_end_of_the_budget_does_not_end_a_token_refresh()
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        var account = _fixture.Data.Account;
        account.ForgetTokens();
        account.Google.Requests.Clear();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        account.Google.Before = _ =>
        {
            arrived.TrySetResult();
            return released.Task;
        };

        var building = _fixture.LibraryAsync();
        await arrived.Task.WaitAsync(stop);
        var other = account.Account.AccessAsync(_fixture.Data.User, stop);
        Advance(Budget);
        var page = await building.WaitAsync(stop);
        released.SetResult();

        Assert.Equal(Enumerable.Repeat(Unreachable, 3), ViewFixture.EmptyTexts(page).Select(e => e.Text));
        Assert.True((await other.WaitAsync(stop)).IsOk);
        Assert.Equal(["refresh"], account.Google.Requests);
    }

    [Fact(Timeout = HangsAfterMs)]
    public async Task A_caller_that_gives_up_gets_no_document()
    {
        var stop = TestContext.Current.CancellationToken;
        await LinkAsync();
        var (asked, release) = HoldAll("subscriptions", "playlists");
        using var caller = new CancellationTokenSource();

        var building = _fixture.LibraryAsync(token: caller.Token);
        await asked.WaitAsync(stop);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => building.WaitAsync(stop));
        release();
    }

    private async Task LinkAsync()
    {
        await _fixture.Data.LinkAsync(ChannelA);
        YouTube.Feeds[ChannelA] = [("vidAAAAAAA1", "Pasta", LibraryFixture.Noon)];
        YouTube.Playlists["PLmine"] = ("Later", [new("vidAAAAAAA1", "Pasta", LibraryFixture.Noon)]);
    }

    private async Task FeedAsync() =>
        Assert.True((await _fixture.Data.Service.FeedAsync(_fixture.Data.Viewer, _fixture.Data.Library, null, YouTubeLibraryService.DefaultLimit, Ct)).IsOk);

    private void Advance(TimeSpan time) => _fixture.Data.Account.Time.Advance(time);

    /// <summary>Keeps every request waiting; <c>Asked</c> ends once each of <paramref name="names"/> has arrived.</summary>
    private (Task Asked, Action Release) HoldAll(params string[] names)
    {
        var arrived = names.ToDictionary(n => n, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        YouTube.Before = request =>
        {
            if (arrived.TryGetValue(request, out var source))
                source.TrySetResult();
            return released.Task;
        };
        return (Task.WhenAll(arrived.Values.Select(a => a.Task)), released.SetResult);
    }

    private static (string Channels, string Videos, string Playlists) Content(ViewDocument? page)
    {
        return (Joined("subscriptions", "title"), Joined("videos", "videoId"), Joined("playlists", "title"));

        string Joined(string section, string member) => string.Join(", ", ViewFixture.Entries(ViewFixture.Section(page, section), member));
    }
}
