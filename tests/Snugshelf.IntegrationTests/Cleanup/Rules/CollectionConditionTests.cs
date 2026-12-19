using Snugshelf.Core.Catalogue;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>
/// The <c>collection</c> condition (D155 (s)) on both providers: TMDB/NFO and shared manual or smart collections match,
/// a personal collection with the same name never changes a rule's matches.
/// </summary>
public sealed class CollectionConditionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<CleanupRule> StoreAsync(ItemHost host, string name, CleanupConditionNode conditions, Guid libraryId)
    {
        var rule = new CleanupRule
        {
            Name = name, NameKey = name.ToUpperInvariant(), Scope = CleanupScope.Movie, Action = CleanupAction.NotifyOnly, Conditions = CleanupConditions.Write(conditions),
        };
        await using var db = await host.ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    private static async Task<Guid> AddCollectionAsync(ItemHost host, string name, CollectionKind kind, Guid? libraryId, Guid? ownerId, string? filterJson = null,
        params Guid[] itemIds)
    {
        await using var db = await host.ContextAsync();
        var collection = new Collection
        {
            Name = name, NameKey = MetadataLinks.Key(name), Kind = kind, LibraryId = libraryId, OwnerUserId = ownerId, FilterJson = filterJson,
            ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = kind == CollectionKind.Provider ? "10" : null,
        };
        db.Collections.Add(collection);
        db.ItemCollections.AddRange(itemIds.Select(id => new ItemCollection { ItemId = id, CollectionId = collection.Id }));
        await db.SaveChangesAsync(Ct);
        return collection.Id;
    }

    private static async Task<List<Guid>> MatchesAsync(ItemHost host, CleanupRule rule) =>
        [.. (await host.Matcher().MatchAsync(rule, null, Ct)).Select(m => m.ItemId).Order()];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Personal_collections_never_match_while_tmdb_and_shared_manual_or_smart_ones_do(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, 5);
        var user = await host.AddActiveUserAsync(movies.Id);
        var inRule = await StoreAsync(host, "in", And(Leaf(CleanupConditionFields.Collection, CleanupConditionOps.In, new[] { "Weg damit" })), movies.Id);
        var notInRule = await StoreAsync(host, "not in", And(Leaf(CleanupConditionFields.Collection, CleanupConditionOps.NotIn, new[] { "weg damit" })), movies.Id);
        var everyFilm = films.Select(f => f.Id).Order().ToList();

        await AddCollectionAsync(host, "Weg damit", CollectionKind.Manual, movies.Id, user, null, films[0].Id, films[1].Id);
        Assert.Empty(await MatchesAsync(host, inRule));
        Assert.Equal(everyFilm, await MatchesAsync(host, notInRule));

        await AddCollectionAsync(host, "Weg damit", CollectionKind.Manual, movies.Id, null, null, films[1].Id);
        Assert.Equal([films[1].Id], await MatchesAsync(host, inRule));

        await AddCollectionAsync(host, "WEG DAMIT", CollectionKind.Provider, null, null, null, films[2].Id);
        Assert.Equal(new[] { films[1].Id, films[2].Id }.Order(), await MatchesAsync(host, inRule));

        await using (var db = await host.ContextAsync())
        {
            var genre = new Genre { Name = "Horror", NameKey = MetadataLinks.Key("Horror") };
            db.Genres.Add(genre);
            db.ItemGenres.Add(new ItemGenre { ItemId = films[3].Id, GenreId = genre.Id });
            await db.SaveChangesAsync(Ct);
        }
        await AddCollectionAsync(host, "Weg damit", CollectionKind.Smart, movies.Id, user, """{"genre":"Horror"}""");
        Assert.Equal(new[] { films[1].Id, films[2].Id }.Order(), await MatchesAsync(host, inRule));
        await AddCollectionAsync(host, "Weg damit", CollectionKind.Smart, movies.Id, null, """{"genre":"Horror"}""");
        Assert.Equal(new[] { films[1].Id, films[2].Id, films[3].Id }.Order(), await MatchesAsync(host, inRule));
        Assert.Equal(new[] { films[0].Id, films[4].Id }.Order(), await MatchesAsync(host, notInRule));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_shared_smart_collection_of_another_library_or_with_only_unknown_ids_adds_no_match(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("More", ItemHost.Movies, host.Folder("more"));
        var films = await host.AddMoviesAsync(movies.Id, 2);
        var rule = await StoreAsync(host, "r", And(Leaf(CleanupConditionFields.Collection, CleanupConditionOps.In, new[] { "Alt" })), movies.Id);

        var otherSmart = await AddCollectionAsync(host, "Alt", CollectionKind.Smart, other.Id, null, """{"resolution":"hd"}""");
        await AddCollectionAsync(host, "Alt", CollectionKind.Smart, movies.Id, null, $$"""{"personIds":["{{Guid.CreateVersion7()}}"]}""");
        Assert.Empty(await MatchesAsync(host, rule));

        // Control: the same filter in the rule's own library does match every HD film.
        await using (var db = await host.ContextAsync())
            await db.Collections.Where(c => c.Id == otherSmart).ExecuteUpdateAsync(u => u.SetProperty(c => c.LibraryId, movies.Id), Ct);
        Assert.Equal(films.Select(f => f.Id).Order(), await MatchesAsync(host, rule));
    }
}
