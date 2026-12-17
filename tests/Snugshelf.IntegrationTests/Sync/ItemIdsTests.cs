using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>
/// Removals (D157 (5), work package criterion 5) on both providers: <c>GET /items/ids</c> lists exactly the visible ids sorted,
/// revalidates with 304 also across an image window, drops removed, purged and newly hidden items; <c>GET /items?ids=</c>
/// returns exactly the visible cards of the given ids and refuses more than 500.
/// </summary>
public sealed class ItemIdsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<Guid> Sorted(params Guid[] ids) => [.. ids.OrderBy(id => id.ToString(), StringComparer.Ordinal)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Id_list_follows_visibility_removal_and_purge(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var movies = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", LibraryTypeNames.Shows, host.Folder("shows"));
        var m = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Kept"), new SeedItem("Removed later"), new SeedItem("Rated 16", AgeRating: 16),
            new SeedItem("Already removed", RemovedAt: SyncRig.Start), new SeedItem("A clip", VideoKinds.Clip));
        var (kept, removedLater, rated, alreadyRemoved, clip) = (m[0], m[1], m[2], m[3], m[4]);
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Show", VideoKinds.Show)))[0];
        var season = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        var episode = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("E1", VideoKinds.Episode, ParentId: season.Id, Index: 1)))[0];
        var anna = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);

        var all = await rig.GetAsync("/items/ids", anna);
        Assert.Equal(Sorted(kept.Id, removedLater.Id, rated.Id, show.Id, season.Id, episode.Id), all.Ids);
        Assert.Equal(Sorted(kept.Id, removedLater.Id, rated.Id), (await rig.GetAsync($"/items/ids?libraryId={movies.Id}&kind=movie", anna)).Ids);
        Assert.Equal([episode.Id], (await rig.GetAsync("/items/ids?kind=episode", anna)).Ids);
        Assert.Equal(all.Ids, (await rig.GetAsync("/items/ids", null)).Ids);
        Assert.DoesNotContain(alreadyRemoved.Id, all.Ids);
        Assert.DoesNotContain(clip.Id, all.Ids);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.GetAsync("/items/ids?kind=film", anna)).Status);

        Assert.Equal(HttpStatusCode.NotModified, (await rig.GetAsync("/items/ids", anna, all.ETag)).Status);
        rig.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.NotModified, (await rig.GetAsync("/items/ids", anna, all.ETag)).Status);

        await using (var db = await host.ContextAsync())
        {
            (await db.Items.SingleAsync(i => i.Id == removedLater.Id, Ct)).RemovedAt = rig.Time.GetUtcNow();
            await db.SaveChangesAsync(Ct);
        }
        var afterRemoval = await rig.GetAsync("/items/ids", anna, all.ETag);
        Assert.Equal(HttpStatusCode.OK, afterRemoval.Status);
        Assert.Equal(Sorted(kept.Id, rated.Id, show.Id, season.Id, episode.Id), afterRemoval.Ids);

        var purge = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{removedLater.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(purge.JobId);
        await using (var db = await host.ContextAsync())
            Assert.False(await db.Items.AnyAsync(i => i.Id == removedLater.Id, Ct));
        Assert.Equal(afterRemoval.Ids, (await rig.GetAsync("/items/ids", anna)).Ids);
        Assert.Equal(HttpStatusCode.NotModified, (await rig.GetAsync("/items/ids", anna, afterRemoval.ETag)).Status);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{anna}/libraries", new { libraryIds = new[] { movies.Id } })).StatusCode);
        Assert.Equal(Sorted(kept.Id, rated.Id), (await rig.GetAsync("/items/ids", anna)).Ids);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{anna}", new { maxAge = 12, unratedPolicy = "show" })).StatusCode);
        Assert.Equal([kept.Id], (await rig.GetAsync("/items/ids", anna)).Ids);
        Assert.Equal(Sorted(kept.Id, rated.Id, show.Id, season.Id, episode.Id), (await rig.GetAsync("/items/ids", null)).Ids);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ids_filter_returns_exactly_the_visible_cards_and_refuses_more_than_500(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var movies = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var hiddenLibrary = await host.CreateLibraryAsync("Hidden", LibraryTypeNames.Movies, host.Folder("hidden"));
        var m = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("One"), new SeedItem("Two"), new SeedItem("Three"), new SeedItem("Gone", RemovedAt: SyncRig.Start));
        var hidden = (await BrowseSeed.AddAsync(host, hiddenLibrary.Id, new SeedItem("Elsewhere")))[0];
        var anna = await BrowseSeed.UserAsync(host, movies.Id);

        var query = string.Concat(new[] { m[0].Id, m[2].Id, m[3].Id, hidden.Id, Guid.CreateVersion7(), m[0].Id }.Select(id => "&ids=" + id));
        var cards = await rig.ItemsAsync(anna, null, query);
        Assert.Equal(HttpStatusCode.OK, cards.Status);
        Assert.Equal(new[] { m[0].Id, m[2].Id }.Order(), cards.Ids.Order());
        Assert.Equal(new[] { m[0].Id, m[2].Id, hidden.Id }.Order(), (await rig.ItemsAsync(null, null, query)).Ids.Order());

        var exactly500 = string.Concat(Enumerable.Range(0, 499).Select(_ => "&ids=" + Guid.CreateVersion7())) + "&ids=" + m[1].Id;
        Assert.Equal([m[1].Id], (await rig.ItemsAsync(anna, null, exactly500)).Ids);
        var tooMany = string.Concat(Enumerable.Range(0, 501).Select(_ => "&ids=" + Guid.CreateVersion7()));
        var refused = await rig.ItemsAsync(anna, null, tooMany);
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), (refused.Status, refused.Code));
    }
}
