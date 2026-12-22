using System.Net;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import.Plex;
using static Snugshelf.Import.Tests.Plex.PlexTestKit;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>plex.tv users and pictures as the invitation reads them (recorded shapes, anonymized).</summary>
public sealed class PlexTvCallTests
{
    [Fact]
    public async Task A_failed_home_list_still_returns_owner_and_friends()
    {
        var server = new PlexFakeServer();
        server.On(r => r.Path == "api/v2/user" ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"o","title":"Owner"}""") : null);
        server.On(r => r.Path == "api/v2/friends" ? new PlexResponse(HttpStatusCode.OK, """[{"id":1002,"uuid":"f","username":"friend"}]""") : null);
        server.On(r => r.Path == "api/home/users" ? new PlexResponse(HttpStatusCode.InternalServerError, "") : null);
        var profiles = new PlexAccountProfiles(new FakeHttpClientFactory(server.CreateHandler()), new PlexGuidCache(new ManualClock()));
        var connection = new ImportConnection(PlexFakeServer.Url, "t");

        var owner = await profiles.GetAsync(connection, new ImportAccount("1", "x", null, ImportAccountAccess.Full), Ct);
        var friend = await profiles.GetAsync(connection, new ImportAccount("1002", "x", null, ImportAccountAccess.Full), Ct);

        Assert.Equal("Owner", owner!.Name);
        Assert.Equal("friend", friend!.Name);
        Assert.Null(friend.Picture);
    }

    [Fact]
    public async Task A_picture_larger_than_the_limit_or_not_https_is_not_downloaded()
    {
        var server = new PlexFakeServer();
        server.On(r => r.Path == "big" ? new PlexResponse(HttpStatusCode.OK, new string('x', 2048), "image/png") : null);
        server.On(r => r.Path == "small" ? new PlexResponse(HttpStatusCode.OK, "png!", "image/png") : null);
        var profiles = new PlexAccountProfiles(new FakeHttpClientFactory(server.CreateHandler()), new PlexGuidCache(new ManualClock()));

        Assert.Null(await profiles.DownloadPictureAsync(new Uri("https://plex.tv/big"), 1024, Ct));
        Assert.Null(await profiles.DownloadPictureAsync(new Uri("http://plex.tv/small"), 1024, Ct));
        Assert.Equal("png!"u8.ToArray(), await profiles.DownloadPictureAsync(new Uri("https://plex.tv/small"), 1024, Ct));
    }
}
