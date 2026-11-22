using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Search;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Http;
using Snugshelf.Server.Search;

namespace Snugshelf.IntegrationTests.Search;

/// <summary>
/// <c>GET /search</c> (Plan <c>m2-search</c>): Titel, Originaltitel und Sortiertitel, Präfix, Akzente, Sonderzeichen,
/// Tippfehler nur auf Postgres (SQLite FTS5 ohne Rückfall), Sichtbarkeit über <c>VisibleItemsFor</c>, Rang und Grenzen,
/// <c>ETag</c>, Rate-Limit <c>search</c>. Auf beiden Providern.
/// </summary>
public sealed class SearchEndpointTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> TitlesAsync(ItemHost host, string query, Guid? userId = null)
    {
        var response = await host.SendAsync(HttpMethod.Get, "/search?q=" + Uri.EscapeDataString(query), userId: userId);
        return [.. (await host.ReadAsync<SearchResult>(response)).Items.Select(i => i.Title)];
    }

    private static async Task<Item> AddMovieAsync(ItemHost host, Guid libraryId, string folder, string title, string? originalTitle = null, string? sortTitle = null)
    {
        var item = await host.AddItemAsync(libraryId, ItemKind.Movie, title, file: Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mkv"));
        if (originalTitle is null && sortTitle is null)
            return item;
        await using var db = await host.ContextAsync();
        var tracked = await db.Items.SingleAsync(i => i.Id == item.Id, Ct);
        tracked.OriginalTitle = originalTitle;
        tracked.SortTitle = sortTitle ?? title;
        await db.SaveChangesAsync(Ct);
        return tracked;
    }

    private static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraryIds)
    {
        var user = await host.AddUserAsync();
        var response = await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return user;
    }

    [Fact]
    public void Terms_are_folded_and_split_at_every_non_word_character()
    {
        Assert.Equal(["spider", "man"], SearchTerms.Split("Spider-Man"));
        Assert.Equal(["ocean", "s", "eleven"], SearchTerms.Split("Ocean's Eleven"));
        Assert.Equal(["amelie", "strasse"], SearchTerms.Split("  AMÉLIE  Straße "));
        Assert.Equal(["near", "matrix", "alien"], SearchTerms.Split("NEAR(matrix \"alien\")*"));
        Assert.Equal(["searchtext", "matrix"], SearchTerms.Split("SearchText:matrix^"));
        Assert.Empty(SearchTerms.Split("\"* :^ & | ! ()"));
        Assert.Equal(SearchTerms.MaxTerms, SearchTerms.Split("a b c d e f g h i j").Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Finds_titles_original_and_sort_titles_by_prefix_ignoring_case_and_accents(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await AddMovieAsync(host, library.Id, folder, "The Matrix");
        await AddMovieAsync(host, library.Id, folder, "Die fabelhafte Welt der Amélie", "Le Fabuleux Destin d'Amélie Poulain");
        await AddMovieAsync(host, library.Id, folder, "Star Wars: Episode IV", sortTitle: "Krieg der Sterne");
        await AddMovieAsync(host, library.Id, folder, "Über den Dächern von Nizza");
        await AddMovieAsync(host, library.Id, folder, "Die Straßen von San Francisco");
        await AddMovieAsync(host, library.Id, folder, "Spider-Man");
        await AddMovieAsync(host, library.Id, folder, "Ocean's Eleven");

        Assert.Equal(["The Matrix"], await TitlesAsync(host, "matr"));
        Assert.Equal(["The Matrix"], await TitlesAsync(host, "  THE MATRIX  "));
        Assert.Equal(["Die fabelhafte Welt der Amélie"], await TitlesAsync(host, "amélie"));
        Assert.Equal(["Die fabelhafte Welt der Amélie"], await TitlesAsync(host, "poulain"));
        Assert.Equal(["Die fabelhafte Welt der Amélie"], await TitlesAsync(host, "d'amelie"));
        Assert.Equal(["Star Wars: Episode IV"], await TitlesAsync(host, "sterne"));
        Assert.Equal(["Star Wars: Episode IV"], await TitlesAsync(host, "star wars:"));
        Assert.Equal(["Über den Dächern von Nizza"], await TitlesAsync(host, "uber dach"));
        Assert.Equal(["Über den Dächern von Nizza"], await TitlesAsync(host, "ÜBER"));
        Assert.Equal(["Die Straßen von San Francisco"], await TitlesAsync(host, "strasse"));
        Assert.Equal(["Die Straßen von San Francisco"], await TitlesAsync(host, "straß"));
        Assert.Equal(["Spider-Man"], await TitlesAsync(host, "spider-man"));
        Assert.Equal(["Spider-Man"], await TitlesAsync(host, "spider man"));
        Assert.Equal(["Ocean's Eleven"], await TitlesAsync(host, "ocean's"));
        Assert.Empty(await TitlesAsync(host, "amelie matrix"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Special_characters_never_fail_and_never_widen_the_hits(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await AddMovieAsync(host, library.Id, folder, "Matrix");
        await AddMovieAsync(host, library.Id, folder, "Alien");

        foreach (var query in new[]
                 {
                     "\"\"", "**", "matrix OR alien", "matrix AND alien", "NOT matrix", "NEAR(matrix alien)", "SearchText:alien", "^^",
                     "'; DROP TABLE \"Item\"; --", "& | ! :* ( )", "matrix -alien", "%%", "__", "\\\\", "a\u0000b",
                 })
        {
            var hits = await TitlesAsync(host, query);
            Assert.DoesNotContain("Alien", hits);
        }
        Assert.Equal(["Matrix"], await TitlesAsync(host, "\"matrix\""));
        Assert.Equal(["Matrix"], await TitlesAsync(host, "matrix*"));
        Assert.Equal(["Matrix"], await TitlesAsync(host, "^matrix"));
        Assert.Equal(["Alien"], await TitlesAsync(host, "(alien)"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Typos_are_found_only_on_postgres(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await AddMovieAsync(host, library.Id, folder, "The Matrix");
        await AddMovieAsync(host, library.Id, folder, "Inception");

        // Fehlender Buchstabe: auf Postgres über pg_trgm (word_similarity), SQLite hat keinen Rückfall (Grenze, DATABASE.md).
        var hits = await TitlesAsync(host, "matrx");
        if (kind == DatabaseKind.Postgres)
            Assert.Equal(["The Matrix"], hits);
        else
            Assert.Empty(hits);
        Assert.Equal(kind == DatabaseKind.Postgres ? ["Inception"] : [], await TitlesAsync(host, "incepton"));
        // Der exakte Treffer steht vor dem ähnlichen.
        await AddMovieAsync(host, library.Id, folder, "Matrx");
        if (kind == DatabaseKind.Postgres)
            Assert.Equal(["Matrx", "The Matrix"], await TitlesAsync(host, "matrx"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Results_are_movies_shows_and_episodes_with_show_by_rank_then_sort_key(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(shows.Id, ItemKind.Show, "Night Shift");
        var season = await host.AddItemAsync(shows.Id, ItemKind.Season, "Night Season", show.Id, index: 2);
        var episode = await host.AddItemAsync(shows.Id, ItemKind.Episode, "Night Call", season.Id, Path.Combine(host.Folder("shows"), "e.mkv"), 5);
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == episode.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ParentIndexNumber, 2), Ct);
        var folder = host.Folder("movies");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await AddMovieAsync(host, movies.Id, folder, "Night");

        var result = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=night"));
        Assert.DoesNotContain(result.Items, i => i.Kind == ItemKind.Season);
        Assert.Equal(3, result.Items.Count);
        var card = Assert.Single(result.Items, i => i.Kind == ItemKind.Episode);
        Assert.Equal(show.Id, card.ShowId);
        Assert.Equal("Night Shift", card.ShowTitle);
        Assert.Equal(2, card.ParentIndexNumber);
        Assert.Equal(5, card.IndexNumber);
        Assert.Equal(["Night Call", "Night Shift"], result.Items.Where(i => i.Kind != ItemKind.Movie).Select(i => i.Title).Order());

        // Gleicher Rang: nach Sortierschlüssel. limit begrenzt, höchstens 50.
        for (var i = 0; i < 60; i++)
            await AddMovieAsync(host, movies.Id, folder, $"Clone {i:00}", sortTitle: $"Clone {59 - i:00}");
        var clones = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=clone&limit=5"));
        Assert.Equal(["Clone 59", "Clone 58", "Clone 57", "Clone 56", "Clone 55"], clones.Items.Select(i => i.Title));
        Assert.Equal(ItemSearch.DefaultLimit, (await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=clone"))).Items.Count);
        Assert.Equal(ItemSearch.MaxLimit, (await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=clone&limit=500"))).Items.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_find_only_what_they_may_see(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(shows.Id, ItemKind.Show, "Secret Show");
        var season = await host.AddItemAsync(shows.Id, ItemKind.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(shows.Id, ItemKind.Episode, "Secret Episode", season.Id, Path.Combine(host.Folder("shows"), "e.mkv"), 1);
        var folder = host.Folder("movies");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await AddMovieAsync(host, movies.Id, folder, "Secret Movie");
        var removed = await AddMovieAsync(host, movies.Id, folder, "Secret Removed");
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        await AddMovieAsync(host, other.Id, host.Folder("other"), "Secret Elsewhere");
        var deleting = await host.CreateLibraryAsync("Deleting", ItemHost.Movies, host.Folder("deleting"));
        await AddMovieAsync(host, deleting.Id, host.Folder("deleting"), "Secret Deleting");
        // Zugriff vor dem Löschen der Bibliothek, danach lehnt PUT …/libraries sie ab.
        var user = await UserAsync(host, shows.Id, movies.Id, deleting.Id);
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == removed.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, DateTimeOffset.UtcNow), Ct);
            await db.Libraries.Where(l => l.Id == deleting.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
            // Episode und Staffel erben die Stufe der Serie (EffectiveAgeRating, DATA_MODEL „Altersfreigabe“).
            await db.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 12), Ct);
            await db.Items.Where(i => i.Id == show.Id || i.Id == season.Id || i.Id == episode.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 16), Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateAll();

        // Admin: alles außer entfernten Items und Bibliotheken im Löschen.
        Assert.Equal(["Secret Elsewhere", "Secret Episode", "Secret Movie", "Secret Show"], (await TitlesAsync(host, "secret")).Order());

        Assert.Equal(["Secret Episode", "Secret Movie", "Secret Show"], (await TitlesAsync(host, "secret", user)).Order());

        var kid = await UserAsync(host, shows.Id, movies.Id);
        var patch = await host.SendAsync(HttpMethod.Patch, $"/users/{kid}", new { maxAge = 12 });
        Assert.True(patch.StatusCode == HttpStatusCode.OK, await patch.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["Secret Movie"], await TitlesAsync(host, "secret", kid));
        Assert.Empty(await TitlesAsync(host, "secret episode", kid));

        var nobody = await host.AddUserAsync();
        Assert.Empty(await TitlesAsync(host, "secret", nobody));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Query_length_is_checked_after_trim_and_etag_gives_304(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await AddMovieAsync(host, library.Id, folder, "Up");

        foreach (var query in new[] { "", "u", "  u  ", new string('x', 101) })
        {
            var response = await host.SendAsync(HttpMethod.Get, "/search?q=" + Uri.EscapeDataString(query));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(SearchEndpoints.QueryInvalidCode, await ItemHost.CodeAsync(response));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/search")).StatusCode);
        Assert.Equal(["Up"], await TitlesAsync(host, " up "));
        Assert.Empty(await TitlesAsync(host, new string('x', 100)));

        var first = await host.SendAsync(HttpMethod.Get, "/search?q=up");
        var tag = first.Headers.ETag;
        Assert.NotNull(tag);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/search?q=up");
        request.Headers.Authorization = Snugshelf.Server.Tests.TestAuth.Admin(host.AdminId);
        request.Headers.IfNoneMatch.Add(tag);
        Assert.Equal(HttpStatusCode.NotModified, (await host.Client.SendAsync(request, Ct)).StatusCode);

        var anonymous = await host.Client.GetAsync(new Uri("/api/v1/search?q=up", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Search_has_its_own_rate_limit_with_retry_after()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => s.Configure<RateLimitOptions>(o => o.Search.PermitLimit = 2));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, "/search?q=ab")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, "/search?q=abc")).StatusCode);
        var limited = await host.SendAsync(HttpMethod.Get, "/search?q=abcd");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(ProblemCodes.TooManyRequests, await ItemHost.CodeAsync(limited));
        Assert.NotNull(limited.Headers.RetryAfter);
        // Die übrige API zählt getrennt.
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, "/items")).StatusCode);
    }
}
