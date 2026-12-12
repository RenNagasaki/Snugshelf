using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;

namespace Snugshelf.IntegrationTests.Browse;

/// <summary>Person filter of the grid (D155): <c>personId</c> and <c>role</c> on <c>GET /items</c> and the facets, and <c>GET /libraries/{id}/people</c>. On both providers.</summary>
public sealed class PersonFilterTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Person> PersonAsync(ItemHost host, string name, params (Guid ItemId, CreditKind Kind)[] credits)
    {
        await using var db = await host.ContextAsync();
        var person = new Person { Name = name, NameKey = TextKeys.NameKey(name) };
        db.People.Add(person);
        db.Credits.AddRange(credits.Select(c => new Credit { ItemId = c.ItemId, PersonId = person.Id, Kind = c.Kind }));
        await db.SaveChangesAsync(Ct);
        return person;
    }

    private static async Task<List<string>> TitlesAsync(ItemHost host, string query, Guid userId) =>
        [.. (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{query}&limit=500", userId: userId))).Items.Select(c => c.Title)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_person_filter_returns_only_titles_with_the_person_in_that_role(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("More", ItemHost.Movies, host.Folder("more"));
        var films = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Alien"), new SeedItem("Blade Runner"), new SeedItem("Cube"), new SeedItem("Dune"));
        var hidden = await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Elsewhere"));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var scott = await PersonAsync(host, "Ridley Scott", (films[0].Id, CreditKind.Director), (films[1].Id, CreditKind.Director), (films[2].Id, CreditKind.Actor),
            (hidden[0].Id, CreditKind.Director));
        var weaver = await PersonAsync(host, "Sigourney Weaver", (films[0].Id, CreditKind.Actor), (films[3].Id, CreditKind.Actor));

        var lib = $"libraryId={library.Id}";
        Assert.Equal(["Alien", "Blade Runner"], await TitlesAsync(host, $"{lib}&personId={scott.Id}&role=director", user));
        Assert.Equal(["Cube"], await TitlesAsync(host, $"{lib}&personId={scott.Id}&role=cast", user));
        Assert.Equal(["Alien", "Blade Runner", "Cube"], await TitlesAsync(host, $"{lib}&personId={scott.Id}", user));
        Assert.Equal(["Alien"], await TitlesAsync(host, $"{lib}&personId={scott.Id}&personId={weaver.Id}", user));
        Assert.Empty(await TitlesAsync(host, $"{lib}&personId={weaver.Id}&role=director", user));

        var facets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}&personId={scott.Id}&role=director", userId: user));
        Assert.Equal(2, facets.Total);
        var badRole = await host.SendAsync(HttpMethod.Get, $"/items?{lib}&personId={scott.Id}&role=writer", userId: user);
        Assert.Equal(HttpStatusCode.BadRequest, badRole.StatusCode);
        Assert.Equal("item.field_invalid", await ItemHost.CodeAsync(badRole));

        var people = await host.ReadAsync<List<PersonHit>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/people?query=ri&role=director", userId: user));
        Assert.Equal([("Ridley Scott", 2)], people.Select(p => (p.Name, p.ItemCount)));
        var noDirector = await host.ReadAsync<List<PersonHit>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/people?query=sig&role=director", userId: user));
        Assert.Empty(noDirector);
        var byName = await host.ReadAsync<List<PersonHit>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/people?query=si", userId: user));
        Assert.Equal([("Sigourney Weaver", 2)], byName.Select(p => (p.Name, p.ItemCount)));
        var byIds = await host.ReadAsync<List<PersonHit>>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/people?ids={scott.Id}&ids={weaver.Id}", userId: user));
        Assert.Equal([("Ridley Scott", 3), ("Sigourney Weaver", 2)], byIds.Select(p => (p.Name, p.ItemCount)));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/libraries/{other.Id}/people?query=ri", userId: user)).StatusCode);
    }
}
