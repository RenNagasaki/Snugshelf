using System.Net;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The ten library operations as the host calls them: JSON with every member in the order of the public schema, and the problems.</summary>
public sealed class LibraryHandlersTests
{
    private const string ChannelA = LibraryFixture.ChannelA;
    private const string ChannelB = LibraryFixture.ChannelB;
    private const string Video = "vid00000001";

    private static readonly DateTimeOffset Noon = LibraryFixture.Noon;

    private readonly LibraryFixture _fixture = new();

    /// <summary>Every operation with a valid call.</summary>
    public static TheoryData<string, string, string?> Operations => new()
    {
        { YouTubeOperations.GetYouTubeLibrary, "", null },
        { YouTubeOperations.ListYouTubeSubscriptions, "", null },
        { YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelA}", """{"on":false}""" },
        { YouTubeOperations.ListYouTubeChannelUploads, $"channelId={ChannelA}", null },
        { YouTubeOperations.ListYouTubeVideos, "", null },
        { YouTubeOperations.ListYouTubePlaylists, "", null },
        { YouTubeOperations.GetYouTubePlaylist, "playlistId=PLmine", null },
        { YouTubeOperations.GetYouTubeVideo, $"videoId={Video}", null },
        { YouTubeOperations.GetNextYouTubeVideo, $"videoId={Video}?from=feed", null },
        { YouTubeOperations.SetYouTubeVideoState, $"videoId={Video}", """{"watched":true}""" },
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task A_library_the_caller_does_not_see_or_of_another_type_is_not_found(string operation, string route, string? body)
    {
        await _fixture.LinkAsync(ChannelA);

        var hidden = await _fixture.ProblemAsync(operation, route, body, caller: Guid.NewGuid());
        var otherType = await _fixture.ProblemAsync(operation, route, body, library: _fixture.Libraries.Movies.Id);

        Assert.Equal((404, "library.not_found", null), hidden);
        Assert.Equal((404, "library.not_found", null), otherType);
        Assert.Empty(_fixture.YouTube.Requests);
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Without_a_link_everything_but_the_library_itself_is_not_linked(string operation, string route, string? body)
    {
        if (operation == YouTubeOperations.GetYouTubeLibrary)
        {
            Assert.Equal($$"""{"libraryId":"{{_fixture.Library}}","name":"My videos","linkAvailable":false,"state":"none","reason":null,"channelTitle":null}""",
                await _fixture.JsonAsync(operation));
            return;
        }

        Assert.Equal((409, "youtube.not_linked", null), await _fixture.ProblemAsync(operation, route, body));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task With_a_link_that_needs_a_relink_only_the_library_and_the_watched_state_answer(string operation, string route, string? body)
    {
        var link = await _fixture.LinkAsync(ChannelA);
        await _fixture.Account.Account.MarkNeedsRelinkAsync(_fixture.User, link.Id, YouTubeErrors.GrantRevoked, TestContext.Current.CancellationToken);

        if (operation == YouTubeOperations.GetYouTubeLibrary)
        {
            Assert.Equal($$"""{"libraryId":"{{_fixture.Library}}","name":"My videos","linkAvailable":true,"state":"needs-relink","reason":"youtube.grant_revoked","channelTitle":"My channel"}""",
                await _fixture.JsonAsync(operation));
        }
        else if (operation == YouTubeOperations.SetYouTubeVideoState)
        {
            Assert.Equal("""{"videoId":"vid00000001","watched":true,"positionSeconds":null}""", await _fixture.JsonAsync(operation, route, body));
        }
        else
        {
            Assert.Equal((409, "youtube.needs_relink", null), await _fixture.ProblemAsync(operation, route, body));
        }
    }

    [Fact]
    public async Task An_admin_sees_the_library_with_the_own_link()
    {
        var admin = Guid.NewGuid();

        var answer = Assert.IsType<AddonJsonResult>(await _fixture.CallAsync(YouTubeOperations.GetYouTubeLibrary, isAdmin: true, caller: admin));

        Assert.Equal(new YouTubeLibraryView(_fixture.Library, "My videos", false, "none", null, null), answer.Value);
    }

    [Fact]
    public async Task Subscriptions_come_by_title_with_their_bell()
    {
        await _fixture.LinkAsync();
        _fixture.YouTube.Subscriptions = [(ChannelB, "Zebra"), (ChannelA, "anchor")];

        Assert.Equal($$"""{"channelId":"{{ChannelB}}","title":"Zebra","thumbUrl":"https://yt3.ggpht.com/{{ChannelB}}","bell":false}""",
            await _fixture.JsonAsync(YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelB}", """{"on":false}"""));
        Assert.Equal(
            $$"""{"items":[{"channelId":"{{ChannelA}}","title":"anchor","thumbUrl":"https://yt3.ggpht.com/{{ChannelA}}","bell":true},"""
            + $$"""{"channelId":"{{ChannelB}}","title":"Zebra","thumbUrl":"https://yt3.ggpht.com/{{ChannelB}}","bell":false}],"truncated":false}""",
            await _fixture.JsonAsync(YouTubeOperations.ListYouTubeSubscriptions));

        Assert.EndsWith("\"bell\":true}", await _fixture.JsonAsync(YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelB}", """{"on":true}"""), StringComparison.Ordinal);
        Assert.Empty(await _fixture.Account.Mutes.GetAsync(_fixture.User, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_bell_needs_a_body_and_a_subscribed_channel()
    {
        await _fixture.LinkAsync(ChannelA);

        Assert.Equal((400, "youtube.state_invalid", "bell"), await _fixture.ProblemAsync(YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelA}"));
        Assert.Equal((404, "youtube.not_subscribed", null),
            await _fixture.ProblemAsync(YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelB}", """{"on":false}"""));
        Assert.Empty(await _fixture.Account.Mutes.GetAsync(_fixture.User, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_bell_in_a_full_store_is_the_problem_of_the_host()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.Account.Db.IsFull = true;

        Assert.IsType<AddonStoreLimitResult>(await _fixture.CallAsync(YouTubeOperations.SetYouTubeChannelBell, $"channelId={ChannelA}", """{"on":false}"""));
    }

    [Fact]
    public async Task Uploads_come_newest_first_in_pages_with_state_and_bell()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.PageSize = 2;
        _fixture.YouTube.Uploads[ChannelA] = [new(Video, "Old", Noon.AddDays(-3)), new("vid00000002", "New", Noon.AddDays(-1)), new("vid00000003", "Last", Noon.AddDays(-9))];
        _fixture.States.Put(_fixture.User, Video, Noon, 12);

        Assert.Equal(
            $$"""{"channelId":"{{ChannelA}}","title":"Channel 0","thumbUrl":"https://yt3.ggpht.com/{{ChannelA}}","bell":true,"items":["""
            + $$"""{"videoId":"vid00000002","title":"New","channelId":"{{ChannelA}}","channelTitle":"Channel 0","publishedAt":"2026-12-15T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000002/hqdefault.jpg","watched":false,"positionSeconds":null,"position":null,"durationSeconds":null},"""
            + $$"""{"videoId":"vid00000001","title":"Old","channelId":"{{ChannelA}}","channelTitle":"Channel 0","publishedAt":"2026-12-13T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000001/hqdefault.jpg","watched":true,"positionSeconds":12,"position":null,"durationSeconds":null}],"nextPage":"1"}""",
            await _fixture.JsonAsync(YouTubeOperations.ListYouTubeChannelUploads, $"channelId={ChannelA}"));
        var second = (YouTubeChannelUploads)Assert.IsType<AddonJsonResult>(
            await _fixture.CallAsync(YouTubeOperations.ListYouTubeChannelUploads, $"channelId={ChannelA}?page=1")).Value;
        Assert.Equal(("vid00000003", null), (Assert.Single(second.Items).VideoId, second.NextPage));
        Assert.Equal((404, "youtube.not_subscribed", null), await _fixture.ProblemAsync(YouTubeOperations.ListYouTubeChannelUploads, $"channelId={ChannelB}"));
    }

    [Fact]
    public async Task A_channel_without_uploads_has_an_empty_page()
    {
        await _fixture.LinkAsync(ChannelA);

        Assert.Equal($$"""{"channelId":"{{ChannelA}}","title":"Channel 0","thumbUrl":"https://yt3.ggpht.com/{{ChannelA}}","bell":true,"items":[],"nextPage":null}""",
            await _fixture.JsonAsync(YouTubeOperations.ListYouTubeChannelUploads, $"channelId={ChannelA}"));
    }

    [Fact]
    public async Task New_videos_continue_at_the_cursor_of_the_built_in_format()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.Feeds[ChannelA] = [("vid00000003", "Three", Noon), ("vid00000002", "Two", Noon.AddHours(-1)), (Video, "One", Noon.AddHours(-2))];

        Assert.Equal(
            $$"""{"items":[{"videoId":"vid00000003","title":"Three","channelId":"{{ChannelA}}","channelTitle":"Channel 0","publishedAt":"2026-12-16T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000003/hqdefault.jpg","watched":false,"positionSeconds":null,"position":null,"durationSeconds":null},"""
            + $$"""{"videoId":"vid00000002","title":"Two","channelId":"{{ChannelA}}","channelTitle":"Channel 0","publishedAt":"2026-12-16T11:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000002/hqdefault.jpg","watched":false,"positionSeconds":null,"position":null,"durationSeconds":null}]"""
            + ""","nextBefore":"CN9bY7qTOAB2aWQwMDAwMDAwMg","partial":false}""",
            await _fixture.JsonAsync(YouTubeOperations.ListYouTubeVideos, "?limit=2"));
        var rest = (YouTubeFeedPage)Assert.IsType<AddonJsonResult>(
            await _fixture.CallAsync(YouTubeOperations.ListYouTubeVideos, "?limit=2&before=CN9bY7qTOAB2aWQwMDAwMDAwMg")).Value;
        Assert.Equal((Video, null), (Assert.Single(rest.Items).VideoId, rest.NextBefore));
    }

    [Theory]
    [InlineData("?limit=0", "limit")]
    [InlineData("?limit=101", "limit")]
    [InlineData("?before=garbage", null)]
    public async Task A_wrong_limit_or_cursor_is_refused_before_anything_is_read(string query, string? variant)
    {
        var problem = Assert.IsType<AddonProblemResult>(await _fixture.CallAsync(YouTubeOperations.ListYouTubeVideos, query, caller: Guid.NewGuid()));

        Assert.Equal((400, "youtube.cursor_invalid", variant), (problem.StatusCode, problem.Code, problem.Variant));
        Assert.Equal(variant is null ? null : 100, problem.Arguments?["max"]);
    }

    [Fact]
    public async Task Playlists_and_their_playable_entries_are_answered_with_positions()
    {
        await _fixture.LinkAsync();
        _fixture.YouTube.Playlists["PLmine"] = ("Later",
        [
            new(Video, "One", Noon), new("vid00000002", "Private", Noon, "private"), new("vid00000003", "Deleted", null), new("vid00000004", "Two", Noon),
        ]);

        Assert.Equal("""{"items":[{"playlistId":"PLmine","title":"Later","thumbUrl":null,"itemCount":4}],"truncated":false}""",
            await _fixture.JsonAsync(YouTubeOperations.ListYouTubePlaylists));
        Assert.Equal(
            """{"playlistId":"PLmine","title":"Later","items":[{"videoId":"vid00000001","title":"One","channelId":"UCownerownerownerownerow","channelTitle":"Owner","publishedAt":"2026-12-16T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000001/hqdefault.jpg","watched":false,"positionSeconds":null,"position":0,"durationSeconds":null},"""
            + """{"videoId":"vid00000004","title":"Two","channelId":"UCownerownerownerownerow","channelTitle":"Owner","publishedAt":"2026-12-16T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000004/hqdefault.jpg","watched":false,"positionSeconds":null,"position":1,"durationSeconds":null}],"truncated":false}""",
            await _fixture.JsonAsync(YouTubeOperations.GetYouTubePlaylist, "playlistId=PLmine"));
        Assert.Equal((404, "youtube.playlist_not_found", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubePlaylist, "playlistId=PLforeign"));
    }

    [Fact]
    public async Task A_video_needs_a_subscribed_channel_or_an_own_playlist()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.Videos[Video] = ("Mine", ChannelA, "Workshop", Noon);
        _fixture.YouTube.Videos["vid00000009"] = ("Foreign", ChannelB, "Other", Noon);
        _fixture.YouTube.Playlists["PLmine"] = ("Later", [new("vid00000009", "Foreign", Noon), new(Video, "Mine", Noon), new("vid00000009", "Foreign", Noon)]);

        Assert.Equal(
            $$"""{"videoId":"vid00000001","title":"Mine","channelId":"{{ChannelA}}","channelTitle":"Workshop","publishedAt":"2026-12-16T12:00:00+00:00","thumbUrl":"https://i.ytimg.com/vi/vid00000001/hqdefault.jpg","watched":false,"positionSeconds":null,"position":null,"durationSeconds":null}""",
            await _fixture.JsonAsync(YouTubeOperations.GetYouTubeVideo, $"videoId={Video}"));
        Assert.Contains("\"position\":2,", await _fixture.JsonAsync(YouTubeOperations.GetYouTubeVideo, "videoId=vid00000009?from=playlist:PLmine&position=2"), StringComparison.Ordinal);
        Assert.Contains("\"position\":0,", await _fixture.JsonAsync(YouTubeOperations.GetYouTubeVideo, "videoId=vid00000009?from=playlist:PLmine&position=1"), StringComparison.Ordinal);
        Assert.Equal((404, "youtube.video_not_found", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubeVideo, "videoId=vid00000009"));
        Assert.Equal((404, "youtube.video_not_found", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubeVideo, "videoId=vid00000009?from=playlist:PLforeign"));
        Assert.Equal((404, "youtube.video_not_found", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubeVideo, "videoId=vid00000008"));
        Assert.Equal((404, "youtube.video_not_found", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubeVideo, "videoId=short"));
        Assert.Equal((400, "youtube.source_invalid", null), await _fixture.ProblemAsync(YouTubeOperations.GetYouTubeVideo, $"videoId={Video}?from=elsewhere"));
    }

    [Fact]
    public async Task The_next_video_of_the_feed_skips_watched_ones_and_ends_with_204()
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.Feeds[ChannelA] = [("vid00000003", "Three", Noon), ("vid00000002", "Two", Noon.AddHours(-1)), (Video, "One", Noon.AddHours(-2))];
        _fixture.States.Put(_fixture.User, "vid00000002", Noon);

        Assert.StartsWith("""{"videoId":"vid00000001","title":"One",""", await _fixture.JsonAsync(YouTubeOperations.GetNextYouTubeVideo, "videoId=vid00000003?from=feed"),
            StringComparison.Ordinal);
        Assert.Equal(204, await NextStatusAsync($"videoId={Video}?from=feed"));
        Assert.Equal(204, await NextStatusAsync("videoId=vid00000009?from=feed"));
    }

    [Fact]
    public async Task The_next_video_of_a_playlist_follows_the_position()
    {
        await _fixture.LinkAsync();
        _fixture.YouTube.Playlists["PLmine"] = ("Later", [new(Video, "One", Noon), new("vid00000002", "Two", Noon), new(Video, "One", Noon)]);
        _fixture.States.Put(_fixture.User, "vid00000002", Noon, 7);

        var next = await _fixture.JsonAsync(YouTubeOperations.GetNextYouTubeVideo, $"videoId={Video}?from=playlist:PLmine&position=0");

        Assert.EndsWith("\"watched\":true,\"positionSeconds\":7,\"position\":1,\"durationSeconds\":null}", next, StringComparison.Ordinal);
        Assert.Equal(204, await NextStatusAsync($"videoId={Video}?from=playlist:PLmine&position=2"));
    }

    [Theory]
    [InlineData("", 400, "youtube.source_invalid")]
    [InlineData("?from=elsewhere", 400, "youtube.source_invalid")]
    [InlineData("?from=channel:" + ChannelB, 404, "youtube.source_not_found")]
    [InlineData("?from=playlist:PLforeign", 404, "youtube.source_not_found")]
    public async Task The_next_video_needs_a_source_of_the_caller(string query, int status, string code)
    {
        await _fixture.LinkAsync(ChannelA);

        Assert.Equal((status, code, null), await _fixture.ProblemAsync(YouTubeOperations.GetNextYouTubeVideo, $"videoId={Video}{query}"));
    }

    [Fact]
    public async Task A_state_changes_only_the_fields_sent_and_asks_nobody()
    {
        await _fixture.LinkAsync();

        Assert.Equal("""{"videoId":"vid00000001","watched":true,"positionSeconds":42}""", await StateAsync("""{"watched":true,"positionSeconds":42}"""));
        _fixture.Account.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("""{"videoId":"vid00000001","watched":true,"positionSeconds":604800}""", await StateAsync("""{"positionSeconds":604800}"""));
        Assert.Equal((Noon, Noon.AddMinutes(5)), _fixture.States.Of(_fixture.User).Select(s => (s.WatchedAt!.Value, s.UpdatedAt)).Single());
        Assert.Equal("""{"videoId":"vid00000001","watched":false,"positionSeconds":604800}""", await StateAsync("""{"watched":false}"""));
        Assert.Empty(_fixture.YouTube.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"positionSeconds":-1}""")]
    [InlineData("""{"watched":true,"positionSeconds":604801}""")]
    public async Task An_invalid_state_is_refused(string? body)
    {
        await _fixture.LinkAsync();

        var problem = Assert.IsType<AddonProblemResult>(await _fixture.CallAsync(YouTubeOperations.SetYouTubeVideoState, $"videoId={Video}", body));

        Assert.Equal((400, "youtube.state_invalid", "position", (object?)604800), (problem.StatusCode, problem.Code, problem.Variant, problem.Arguments!["max"]));
        Assert.Empty(_fixture.States.Of(_fixture.User));
    }

    [Fact]
    public async Task A_state_of_something_that_is_no_video_id_is_refused()
    {
        await _fixture.LinkAsync();

        Assert.Equal((404, "youtube.video_not_found", null),
            await _fixture.ProblemAsync(YouTubeOperations.SetYouTubeVideoState, "videoId=short", """{"watched":true}"""));
    }

    [Theory]
    [InlineData(YouTubeOperations.ListYouTubeSubscriptions, "")]
    [InlineData(YouTubeOperations.SetYouTubeChannelBell, "channelId=" + ChannelA)]
    [InlineData(YouTubeOperations.ListYouTubeChannelUploads, "channelId=" + ChannelA)]
    [InlineData(YouTubeOperations.ListYouTubeVideos, "")]
    [InlineData(YouTubeOperations.ListYouTubePlaylists, "")]
    [InlineData(YouTubeOperations.GetYouTubePlaylist, "playlistId=PLmine")]
    [InlineData(YouTubeOperations.GetYouTubeVideo, "videoId=" + Video)]
    [InlineData(YouTubeOperations.GetNextYouTubeVideo, "videoId=" + Video + "?from=feed")]
    public async Task A_youtube_without_answer_is_502_and_a_used_up_quota_409(string operation, string route)
    {
        await _fixture.LinkAsync(ChannelA);
        _fixture.YouTube.Failure = HttpStatusCode.InternalServerError;

        Assert.Equal((502, "youtube.unreachable", null), await _fixture.ProblemAsync(operation, route, """{"on":true}"""));

        _fixture.YouTube.Failure = null;
        _fixture.YouTube.QuotaExceeded = true;
        Assert.Equal((409, "youtube.quota_exceeded", null), await _fixture.ProblemAsync(operation, route, """{"on":true}"""));
    }

    private Task<string> StateAsync(string body) => _fixture.JsonAsync(YouTubeOperations.SetYouTubeVideoState, $"videoId={Video}", body);

    private async Task<int> NextStatusAsync(string route) =>
        Assert.IsType<AddonStatusResult>(await _fixture.CallAsync(YouTubeOperations.GetNextYouTubeVideo, route)).StatusCode;
}
