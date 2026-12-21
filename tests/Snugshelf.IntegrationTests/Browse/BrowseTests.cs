using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Refresh;
using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Browse;

/// <summary>
/// Raster (Plan <c>m2-browse</c>): <c>GET /items</c> mit Filtern, jeder Sortierung samt Cursor über Seitengrenzen und
/// <c>GET /items/facets</c> (Zahlen passen zur Liste, A–Z mit Umlauten und Ziffern). Auf beiden Providern.
/// </summary>
public sealed class BrowseTests(PostgresFixture postgres)
{
    private static DateTimeOffset At(int hours) => BrowseSeed.Base.AddHours(hours);

    private static async Task<List<ItemCard>> AllPagesAsync(ItemHost host, string query, Guid? user = null, int limit = 3)
    {
        var cards = new List<ItemCard>();
        string? cursor = null;
        for (var page = 0; page < 100; page++)
        {
            var url = $"/items?{query}&limit={limit}" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var result = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, url, userId: user));
            Assert.True(result.Items.Count <= limit);
            cards.AddRange(result.Items);
            cursor = result.NextCursor;
            if (cursor is null)
                return cards;
        }
        Assert.Fail("Paging did not end.");
        return cards;
    }

    /// <summary>Titel aller Treffer, ordinal sortiert (die Sortierung prüft der Test oben).</summary>
    private static async Task<List<string>> TitlesAsync(ItemHost host, string query, Guid? user = null) =>
        [.. (await AllPagesAsync(host, query, user, limit: 500)).Select(c => c.Title).Order(StringComparer.Ordinal)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_sort_pages_without_gaps_or_doubles_and_puts_nulls_last(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        // Gleiche Werte und NULL in jeder Sortierung, auch gleiche Titel.
        var items = await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("Alpha", Year: 2000, Rating: 70, ReleaseDate: new DateOnly(2000, 5, 1), AddedAt: At(1)),
            new SeedItem("alpha", Year: 2000, Rating: 70, ReleaseDate: new DateOnly(2000, 5, 1), AddedAt: At(1)),
            new SeedItem("Beta", Year: null, Rating: null, ReleaseDate: null, AddedAt: At(2)),
            new SeedItem("Gamma", Year: 1999, Rating: 90, ReleaseDate: new DateOnly(1999, 1, 1), AddedAt: At(2)),
            new SeedItem("Delta", Year: null, Rating: 10, ReleaseDate: null, AddedAt: At(3)),
            new SeedItem("Epsilon", Year: 2010, Rating: null, ReleaseDate: new DateOnly(2010, 2, 2), AddedAt: At(0)),
            new SeedItem("Zeta", Year: 2010, Rating: 70, ReleaseDate: new DateOnly(2010, 2, 2), AddedAt: At(3)),
            new SeedItem("Eta", Year: 1980, Rating: 50, ReleaseDate: null, AddedAt: At(5)),
            new SeedItem("Theta", Year: null, Rating: null, ReleaseDate: new DateOnly(1980, 1, 1), AddedAt: At(5)),
            new SeedItem("Iota", Year: 2000, Rating: 30, ReleaseDate: new DateOnly(2000, 5, 1), AddedAt: At(4)),
            new SeedItem("Kappa", Year: 2001, Rating: 30, ReleaseDate: new DateOnly(2001, 1, 1), AddedAt: At(4)));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var userRatings = new Dictionary<Guid, int?> { [items[0].Id] = 80, [items[1].Id] = 80, [items[3].Id] = 20, [items[6].Id] = 100 };
        foreach (var (id, rating) in userRatings)
            await BrowseSeed.StateAsync(host, user, id, rating: rating);
        await BrowseSeed.StateAsync(host, user, items[4].Id, watched: true);
        // Bewertungen eines anderen Users zählen nicht und verdoppeln keine Zeilen.
        var otherUser = await BrowseSeed.UserAsync(host, library.Id);
        foreach (var item in items.Take(8))
            await BrowseSeed.StateAsync(host, otherUser, item.Id, rating: 55);
        var byId = items.ToDictionary(i => i.Id);

        var sorts = new Dictionary<string, Func<Item, IComparable?>>
        {
            ["title"] = i => i.SortKey,
            ["addedAt"] = i => i.AddedAt,
            ["year"] = i => i.Year,
            ["rating"] = i => i.Rating,
            ["userRating"] = i => userRatings.GetValueOrDefault(i.Id),
            ["releaseDate"] = i => i.ReleaseDate,
        };
        foreach (var (sort, value) in sorts)
        {
            foreach (var desc in new[] { false, true })
            {
                var query = $"libraryId={library.Id}&sort={sort}&desc={desc.ToString().ToLowerInvariant()}";
                var paged = await AllPagesAsync(host, query, user);
                Assert.Equal(items.Count, paged.Count);
                Assert.Equal(items.Count, paged.Select(c => c.Id).Distinct().Count());
                var values = paged.Select(c => value(byId[c.Id])).ToList();
                var firstNull = values.FindIndex(v => v is null);
                if (firstNull >= 0)
                    Assert.All(values.Skip(firstNull), v => Assert.Null(v));
                var present = values.TakeWhile(v => v is not null).ToList();
                for (var n = 1; n < present.Count; n++)
                {
                    var order = present[n - 1] is string a ? string.CompareOrdinal(a, (string)present[n]!) : present[n - 1]!.CompareTo(present[n]);
                    Assert.True(desc ? order >= 0 : order <= 0, $"{sort} desc={desc}: {present[n - 1]} before {present[n]}");
                }
                // Stabil: dieselbe Reihenfolge wie in einer einzigen Seite.
                var single = await AllPagesAsync(host, query, user, limit: 500);
                Assert.Equal(single.Select(c => c.Id), paged.Select(c => c.Id));
            }
        }

        // Ein Cursor gilt nur für dieselbe Sortierung und Richtung.
        var first = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&sort=year&limit=2"));
        var other = await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&sort=rating&cursor={Uri.EscapeDataString(first.NextCursor!)}");
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal("item.cursor_invalid", await ItemHost.CodeAsync(other));
        var flipped = await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&sort=year&desc=true&cursor={Uri.EscapeDataString(first.NextCursor!)}");
        Assert.Equal(HttpStatusCode.BadRequest, flipped.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Filters_combine_and_watched_differs_per_user(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var items = await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("Action Old", Year: 1990, Genres: ["Action"], Versions: [(720, 576)]),
            new SeedItem("Action New", Year: 2020, Genres: ["Action", "Drama"], Versions: [(1920, 800)]),
            new SeedItem("Drama 4K", Year: 2021, Genres: ["Drama"], Versions: [(1920, 1080), (3840, 1600)]),
            new SeedItem("Docu", Year: 2005),
            new SeedItem("Letterbox", Year: 2010, Versions: [(1280, 536)]));
        await using (var db = await host.ContextAsync())
        {
            // Eine entfernte 4K-Version zählt nicht (Grabstein).
            db.MediaVersions.Add(new MediaVersion { ItemId = items[4].Id, Width = 3840, Height = 2160, RemovedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            // Tags und Collections für die Vorschläge im Regel-Editor (M4 Nachzug): Zahl wie bei Genres, meiste zuerst.
            await MetadataLinks.SetTagsAsync(db, items[0].Id, ["Archiv", "Kult"], TestContext.Current.CancellationToken);
            await MetadataLinks.SetTagsAsync(db, items[1].Id, ["Kult"], TestContext.Current.CancellationToken);
            await MetadataLinks.SetTagsAsync(db, items[3].Id, ["Archiv"], TestContext.Current.CancellationToken);
            await MetadataLinks.SetCollectionAsync(db, items[0].Id, "Action Saga", null, null, TestContext.Current.CancellationToken);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            await MetadataLinks.SetCollectionAsync(db, items[1].Id, "Action Saga", null, null, TestContext.Current.CancellationToken);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var a = await BrowseSeed.UserAsync(host, library.Id);
        var b = await BrowseSeed.UserAsync(host, library.Id);
        await BrowseSeed.StateAsync(host, a, items[1].Id, watched: true);
        await BrowseSeed.StateAsync(host, a, items[2].Id, watched: true);
        await BrowseSeed.StateAsync(host, b, items[3].Id, watched: true);
        await BrowseSeed.StateAsync(host, b, items[0].Id, watched: false, rating: 40);
        var lib = $"libraryId={library.Id}&kind=movie";

        Assert.Equal(["Action New", "Action Old"], await TitlesAsync(host, $"{lib}&genre=action", a));
        Assert.Equal(["Drama 4K"], await TitlesAsync(host, $"{lib}&genre=Drama&yearFrom=2021", a));
        Assert.Equal(["Docu", "Letterbox"], await TitlesAsync(host, $"{lib}&yearFrom=2000&yearTo=2015", a));
        Assert.Equal(["Action Old"], await TitlesAsync(host, $"{lib}&resolution=sd", a));
        Assert.Equal(["Action New", "Letterbox"], await TitlesAsync(host, $"{lib}&resolution=hd", a));
        Assert.Equal(["Drama 4K"], await TitlesAsync(host, $"{lib}&resolution=uhd", a));
        Assert.Equal(["Action New", "Drama 4K"], await TitlesAsync(host, $"{lib}&watched=true", a));
        Assert.Equal(["Action Old", "Docu", "Letterbox"], await TitlesAsync(host, $"{lib}&watched=false", a));
        Assert.Equal(["Docu"], await TitlesAsync(host, $"{lib}&watched=true", b));
        Assert.Equal(["Action New"], await TitlesAsync(host, $"{lib}&genre=drama&watched=true&resolution=hd", a));
        Assert.Empty(await TitlesAsync(host, $"{lib}&genre=drama&watched=true&resolution=hd", b));

        var facets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}&genre=action", userId: a));
        Assert.Equal(2, facets.Total);
        Assert.Equal([new FacetCount("Action", 2), new FacetCount("Drama", 1)], facets.Genres);
        Assert.Equal([new FacetCount("2020", 1), new FacetCount("1990", 1)], facets.Years);
        Assert.Equal([new FacetCount("A", 2)], facets.Letters);
        Assert.Equal([new FacetCount("Kult", 2), new FacetCount("Archiv", 1)], facets.Tags);
        Assert.Equal([new FacetCount("Action Saga", 2)], facets.Collections);
        var all = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}", userId: a));
        Assert.Equal([new FacetCount("Archiv", 2), new FacetCount("Kult", 2)], all.Tags);
        var watched = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}&watched=false", userId: a));
        Assert.Equal(3, watched.Total);

        // Ohne Zugriff auf die Bibliothek: nichts, auch keine Facetten.
        var stranger = await host.AddUserAsync();
        Assert.Equal(0, (await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}", userId: stranger))).Total);

        foreach (var bad in new[] { "resolution=4k", "startAt=AB", "startAt=A&sort=year", "kind=film" })
        {
            var response = await host.SendAsync(HttpMethod.Get, $"/items?{bad}", userId: a);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, bad);
            Assert.Equal("item.field_invalid", await ItemHost.CodeAsync(response));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/items/facets?resolution=4k", userId: a)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shows_and_seasons_count_as_watched_when_no_visible_episode_is_unwatched(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Dark", VideoKinds.Show)))[0];
        var season = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        var episodes = await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("E1", VideoKinds.Episode, ParentId: season.Id, Index: 1),
            new SeedItem("E2", VideoKinds.Episode, ParentId: season.Id, Index: 2),
            new SeedItem("E3", VideoKinds.Episode, ParentId: season.Id, Index: 3, RemovedAt: DateTimeOffset.UtcNow));
        var a = await BrowseSeed.UserAsync(host, library.Id);
        var b = await BrowseSeed.UserAsync(host, library.Id);
        await BrowseSeed.StateAsync(host, a, episodes[0].Id, watched: true);
        await BrowseSeed.StateAsync(host, a, episodes[1].Id, watched: true);
        await BrowseSeed.StateAsync(host, b, episodes[0].Id, watched: true);

        // E3 ist entfernt und zählt nicht: A hat alles Sichtbare gesehen.
        Assert.Equal(["Dark"], await TitlesAsync(host, $"libraryId={library.Id}&kind=show&watched=true", a));
        Assert.Equal(["Season 1"], await TitlesAsync(host, $"parentId={show.Id}&watched=true", a));
        Assert.Empty(await TitlesAsync(host, $"libraryId={library.Id}&kind=show&watched=true", b));
        Assert.Equal(["Dark"], await TitlesAsync(host, $"libraryId={library.Id}&kind=show&watched=false", b));
        Assert.Equal(["E2"], await TitlesAsync(host, $"parentId={season.Id}&watched=false", b));
        // Serien haben keine Version: der Auflösungsfilter blendet sie aus.
        Assert.Empty(await TitlesAsync(host, $"libraryId={library.Id}&kind=show&resolution=sd", a));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Letter_counts_match_the_jump_with_start_at(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        string[] titles = ["Ärger", "Apfel", "Über", "Banane", "12 Monkeys", "[REC]", "Zebra", "Ölung", "Bambi", "Ubu"];
        await BrowseSeed.AddAsync(host, library.Id, [.. titles.Select(t => new SeedItem(t))]);
        var lib = $"libraryId={library.Id}";

        var facets = await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}"));
        Assert.Equal(titles.Length, facets.Total);
        Assert.Equal(
            [new FacetCount("#", 2), new FacetCount("A", 2), new FacetCount("B", 2), new FacetCount("O", 1), new FacetCount("U", 2), new FacetCount("Z", 1)],
            facets.Letters);

        var all = await AllPagesAsync(host, lib, limit: 500);
        var firstLetter = all.ToDictionary(c => c.Id, c => c.Title switch
        {
            "Ärger" or "Apfel" => "A",
            "Über" or "Ubu" => "U",
            "Ölung" => "O",
            "12 Monkeys" or "[REC]" => "#",
            var t => t[..1],
        });
        foreach (var facet in facets.Letters.Where(f => f.Value != "#"))
        {
            foreach (var desc in new[] { false, true })
            {
                // Vom Sprung an: genau so viele Treffer des Buchstabens wie in der Facette, zusammen am Anfang, über Seiten.
                var jumped = await AllPagesAsync(host, $"{lib}&startAt={facet.Value.ToLowerInvariant()}&desc={desc.ToString().ToLowerInvariant()}", limit: 1);
                var run = jumped.TakeWhile(c => firstLetter[c.Id] == facet.Value).Count();
                Assert.Equal(facet.Count, run);
                Assert.Equal(facet.Count, jumped.Count(c => firstLetter[c.Id] == facet.Value));
            }
        }
        // „#“ springt an den Anfang der Liste.
        Assert.Equal(all.Select(c => c.Id), (await AllPagesAsync(host, $"{lib}&startAt=%23", limit: 500)).Select(c => c.Id));
    }
}
