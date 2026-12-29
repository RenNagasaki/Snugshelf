using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The documents of <c>library/{id}</c> and its sub-pages: content, account states, failures and what answers 404.</summary>
public sealed class LibraryViewTests
{
    private const string ChannelA = LibraryFixture.ChannelA;
    private const string Playlist = "PLmine";

    private static readonly DateTimeOffset Start = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private readonly ViewFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeYouTube YouTube => _fixture.YouTube;

    [Fact]
    public async Task The_library_page_equals_the_built_in_one()
    {
        await LinkAsync();

        Assert.Equal(ExpectedDocuments.Library, ViewFixture.Json(await _fixture.LibraryAsync("de")));
    }

    [Fact]
    public async Task The_channel_page_equals_the_built_in_one()
    {
        await LinkAsync();

        Assert.Equal(ExpectedDocuments.Channel, ViewFixture.Json(await _fixture.ChannelAsync(ChannelA, language: "de")));
    }

    [Fact]
    public async Task The_playlist_page_equals_the_built_in_one()
    {
        await LinkAsync();

        Assert.Equal(ExpectedDocuments.Playlist, ViewFixture.Json(await _fixture.PlaylistAsync(Playlist, "de")));
    }

    [Fact]
    public async Task The_videos_page_goes_on_where_the_library_page_ends()
    {
        await LinkAsync();
        YouTube.Feeds[ChannelA] = [.. Enumerable.Range(1, 31).Select(i => ($"vid{i:D8}", $"Video {i}", Start.AddMinutes(-i)))];
        var url = $"/api/v1/youtube/libraries/{_fixture.Data.Library}/videos";

        var first = ViewFixture.Section(await _fixture.LibraryAsync(), "videos");
        var next = first.Data!.Source!.Next!;
        var cursor = AccountFixture.Query("https://media.example.org" + next)["before"];
        var page = await _fixture.VideosAsync(cursor);
        var second = ViewFixture.Section(page, "videos");

        Assert.Equal((30, "vid00000001", "vid00000030"), (first.Data.Items!.Count, ViewFixture.Entries(first, "videoId").First(), ViewFixture.Entries(first, "videoId").Last()));
        Assert.Equal($"{url}?before={Uri.EscapeDataString(cursor)}&limit=30", next);
        Assert.Equal((next, null), (second.Data!.Source!.Url, second.Data.Source.Next));
        Assert.Equal(["vid00000031"], ViewFixture.Entries(second, "videoId"));
        Assert.Equal(("My videos", $"addon/snugshelf.youtube/library/{_fixture.Data.Library}/videos"), (page!.Title, page.Route));
        Assert.Single(page.Sections);
    }

    [Fact]
    public async Task The_pages_of_a_channel_follow_the_token_of_the_page_before()
    {
        await LinkAsync();
        YouTube.PageSize = 1;
        YouTube.Uploads[ChannelA] = [new("vidAAAAAAA1", "Pasta", Start), new("vidAAAAAAA2", "Bread", Start.AddDays(-1))];
        var url = $"/api/v1/youtube/libraries/{_fixture.Data.Library}/channels/{ChannelA}/videos";

        var first = ViewFixture.Section(await _fixture.ChannelAsync(ChannelA), "uploads");
        var second = ViewFixture.Section(await _fixture.ChannelAsync(ChannelA, "1"), "uploads");

        Assert.Equal((url, $"{url}?page=1"), (first.Data!.Source!.Url, first.Data.Source.Next));
        Assert.Equal(($"{url}?page=1", null), (second.Data!.Source!.Url, second.Data.Source.Next));
        Assert.Equal(["vidAAAAAAA1"], ViewFixture.Entries(first, "videoId"));
        Assert.Equal(["vidAAAAAAA2"], ViewFixture.Entries(second, "videoId"));
    }

    [Fact]
    public async Task A_section_carries_at_most_sixty_entries()
    {
        await _fixture.Data.LinkAsync([.. Enumerable.Range(0, 61).Select(i => $"UC{i:D22}")]);

        var section = ViewFixture.Section(await _fixture.LibraryAsync(), "subscriptions");

        Assert.Equal(60, section.Data!.Items!.Count);
    }

    [Fact]
    public async Task Every_video_card_hands_over_to_the_page_of_its_video()
    {
        await LinkAsync();

        var sections = new[]
        {
            ViewFixture.Section(await _fixture.LibraryAsync(), "videos"),
            ViewFixture.Section(await _fixture.VideosAsync(), "videos"),
            ViewFixture.Section(await _fixture.ChannelAsync(ChannelA), "uploads"),
            ViewFixture.Section(await _fixture.PlaylistAsync(Playlist), "entries"),
        };

        Assert.Equal(Enumerable.Repeat("view.webUrl", 4), sections.Select(s => _fixture.Links.WebPageOf(s.Block.Item!.Children![0].Action)));
    }

    [Fact]
    public async Task Bells_and_watched_states_of_the_caller_are_in_the_entries()
    {
        var link = await LinkAsync();
        await _fixture.Data.Account.Mutes.SetAsync(_fixture.Data.User, link.Id, ChannelA, true, Ct);
        _fixture.Data.States.Put(_fixture.Data.User, "vidAAAAAAA2", Start, 90);

        var page = await _fixture.LibraryAsync();
        var videos = ViewFixture.Section(page, "videos").Data!.Items!;

        Assert.False(ViewFixture.Section(page, "subscriptions").Data!.Items![0]!["bell"]!.GetValue<bool>());
        Assert.Equal([false, true], videos.Select(v => v!["watched"]!.GetValue<bool>()));
        Assert.Equal(90, videos[1]!["positionSeconds"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("en", "Link your YouTube account", "Link your YouTube account to see your subscriptions, new videos and playlists here.", "Link YouTube account")]
    [InlineData("de", "YouTube-Konto verkn\u00fcpfen", "Verkn\u00fcpfe dein YouTube-Konto, dann siehst du hier deine Abos, neue Videos und deine Playlists.",
        "YouTube-Konto verkn\u00fcpfen")]
    public async Task Without_a_link_every_page_offers_to_link(string language, string title, string text, string label)
    {
        _fixture.Data.Account.StoreClient();

        await AssertPromptAsync(language, title, text, label);
    }

    [Theory]
    [InlineData("en", "Link your YouTube account again", "The link to YouTube no longer works. Link your account again.", "Link again")]
    [InlineData("de", "YouTube-Konto erneut verkn\u00fcpfen", "Die Verkn\u00fcpfung mit YouTube gilt nicht mehr. Verkn\u00fcpfe dein Konto erneut.", "Erneut verkn\u00fcpfen")]
    public async Task A_link_that_no_longer_works_makes_every_page_offer_to_link_again(string language, string title, string text, string label)
    {
        var link = await LinkAsync();
        await _fixture.Data.Account.Account.MarkNeedsRelinkAsync(_fixture.Data.User, link.Id, YouTubeErrors.GrantRevoked, Ct);

        await AssertPromptAsync(language, title, text, label);
    }

    [Theory]
    [InlineData("en", "YouTube is not set up yet", "An admin has to add a Google OAuth client under Integrations.")]
    [InlineData("de", "YouTube ist noch nicht eingerichtet", "Ein Admin muss unter Integrationen einen Google-OAuth-Client hinterlegen.")]
    public async Task Without_an_oauth_client_every_page_names_the_admin_and_offers_nothing(string language, string title, string text) =>
        await AssertPromptAsync(language, title, text, null);

    [Fact]
    public async Task An_account_without_content_shows_the_text_of_each_empty_list()
    {
        await _fixture.Data.LinkAsync();
        YouTube.Playlists["PLempty"] = ("Empty", []);
        var library = await _fixture.LibraryAsync();
        await _fixture.Data.Account.LinkAsync();
        YouTube.Subscriptions = [(ChannelA, "Kitchen")];

        Assert.Equal([("subscriptions", "Your YouTube account has no subscriptions."), ("videos", "No new videos."), ("playlists", "You have no playlists on YouTube.")],
            ViewFixture.EmptyTexts(library));
        Assert.Equal([("uploads", "This channel has no videos.")], ViewFixture.EmptyTexts(await _fixture.ChannelAsync(ChannelA)));
        Assert.Equal([("entries", "This playlist has no playable videos.")], ViewFixture.EmptyTexts(await _fixture.PlaylistAsync("PLempty")));
    }

    [Theory]
    [InlineData("en", "This server's daily YouTube quota is used up. It resets at midnight Pacific time.")]
    [InlineData("de", "Das t\u00e4gliche YouTube-Kontingent dieses Servers ist aufgebraucht. Es wird um Mitternacht pazifischer Zeit zur\u00fcckgesetzt.")]
    public async Task An_exhausted_quota_is_the_text_of_every_list(string language, string text)
    {
        await LinkAsync();
        YouTube.QuotaExceeded = true;

        await AssertEmptyAsync(language, text);
    }

    [Fact]
    public async Task A_link_google_refuses_while_the_lists_load_asks_to_link_again()
    {
        await LinkAsync();
        _fixture.Data.Account.ForgetTokens();
        _fixture.Data.Account.Google.TokenAnswer = (System.Net.HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");

        var page = await _fixture.LibraryAsync();

        Assert.Equal(Enumerable.Repeat("The link to YouTube no longer works. Link your account again.", 3), ViewFixture.EmptyTexts(page).Select(e => e.Text));
    }

    [Fact]
    public async Task A_failing_youtube_is_the_text_of_every_list_and_the_next_request_asks_again()
    {
        await LinkAsync();
        YouTube.Failure = System.Net.HttpStatusCode.InternalServerError;

        await AssertEmptyAsync("en", "YouTube is not answering right now. Try again later.");
        YouTube.Failure = null;

        Assert.Equal(ExpectedDocuments.Library, ViewFixture.Json(await _fixture.LibraryAsync("de")));
    }

    [Fact]
    public async Task A_library_the_caller_does_not_see_or_of_another_type_has_no_page()
    {
        await LinkAsync();
        var stranger = Guid.NewGuid();
        var movies = _fixture.Data.Libraries.Movies.Id;

        Assert.Null(await _fixture.LibraryAsync(caller: stranger));
        Assert.Null(await _fixture.VideosAsync(caller: stranger));
        Assert.Null(await _fixture.ChannelAsync(ChannelA, caller: stranger));
        Assert.Null(await _fixture.PlaylistAsync(Playlist, caller: stranger));
        Assert.Null(await _fixture.VideosAsync(library: movies));
        Assert.Null(await _fixture.ChannelAsync(ChannelA, library: movies));
        Assert.Null(await _fixture.PlaylistAsync(Playlist, library: movies));
        Assert.Empty(YouTube.Requests);
    }

    [Fact]
    public async Task A_channel_not_subscribed_and_a_playlist_not_owned_have_no_page()
    {
        await LinkAsync();
        YouTube.Uploads[LibraryFixture.ChannelB] = [new("vidAAAAAAA1", "Pasta", Start)];

        Assert.Null(await _fixture.ChannelAsync(LibraryFixture.ChannelB));
        Assert.Null(await _fixture.PlaylistAsync("PLother"));
    }

    [Fact]
    public async Task An_id_youtube_never_gives_has_no_page_even_without_a_link()
    {
        Assert.Null(await _fixture.ChannelAsync("UCshort"));
        Assert.Null(await _fixture.PlaylistAsync("PL.mine"));
    }

    /// <summary>One channel with two new videos and one upload, one playlist; the times are those of the committed documents.</summary>
    private async Task<YouTubeLink> LinkAsync()
    {
        var link = await _fixture.Data.LinkAsync(ChannelA);
        YouTube.Subscriptions = [(ChannelA, "Kochkanal")];
        YouTube.Feeds[ChannelA] = [("vidAAAAAAA1", "Pasta", Start.AddDays(-1)), ("vidAAAAAAA2", "Brot", Start.AddDays(-2))];
        YouTube.Uploads[ChannelA] = [new("vidAAAAAAA1", "Pasta", Start.AddDays(-1))];
        YouTube.Playlists[Playlist] = ("Sp\u00e4ter", [new("vidAAAAAAA1", "Pasta", Start)]);
        return link;
    }

    private async Task<ViewDocument?[]> PagesAsync(string language) =>
    [
        await _fixture.LibraryAsync(language), await _fixture.VideosAsync(language: language), await _fixture.ChannelAsync(ChannelA, language: language),
        await _fixture.PlaylistAsync(Playlist, language),
    ];

    private async Task AssertPromptAsync(string language, string title, string text, string? label)
    {
        foreach (var page in await PagesAsync(language))
        {
            var section = Assert.Single(page!.Sections);
            var action = (HandoffAction?)section.Block.Action;
            Assert.Equal(("My videos", "link", "emptyState"), (page.Title, section.Id, section.Block.Type));
            Assert.Equal((title, text), (section.Block.Props!["title"].AsString(), section.Block.Props["text"].AsString()));
            Assert.Equal((label, label is null ? null : "https://media.example.org/account/youtube"), (action?.Label, action?.Url.AsString()));
            Assert.Equal(label, section.Block.Props.GetValueOrDefault("actionLabel")?.AsString());
        }
        Assert.Empty(YouTube.Requests);
    }

    private async Task AssertEmptyAsync(string language, string text)
    {
        var pages = await PagesAsync(language);

        Assert.All(pages, p => Assert.Equal("My videos", p!.Title));
        Assert.Equal([("subscriptions", text), ("videos", text), ("playlists", text), ("videos", text), ("uploads", text), ("entries", text)],
            pages.SelectMany(ViewFixture.EmptyTexts));
        Assert.All(pages.SelectMany(p => p!.Sections), s => Assert.Empty(s.Data!.Items!));
    }
}
