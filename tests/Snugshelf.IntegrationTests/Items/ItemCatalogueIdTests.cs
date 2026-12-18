using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// Item views carry the server-built <c>catalogueId</c> of a movie or show (D166) and the admin-only added-at provider.
/// On both providers.
/// </summary>
public sealed class ItemCatalogueIdTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task IdsAsync(ItemHost host, Guid itemId, params (string Provider, string Value)[] ids)
    {
        await using var db = await host.ContextAsync();
        foreach (var (provider, value) in ids)
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = provider, Value = value });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<JsonElement> ItemJsonAsync(ItemHost host, Guid itemId, Guid? userId = null)
    {
        var response = await host.SendAsync(HttpMethod.Get, $"/items/{itemId}", userId: userId);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private static string? Text(JsonElement view, string property) =>
        view.GetProperty(property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Movies_and_shows_answer_the_catalogue_id_of_their_tmdb_external_id_and_null_without_one(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var films = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix"), new SeedItem("Home video"));
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Game of Thrones", VideoKinds.Show)))[0];
        var season = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        var episode = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Winter Is Coming", VideoKinds.Episode, ParentId: season.Id, Index: 1)))[0];
        await IdsAsync(host, films[0].Id, ("tmdb", "603"), ("imdb", "tt0133093"));
        await IdsAsync(host, films[1].Id, ("imdb", "tt0000001"));
        await IdsAsync(host, show.Id, ("tvdb", "121361"), ("tmdb", "1399"));
        await IdsAsync(host, episode.Id, ("tmdb", "63056"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);

        Assert.Equal("tmdb:603", Text(await ItemJsonAsync(host, films[0].Id), "catalogueId"));
        Assert.Equal("tmdb:603", Text(await ItemJsonAsync(host, films[0].Id, user), "catalogueId"));
        Assert.Equal("tmdb:1399", Text(await ItemJsonAsync(host, show.Id, user), "catalogueId"));
        Assert.Equal(JsonValueKind.Null, (await ItemJsonAsync(host, films[1].Id)).GetProperty("catalogueId").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ItemJsonAsync(host, episode.Id)).GetProperty("catalogueId").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ItemJsonAsync(host, season.Id)).GetProperty("catalogueId").ValueKind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_added_at_provider_is_answered_to_admins_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix"), new SeedItem("Heat"));
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == films[0].Id).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.AddedAtSource, AddedAtSource.Provider).SetProperty(i => i.AddedAtProvider, TransitionalAddedAtProviders.Nfo), Ct);
            await db.Items.Where(i => i.Id == films[1].Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAtSource, AddedAtSource.MTime), Ct);
        }
        var user = await BrowseSeed.UserAsync(host, movies.Id);

        var admin = await ItemJsonAsync(host, films[0].Id);
        Assert.Equal(("provider", "snugshelf.nfo"), (Text(admin, "addedAtSource"), Text(admin, "addedAtProvider")));
        var mtime = await ItemJsonAsync(host, films[1].Id);
        Assert.Equal(("mTime", (string?)null), (Text(mtime, "addedAtSource"), Text(mtime, "addedAtProvider")));
        var viewer = await ItemJsonAsync(host, films[0].Id, user);
        Assert.Equal(((string?)null, (string?)null), (Text(viewer, "addedAtSource"), Text(viewer, "addedAtProvider")));
    }
}
