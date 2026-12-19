using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Clips stay out of browse (plan <c>m6-clips</c> T3): item list and facets with every filter, unmatched, search and
/// the home hubs; the clip itself stays readable and is its own play target. Both providers.
/// </summary>
public sealed class ClipBrowseTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(LibraryView Clips, LibraryView Movies, Item Clip, Item Movie);

    private static async Task<Setup> SeedAsync(ItemHost host)
    {
        var clips = await host.CreateLibraryAsync("A Filler", LibraryTypeNames.Clips, host.Folder("filler"), new { defaultAgeRating = 0 });
        var movies = await host.CreateLibraryAsync("B Movies", ItemHost.Movies, host.Folder("movies"));
        var clipFile = Path.Combine(clips.Folders[0].Path, "Shared Title.mkv");
        var movieFile = Path.Combine(movies.Folders[0].Path, "Shared Title.mkv");
        await File.WriteAllTextAsync(clipFile, "", Ct);
        await File.WriteAllTextAsync(movieFile, "", Ct);
        var clip = await host.AddItemAsync(clips.Id, VideoKinds.Clip, "Shared Title", file: clipFile, folderId: clips.Folders[0].Id);
        var movie = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Shared Title", file: movieFile, folderId: movies.Folders[0].Id);
        return new Setup(clips, movies, clip, movie);
    }

    private static async Task<List<Guid>> ListAsync(ItemHost host, string query) =>
        [.. (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items" + query))).Items.Select(i => i.Id)];

    private static async Task<int> FacetTotalAsync(ItemHost host, string query) =>
        (await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, "/items/facets" + query))).Total;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_list_facets_unmatched_and_search_leave_clips_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (clips, movies, clip, movie) = await SeedAsync(host);

        Assert.Equal([movie.Id], await ListAsync(host, ""));
        Assert.Empty(await ListAsync(host, $"?libraryId={clips.Id}"));
        Assert.Empty(await ListAsync(host, "?kind=clip"));
        Assert.Empty(await ListAsync(host, $"?libraryId={clips.Id}&kind=clip&includeRemoved=true"));
        Assert.Equal([movie.Id], await ListAsync(host, $"?libraryId={movies.Id}"));

        Assert.Equal(1, await FacetTotalAsync(host, ""));
        Assert.Equal(0, await FacetTotalAsync(host, $"?libraryId={clips.Id}"));
        Assert.Equal(0, await FacetTotalAsync(host, "?kind=clip"));

        Assert.Empty((await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{clips.Id}/unmatched"))).Items);
        Assert.Equal([movie.Id], (await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{movies.Id}/unmatched"))).Items.Select(i => i.Id));

        var search = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=shared"));
        Assert.Equal([movie.Id], search.Items.Concat(search.Episodes).Select(i => i.Id));

        // The clip itself stays readable and plays as itself.
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{clip.Id}"));
        Assert.Equal((clip.Id, VideoKinds.Clip, clips.Id), (view.Id, view.Kind, view.LibraryId));
        var target = await host.ReadAsync<PlayTargetView>(await host.SendAsync(HttpMethod.Get, $"/items/{clip.Id}/play-target"));
        Assert.Equal(clip.Id, target.ItemId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Home_hubs_leave_clips_libraries_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (clips, movies, clip, movie) = await SeedAsync(host);
        var watchlisted = await host.SendAsync(HttpMethod.Put, $"/items/{movie.Id}/state", new { watchlist = true });
        Assert.Equal(HttpStatusCode.OK, watchlisted.StatusCode);

        var home = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home"));
        var recent = home.Hubs.Where(h => h.Key == RecentlyAddedHub.Key).ToList();
        Assert.Equal([movies.Id], recent.Select(h => h.LibraryId!.Value));
        Assert.Equal([movie.Id], Assert.Single(home.Hubs, h => h.Key == FeaturedHub.Key).Items.Select(i => i.Id));
        Assert.Equal([movie.Id], Assert.Single(home.Hubs, h => h.Key == WatchlistHub.Key).Items.Select(i => i.Id));
        Assert.DoesNotContain(home.Hubs.SelectMany(h => h.Items), i => i.Id == clip.Id);

        // A clips library stored as the only featured library leaves the hub empty, it never falls back to all libraries.
        var saved = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", featuredLibraryIds = new[] { clips.Id } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        home = await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home"));
        Assert.DoesNotContain(home.Hubs, h => h.Key == FeaturedHub.Key);
        Assert.Equal([movies.Id], home.Hubs.Where(h => h.Key == RecentlyAddedHub.Key).Select(h => h.LibraryId!.Value));
    }
}
