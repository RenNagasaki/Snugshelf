using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// The <c>kind</c> query value of the item operations (D165): a registered kind by its API name, case-insensitive as before
/// the registry; anything else answers 400 <c>item.field_invalid</c>. Both providers.
/// </summary>
public sealed class KindQueryTests(PostgresFixture postgres)
{
    private sealed record Seeded(Guid Alpha, Guid Beta, Guid Show, Guid Season);

    private static async Task<Seeded> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var beta = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Beta");
        var alpha = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Alpha");
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Gamma");
        var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        return new Seeded(alpha.Id, beta.Id, show.Id, season.Id);
    }

    private static async Task<Guid[]> ListedAsync(ItemHost host, string query) =>
        [.. (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items" + query))).Items.Select(i => i.Id)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_registered_kind_filters_whatever_its_case(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seeded = await SeedAsync(host);

        Guid[] movies = [seeded.Alpha, seeded.Beta];
        Assert.Equal(movies, await ListedAsync(host, "?kind=movie"));
        Assert.Equal(movies, await ListedAsync(host, "?kind=Movie"));
        Assert.Equal(movies, await ListedAsync(host, "?kind=MOVIE"));
        Assert.Equal([seeded.Season], await ListedAsync(host, "?kind=Season"));
        Assert.Equal([seeded.Alpha, seeded.Beta, seeded.Show, seeded.Season], await ListedAsync(host, "?kind="));

        var ids = await host.ReadAsync<ItemIdList>(await host.SendAsync(HttpMethod.Get, "/items/ids?kind=Show"));
        Assert.Equal([seeded.Show], ids.Ids);
        var facets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, "/items/facets?kind=Movie"));
        Assert.Equal(2, facets.Total);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_kind_outside_the_registry_is_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await SeedAsync(host);

        foreach (var url in new[] { "/items?kind=nope", "/items?kind=0", "/items?kind=movies", "/items/ids?kind=nope", "/items/facets?kind=nope" })
        {
            var response = await host.SendAsync(HttpMethod.Get, url);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, url);
            Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(response));
        }
    }
}
