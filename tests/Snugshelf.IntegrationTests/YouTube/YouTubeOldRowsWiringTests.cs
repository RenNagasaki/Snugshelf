using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The rows of the image before the addon through the real operations: they stay while the addon holds the copied link and
/// go with an unlink or a relink. Both providers.
/// </summary>
public sealed class YouTubeOldRowsWiringTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Links, int Mutes, int Seen)> OldRowsAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return (await db.YouTubeAccountLinks.CountAsync(l => l.UserId == user, Ct), await db.YouTubeChannelMutes.CountAsync(m => m.UserId == user, Ct),
            await db.YouTubeSeenVideos.CountAsync(v => v.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unlink_and_a_relink_clear_the_old_rows_of_that_user_only(DatabaseKind kind)
    {
        await using var scene = await LinkedSceneAsync(kind, postgres, new FakeYouTube());
        var host = scene.Host;
        var (unlinks, relinks) = (await UserAsync(host), await UserAsync(host));
        await LinkAsync(host, unlinks);
        await LinkAsync(host, relinks);
        foreach (var user in new[] { scene.User, unlinks, relinks })
            await YouTubeBackend.SeedOldRowsAsync(host, user);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: unlinks)).StatusCode);
        Assert.Equal(((0, 0, 0), (1, 1, 1), (1, 1, 1)), (await OldRowsAsync(host, unlinks), await OldRowsAsync(host, relinks), await OldRowsAsync(host, scene.User)));

        Assert.Equal("/account/youtube", await LinkAsync(host, relinks));
        Assert.Equal(((0, 0, 0), (1, 1, 1)), (await OldRowsAsync(host, relinks), await OldRowsAsync(host, scene.User)));
    }
}
