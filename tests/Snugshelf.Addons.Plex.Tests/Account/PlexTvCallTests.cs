using System.Net;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.AccountFixture;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>plex.tv users and pictures as the invitation reads them (recorded shapes, anonymized).</summary>
public sealed class PlexTvCallTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ImportAccountProfile?> ProfileAsync(AccountFixture plex, string key) => plex.Profiles.GetAsync(Connection, Account(key), Ct);

    [Fact]
    public async Task A_failed_home_list_still_returns_owner_and_friends()
    {
        var plex = new AccountFixture()
            .Answer("plex.tv", "api/v2/user", """{"id":1,"uuid":"o","title":"Owner"}""")
            .Answer("plex.tv", "api/v2/friends", """[{"id":1002,"uuid":"f","username":"friend"}]""")
            .Answer("plex.tv", "api/home/users", "", HttpStatusCode.InternalServerError);

        Assert.Equal(new ImportAccountProfile("Owner", null), await ProfileAsync(plex, "1"));
        Assert.Equal(new ImportAccountProfile("friend", null), await ProfileAsync(plex, "1002"));
    }

    [Fact]
    public async Task A_picture_larger_than_the_limit_or_not_https_is_not_downloaded()
    {
        var plex = new AccountFixture();
        plex.Server.On(r => r.Path == "big" ? new PlexResponse(HttpStatusCode.OK, new string('x', 2048), "image/png") : null);
        plex.Server.On(r => r.Path == "small" ? new PlexResponse(HttpStatusCode.OK, "png!", "image/png") : null);

        Assert.Null(await plex.Profiles.DownloadPictureAsync(new Uri("https://plex.tv/big"), 1024, Ct));
        Assert.Null(await plex.Profiles.DownloadPictureAsync(new Uri("http://plex.tv/small"), 1024, Ct));
        Assert.Equal("png!"u8.ToArray(), await plex.Profiles.DownloadPictureAsync(new Uri("https://plex.tv/small"), 1024, Ct));
    }

    [Fact]
    public async Task A_picture_that_does_not_come_is_no_picture_after_9_seconds()
    {
        var plex = new AccountFixture(new SilentHandler());

        var picture = plex.Profiles.DownloadPictureAsync(new Uri("https://plex.tv/avatar"), 1024, Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(9));

        Assert.Null(await picture);
    }

    [Fact]
    public async Task A_profile_asks_owner_friends_and_home_in_this_order_with_the_owner_token()
    {
        var plex = new AccountFixture().WithUsers();

        await ProfileAsync(plex, "1002");

        Assert.Equal(["GET plex.tv/api/v2/user", "GET plex.tv/api/v2/friends", "GET plex.tv/api/home/users"], plex.Calls);
        Assert.Equal(["application/json", "application/json", "application/xml"], plex.Server.Requests.Select(r => r.Accept));
        Assert.All(plex.Server.Requests, r => Assert.Equal((OwnerToken, "snugshelf-import"), (r.Token, r.ClientIdentifier)));
    }

    [Fact]
    public async Task A_home_user_has_a_profile_and_a_friend_of_the_same_id_comes_first()
    {
        var plex = new AccountFixture().WithUsers().Answer("plex.tv", "api/home/users", """
            <MediaContainer><User id="1002" title="Second"/><User id="2001" uuid="h" title="" username="kid" thumb="https://plex.tv/users/h/avatar"/></MediaContainer>
            """);

        Assert.Equal("Friend", (await ProfileAsync(plex, "1002"))!.Name);
        Assert.Equal(new ImportAccountProfile("kid", new Uri("https://plex.tv/users/h/avatar")), await ProfileAsync(plex, "2001"));
        Assert.Null(await ProfileAsync(plex, "4711"));
    }

    [Fact]
    public async Task An_unreadable_home_list_means_no_home_users()
    {
        var plex = new AccountFixture().WithUsers().Answer("plex.tv", "api/home/users", "<html><br></html>");

        Assert.Equal("Friend", (await ProfileAsync(plex, "1002"))!.Name);
    }

    [Fact]
    public async Task A_name_loses_control_characters_and_is_cut_and_a_picture_without_https_is_none()
    {
        var name = "A\u0000B\n" + new string('x', 497) + "\U0001F600";
        var plex = new AccountFixture().WithUsers()
            .Answer("plex.tv", "api/v2/friends", $$"""[{"id":7,"title":{{JsonSerializer.Serialize(name)}},"thumb":"http://plex.tv/a"},{"id":8,"title":"\u0001 ","username":"eight"}]""");

        Assert.Equal(new ImportAccountProfile("AB" + new string('x', 497), null), await ProfileAsync(plex, "7"));
        Assert.Equal("eight", (await ProfileAsync(plex, "8"))!.Name);
    }

    [Fact]
    public async Task A_profile_that_does_not_come_is_an_outage_after_14_seconds()
    {
        var plex = new AccountFixture(new SilentHandler());

        var profile = ProfileAsync(plex, "1");
        plex.Clock.Advance(TimeSpan.FromSeconds(14));

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => profile);
        Assert.Equal(ImportFailureReason.Unreachable, error.Reason);
    }
}
