using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// People and collections linked by provider id plus key (D166): a refresh reuses the rows of the same provider key, an
/// NFO set is found again by its name key, and the database refuses a second row of the same provider key. Both providers.
/// </summary>
public sealed class ProviderLinkTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Tmdb = TransitionalCatalogue.TmdbProviderId;

    private const string MatrixJson = """
        {"id":603,"title":"The Matrix","release_date":"1999-03-30","overview":"From TMDB.",
         "belongs_to_collection":{"id":2344,"name":"The Matrix Collection"},
         "credits":{"cast":[{"id":6384,"name":"Keanu Reeves","character":"Neo","order":0}],"crew":[]}}
        """;

    private static async Task<Item> MovieAsync(ItemHost host, string nfo)
    {
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var folder = Path.Combine(root, "The Matrix (1999)");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "The Matrix (1999).mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "The Matrix (1999).nfo"), nfo, Ct);
        return await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix 1999", file: file, folderId: library.Folders[0].Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_reuses_the_person_and_the_collection_of_the_same_provider_key(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movie = await MovieAsync(host, """<movie><title>The Matrix</title><uniqueid type="tmdb" default="true">603</uniqueid></movie>""");
        var person = new Person { Name = "K. Reeves", NameKey = "k reeves", ProviderId = Tmdb, ProviderKey = "6384" };
        var foreignPerson = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", ProviderId = "other", ProviderKey = "6384" };
        var collection = new Collection { Name = "Matrix Saga", NameKey = "matrix saga", ProviderId = Tmdb, ProviderKey = "2344" };
        var foreignCollection = new Collection { Name = "The Matrix Collection", NameKey = "the matrix collection", ProviderId = "other", ProviderKey = "2344" };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(person, foreignPerson);
            db.Collections.AddRange(collection, foreignCollection);
            await db.SaveChangesAsync(Ct);
        }

        await host.RefreshItemAsync(movie.Id);
        await host.RefreshItemAsync(movie.Id);

        await using var check = await host.ContextAsync();
        Assert.Equal(new[] { foreignPerson.Id, person.Id }.Order(), (await check.People.Select(p => p.Id).ToListAsync(Ct)).Order());
        Assert.Equal([(person.Id, CreditKind.Actor, "Neo")],
            (await check.Credits.Where(c => c.ItemId == movie.Id).ToListAsync(Ct)).Select(c => (c.PersonId, c.Kind, c.Role)));
        Assert.Equal(new[] { collection.Id, foreignCollection.Id }.Order(), (await check.Collections.Select(c => c.Id).ToListAsync(Ct)).Order());
        Assert.Equal([collection.Id], await check.ItemCollections.Where(l => l.ItemId == movie.Id).Select(l => l.CollectionId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_finds_an_nfo_set_and_a_person_without_provider_key_by_name_key(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movie = await MovieAsync(host, """
            <movie><title>The Matrix</title><set><name>The Matrix Collection</name></set>
              <actor><name>Keanu Reeves</name><role>Neo</role></actor></movie>
            """);
        var withKey = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", ProviderId = Tmdb, ProviderKey = "6384" };
        var withoutKey = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves" };
        var set = new Collection { Name = "THE MATRIX COLLECTION", NameKey = "the matrix collection" };
        var manual = new Collection { Name = "The Matrix Collection", NameKey = "the matrix collection", Kind = CollectionKind.Manual };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(withKey, withoutKey);
            db.Collections.AddRange(set, manual);
            await db.SaveChangesAsync(Ct);
        }

        await host.RefreshItemAsync(movie.Id);

        await using var check = await host.ContextAsync();
        Assert.Equal(2, await check.People.CountAsync(Ct));
        Assert.Equal([withoutKey.Id], await check.Credits.Where(c => c.ItemId == movie.Id).Select(c => c.PersonId).ToListAsync(Ct));
        Assert.Equal(2, await check.Collections.CountAsync(Ct));
        Assert.Equal([set.Id], await check.ItemCollections.Where(l => l.ItemId == movie.Id).Select(l => l.CollectionId).ToListAsync(Ct));
        var stored = await check.Collections.SingleAsync(c => c.Id == set.Id, Ct);
        Assert.Equal((CollectionKind.Provider, (string?)null, (string?)null), (stored.Kind, stored.ProviderId, stored.ProviderKey));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_person_with_the_same_provider_key_is_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(
                new Person { Name = "A", NameKey = "a", ProviderId = Tmdb, ProviderKey = "6384" },
                new Person { Name = "B", NameKey = "b", ProviderId = "other", ProviderKey = "6384" },
                new Person { Name = "C", NameKey = "c" },
                new Person { Name = "D", NameKey = "d" });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = await host.ContextAsync())
        {
            db.People.Add(new Person { Name = "E", NameKey = "e", ProviderId = Tmdb, ProviderKey = "6384" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using var check = await host.ContextAsync();
        Assert.Equal(["A", "B", "C", "D"], await check.People.OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_provider_collection_with_the_same_provider_key_is_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await using (var db = await host.ContextAsync())
        {
            db.Collections.AddRange(
                new Collection { Name = "A", NameKey = "a", ProviderId = Tmdb, ProviderKey = "2344" },
                new Collection { Name = "B", NameKey = "b", ProviderId = "other", ProviderKey = "2344" },
                new Collection { Name = "C", NameKey = "c" },
                new Collection { Name = "D", NameKey = "d" });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = await host.ContextAsync())
        {
            db.Collections.Add(new Collection { Name = "E", NameKey = "e", ProviderId = Tmdb, ProviderKey = "2344" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using var check = await host.ContextAsync();
        Assert.Equal([("A", CollectionKind.Provider), ("B", CollectionKind.Provider), ("C", CollectionKind.Provider), ("D", CollectionKind.Provider)],
            (await check.Collections.OrderBy(c => c.Name).Select(c => new { c.Name, c.Kind }).ToListAsync(Ct)).Select(c => (c.Name, c.Kind)));
    }
}
