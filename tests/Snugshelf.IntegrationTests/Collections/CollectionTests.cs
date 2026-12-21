using Snugshelf.Core.Catalogue;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Housekeeping;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Collections;

/// <summary>
/// Manual and smart collections (D155 (k)) through the API on both providers: visibility of personal ones, rights,
/// library boundaries, TMDB/NFO read-only, smart filters, and that refresh and housekeeping leave them alone.
/// </summary>
public sealed class CollectionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<CollectionView> CreateAsync(ItemHost host, Guid userId, object body)
    {
        var response = await host.SendAsync(HttpMethod.Post, "/collections", body, userId == host.AdminId ? null : userId);
        return await host.ReadAsync<CollectionView>(response, HttpStatusCode.Created);
    }

    private static async Task<List<string>> TitlesAsync(ItemHost host, Guid collectionId, Guid userId) =>
        [.. (await host.ReadAsync<CollectionPage>(await host.SendAsync(HttpMethod.Get, $"/collections/{collectionId}", userId: userId))).Items.Select(c => c.Title)];

    private static async Task<Collection> AddTmdbCollectionAsync(ItemHost host, string name, params Guid[] itemIds)
    {
        await using var db = await host.ContextAsync();
        var collection = new Collection { Name = name, NameKey = MetadataLinks.Key(name), ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "77" + itemIds.Length };
        db.Collections.Add(collection);
        db.ItemCollections.AddRange(itemIds.Select(id => new ItemCollection { ItemId = id, CollectionId = collection.Id }));
        await db.SaveChangesAsync(Ct);
        return collection;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_personal_collection_stays_invisible_to_other_users_in_lists_facets_item_views_and_the_grid_filter(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Alien"), new SeedItem("Brazil"), new SeedItem("Cube"));
        var alice = await BrowseSeed.UserAsync(host, library.Id);
        var bob = await BrowseSeed.UserAsync(host, library.Id);
        var mine = await CreateAsync(host, alice, new { libraryId = library.Id, name = "Abends", kind = "manual", itemIds = new[] { films[1].Id, films[0].Id } });
        var shared = await CreateAsync(host, host.AdminId, new { libraryId = library.Id, name = "Klassiker", kind = "manual", shared = true, itemIds = new[] { films[2].Id } });

        Assert.Equal(["Brazil", "Alien"], await TitlesAsync(host, mine.Id, alice));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/collections/{mine.Id}", userId: bob)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/collections/{mine.Id}")).StatusCode);

        var aliceList = await host.ReadAsync<List<CollectionView>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/collections", userId: alice));
        Assert.Equal([("Abends", 2, false), ("Klassiker", 1, true)], aliceList.Select(c => (c.Name, c.ItemCount, c.Shared)));
        var bobList = await host.ReadAsync<List<CollectionView>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/collections", userId: bob));
        Assert.Equal(["Klassiker"], bobList.Select(c => c.Name));
        Assert.False(bobList[0].CanEdit);

        var aliceFacets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?libraryId={library.Id}", userId: alice));
        Assert.Equal([new FacetCount("Abends", 2), new FacetCount("Klassiker", 1)], aliceFacets.Collections);
        var bobFacets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?libraryId={library.Id}", userId: bob));
        Assert.Equal([new FacetCount("Klassiker", 1)], bobFacets.Collections);
        var ruleFacets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?libraryId={library.Id}&scope=rules", userId: alice));
        Assert.Equal([new FacetCount("Klassiker", 1)], ruleFacets.Collections);

        var aliceView = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{films[0].Id}", userId: alice));
        Assert.Equal(["Abends"], aliceView.Collections);
        var bobView = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{films[0].Id}", userId: bob));
        Assert.Empty(bobView.Collections);

        var aliceGrid = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&collectionId={mine.Id}", userId: alice));
        Assert.Equal(["Alien", "Brazil"], aliceGrid.Items.Select(c => c.Title));
        var bobGrid = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&collectionId={mine.Id}", userId: bob));
        Assert.Empty(bobGrid.Items);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rights_library_boundaries_and_read_only_tmdb_collections_are_enforced(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("More", ItemHost.Movies, host.Folder("more"));
        var films = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Alien"), new SeedItem("Brazil"));
        var foreign = await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Cube"));
        var user = await BrowseSeed.UserAsync(host, movies.Id, other.Id);
        var guest = await BrowseSeed.UserAsync(host, movies.Id);

        var sharedByUser = await host.SendAsync(HttpMethod.Post, "/collections", new { libraryId = movies.Id, name = "X", kind = "manual", shared = true }, user);
        Assert.Equal(HttpStatusCode.Forbidden, sharedByUser.StatusCode);
        Assert.Equal("collection.forbidden", await ItemHost.CodeAsync(sharedByUser));
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == guest).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsGuest, true), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Post, "/collections", new { libraryId = movies.Id, name = "X", kind = "manual" }, guest)).StatusCode);
        var blank = await host.SendAsync(HttpMethod.Post, "/collections", new { libraryId = movies.Id, name = "   ", kind = "manual" }, user);
        Assert.Equal("collection.name_invalid", await ItemHost.CodeAsync(blank));
        var providerKind = await host.SendAsync(HttpMethod.Post, "/collections", new { libraryId = movies.Id, name = "X", kind = "provider" }, user);
        Assert.Equal("collection.kind_invalid", await ItemHost.CodeAsync(providerKind));

        var mine = await CreateAsync(host, user, new { libraryId = movies.Id, name = "Mine", kind = "manual" });
        var wrong = await host.SendAsync(HttpMethod.Put, $"/collections/{mine.Id}/items", new { add = new[] { foreign[0].Id } }, user);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("collection.wrong_library", await ItemHost.CodeAsync(wrong));

        var changed = await host.ReadAsync<CollectionView>(await host.SendAsync(HttpMethod.Put, $"/collections/{mine.Id}/items",
            new { add = new[] { films[0].Id, films[1].Id } }, user));
        Assert.Equal(2, changed.ItemCount);
        await host.SendAsync(HttpMethod.Put, $"/collections/{mine.Id}/items", new { order = new[] { films[1].Id, films[0].Id } }, user);
        Assert.Equal(["Brazil", "Alien"], await TitlesAsync(host, mine.Id, user));
        var badOrder = await host.SendAsync(HttpMethod.Put, $"/collections/{mine.Id}/items", new { order = new[] { films[1].Id } }, user);
        Assert.Equal("collection.order_invalid", await ItemHost.CodeAsync(badOrder));
        await host.SendAsync(HttpMethod.Put, $"/collections/{mine.Id}/items", new { remove = new[] { films[1].Id } }, user);
        Assert.Equal(["Alien"], await TitlesAsync(host, mine.Id, user));

        var shared = await CreateAsync(host, host.AdminId, new { libraryId = movies.Id, name = "Shared", kind = "manual", shared = true });
        var patchShared = await host.SendAsync(HttpMethod.Patch, $"/collections/{shared.Id}", new { name = "Mine now" }, user);
        Assert.Equal(HttpStatusCode.Forbidden, patchShared.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Delete, $"/collections/{shared.Id}", userId: user)).StatusCode);

        var tmdb = await AddTmdbCollectionAsync(host, "Alien Collection", films[0].Id);
        var patchTmdb = await host.SendAsync(HttpMethod.Patch, $"/collections/{tmdb.Id}", new { name = "Renamed" });
        Assert.Equal(HttpStatusCode.Conflict, patchTmdb.StatusCode);
        Assert.Equal("collection.read_only", await ItemHost.CodeAsync(patchTmdb));
        var addTmdb = await host.SendAsync(HttpMethod.Put, $"/collections/{tmdb.Id}/items", new { add = new[] { films[1].Id } });
        Assert.Equal("collection.read_only", await ItemHost.CodeAsync(addTmdb));
        Assert.Equal(HttpStatusCode.Conflict, (await host.SendAsync(HttpMethod.Delete, $"/collections/{tmdb.Id}")).StatusCode);
        Assert.Equal(["Alien"], await TitlesAsync(host, tmdb.Id, user));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/collections/{mine.Id}", userId: user)).StatusCode);
        await using var check = await host.ContextAsync();
        Assert.False(await check.Collections.AnyAsync(c => c.Id == mine.Id, Ct));
        Assert.Equal(2, await check.Items.CountAsync(i => i.LibraryId == movies.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_smart_collection_follows_its_filter_and_ignores_unknown_genres_and_people(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("Alien", Year: 1979, Genres: ["Horror"]),
            new SeedItem("Brazil", Year: 1985, Genres: ["Comedy"]),
            new SeedItem("Cube", Year: 1997, Genres: ["Horror"]));
        var user = await BrowseSeed.UserAsync(host, library.Id);

        var smart = await CreateAsync(host, user, new { libraryId = library.Id, name = "Grusel", kind = "smart", filter = new { genre = "Horror", personIds = new[] { Guid.CreateVersion7() } } });
        Assert.Equal(["Alien", "Cube"], await TitlesAsync(host, smart.Id, user));

        await host.SendAsync(HttpMethod.Patch, $"/collections/{smart.Id}", new { filter = new { genre = "Horror", yearFrom = 1990 } }, user);
        Assert.Equal(["Cube"], await TitlesAsync(host, smart.Id, user));
        await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Dawn", Year: 2004, Genres: ["Horror"]));
        Assert.Equal(["Cube", "Dawn"], await TitlesAsync(host, smart.Id, user));

        await host.SendAsync(HttpMethod.Patch, $"/collections/{smart.Id}", new { filter = new { genre = "Western" } }, user);
        Assert.Empty(await TitlesAsync(host, smart.Id, user));
        var empty = await host.SendAsync(HttpMethod.Patch, $"/collections/{smart.Id}", new { filter = new { } }, user);
        Assert.Equal("collection.filter_invalid", await ItemHost.CodeAsync(empty));
        var arrange = await host.SendAsync(HttpMethod.Put, $"/collections/{smart.Id}/items", new { add = Array.Empty<Guid>() }, user);
        Assert.Equal("collection.not_manual", await ItemHost.CodeAsync(arrange));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Provider_collections_answer_kind_provider_with_their_provider_and_nfo_sets_without_one(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Alien"), new SeedItem("Brazil"), new SeedItem("Cube"));
        await using (var db = await host.ContextAsync())
        {
            await MetadataLinks.SetCollectionAsync(db, films[0].Id, "Alien Collection", "tmdb", "8091", Ct);
            await MetadataLinks.SetCollectionAsync(db, films[1].Id, "Brazil Set", null, null, Ct);
            await db.SaveChangesAsync(Ct);
        }
        var manual = await CreateAsync(host, host.AdminId, new { libraryId = library.Id, name = "Cube Night", kind = "manual", shared = true, itemIds = new[] { films[2].Id } });

        var response = await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/collections");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var list = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            [("Alien Collection", "provider", "tmdb"), ("Brazil Set", "provider", null), ("Cube Night", "manual", null)],
            list.RootElement.EnumerateArray()
                .Select(c => (c.GetProperty("name").GetString(), c.GetProperty("kind").GetString(), c.GetProperty("provider").GetString()))
                .OrderBy(c => c.Item1, StringComparer.Ordinal));
        await using var check = await host.ContextAsync();
        var tmdb = await check.Collections.SingleAsync(c => c.Name == "Alien Collection", Ct);
        Assert.Equal((CollectionKind.Provider, TransitionalCatalogue.TmdbProviderId, "8091"), (tmdb.Kind, tmdb.ProviderId, tmdb.ProviderKey));
        var page = await host.ReadAsync<CollectionPage>(await host.SendAsync(HttpMethod.Get, $"/collections/{tmdb.Id}"));
        Assert.Equal((CollectionKind.Provider, "tmdb"), (page.Collection.Kind, page.Collection.Provider));
        Assert.Equal((CollectionKind.Manual, (string?)null), (manual.Kind, manual.Provider));

        var oldKind = await host.SendAsync(HttpMethod.Post, "/collections", new { libraryId = library.Id, name = "X", kind = "tmdb" });
        Assert.Equal(HttpStatusCode.BadRequest, oldKind.StatusCode);
        await using var after = await host.ContextAsync();
        Assert.False(await after.Collections.AnyAsync(c => c.Name == "X", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_links_and_housekeeping_leave_manual_and_smart_collections_alone(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Alien", Genres: ["Horror"]));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var manual = await CreateAsync(host, user, new { libraryId = library.Id, name = "Alien Collection", kind = "manual", itemIds = new[] { films[0].Id } });
        var empty = await CreateAsync(host, host.AdminId, new { libraryId = library.Id, name = "Leer", kind = "manual", shared = true });
        var smart = await CreateAsync(host, host.AdminId, new { libraryId = library.Id, name = "Western", kind = "smart", shared = true, filter = new { genre = "Western" } });

        await using (var db = await host.ContextAsync())
        {
            await MetadataLinks.SetCollectionAsync(db, films[0].Id, "Alien Collection", null, null, Ct);
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = await host.ContextAsync())
        {
            var tmdb = await db.Collections.SingleAsync(c => c.Kind == CollectionKind.Provider, Ct);
            Assert.Equal("Alien Collection", tmdb.Name);
            Assert.NotEqual(manual.Id, tmdb.Id);
            Assert.True(await db.ItemCollections.AnyAsync(l => l.CollectionId == manual.Id && l.ItemId == films[0].Id, Ct));
            await MetadataLinks.SetCollectionAsync(db, films[0].Id, "Other Saga", "tmdb", "99", Ct);
            await db.SaveChangesAsync(Ct);
        }

        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<OrphanMetadataStep>().Single();
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await step.RunAsync(db, new HousekeepingContext(DateTimeOffset.UtcNow), Ct);
            await transaction.CommitAsync(Ct);
        }
        await using var check = await host.ContextAsync();
        Assert.Equal(
            new[] { ("Alien Collection", CollectionKind.Manual), ("Leer", CollectionKind.Manual), ("Other Saga", CollectionKind.Provider), ("Western", CollectionKind.Smart) },
            (await check.Collections.Select(c => new { c.Name, c.Kind }).ToListAsync(Ct)).Select(c => (c.Name, c.Kind)).Order());
        Assert.True(await check.ItemCollections.AnyAsync(l => l.CollectionId == manual.Id, Ct));
        Assert.Contains(empty.Id, await check.Collections.Select(c => c.Id).ToListAsync(Ct));
        Assert.Contains(smart.Id, await check.Collections.Select(c => c.Id).ToListAsync(Ct));
    }
}
