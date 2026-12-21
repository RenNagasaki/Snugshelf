using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Admin;

/// <summary>
/// <c>GET /admin/content</c> (D155 (8)): movies and shows per library with match state, TMDB id and signed poster; search,
/// unmatched filter, sorts and page-number paging. On both providers.
/// </summary>
public sealed class AdminContentTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AdminContentPage> ListAsync(ItemHost host, string query) =>
        await host.ReadAsync<AdminContentPage>(await host.SendAsync(HttpMethod.Get, "/admin/content?" + query));

    private static async Task IdsAsync(ItemHost host, Guid itemId, params (string Provider, string Value)[] ids)
    {
        await using var db = await host.ContextAsync();
        foreach (var (provider, value) in ids)
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = provider, Value = value });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task LockIdsAsync(ItemHost host, Guid itemId)
    {
        await using var db = await host.ContextAsync();
        var item = await db.Items.SingleAsync(i => i.Id == itemId, Ct);
        item.LockedFields = LockedFields.Write([LockedFields.Title, LockedFields.ExternalIds]);
        await db.SaveChangesAsync(Ct);
    }

    private sealed record Seeded(Guid Movies, Guid Other, Item Alpha, Item Bravo, Item Charlie, Item Delta, Item Show);

    /// <summary>
    /// Alpha (1999, tmdb 603, matched, poster), Bravo (no year, imdb only, fix-matched), Charlie (2005, no id), Delta (2001, tmdb
    /// 99, title locked but ids not), a show Echo with a season and an episode (tmdb 1399), a removed movie and a movie in a
    /// second library.
    /// </summary>
    private static async Task<Seeded> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Shows, host.Folder("other"));
        var t = BrowseSeed.Base;
        var seeded = await BrowseSeed.AddAsync(host, movies.Id,
            new SeedItem("Alpha", Year: 1999, AddedAt: t.AddDays(3)),
            new SeedItem("Bravo", AddedAt: t.AddDays(1)),
            new SeedItem("Charlie Amélie", Year: 2005, AddedAt: t.AddDays(4)),
            new SeedItem("Delta", Year: 2001, AddedAt: t.AddDays(2)),
            new SeedItem("Gone", Year: 2000, RemovedAt: t));
        var (alpha, bravo, charlie, delta) = (seeded[0], seeded[1], seeded[2], seeded[3]);
        var show = (await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Echo", VideoKinds.Show, Year: 2011, AddedAt: t)))[0];
        var season = (await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        await BrowseSeed.AddAsync(host, other.Id, new SeedItem("Pilot", VideoKinds.Episode, ParentId: season.Id, Index: 1));
        await IdsAsync(host, alpha.Id, ("tmdb", "603"), ("imdb", "tt0133093"));
        await IdsAsync(host, bravo.Id, ("imdb", "tt0000001"));
        await IdsAsync(host, delta.Id, ("tmdb", "99"));
        await IdsAsync(host, show.Id, ("tmdb", "1399"));
        await IdsAsync(host, charlie.Id, ("youtube", "abc"));
        await LockIdsAsync(host, bravo.Id);
        await using (var db = await host.ContextAsync())
        {
            var item = await db.Items.SingleAsync(i => i.Id == delta.Id, Ct);
            item.LockedFields = LockedFields.Write([LockedFields.Title]);
            db.ItemImages.Add(new ItemImage { ItemId = alpha.Id, Kind = ImageKind.Poster, Path = "posters/alpha.jpg" });
            db.ItemImages.Add(new ItemImage { ItemId = alpha.Id, Kind = ImageKind.Backdrop, Path = "backdrops/alpha.jpg" });
            await db.SaveChangesAsync(Ct);
        }
        return new Seeded(movies.Id, other.Id, alpha, bravo, charlie, delta, show);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_lists_its_movies_with_match_state_tmdb_id_and_poster_and_without_removed_or_foreign_items(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        var page = await ListAsync(host, $"libraryId={s.Movies}");

        Assert.Equal((4, 1, 50), (page.Total, page.Page, page.PageSize));
        Assert.Equal(
            [
                ("Alpha", 1999, AdminMatchState.Matched, "603"),
                ("Bravo", (int?)null, AdminMatchState.Manual, (string?)null),
                ("Charlie Amélie", 2005, AdminMatchState.Unmatched, null),
                ("Delta", 2001, AdminMatchState.Matched, "99"),
            ],
            page.Items.Select(r => (r.Title, r.Year, r.MatchState, r.CatalogueId?.Key)));
        var alpha = page.Items[0];
        Assert.Equal((s.Alpha.Id, s.Movies, VideoKinds.Movie, BrowseSeed.Base.AddDays(3)), (alpha.Id, alpha.LibraryId, alpha.Kind, alpha.AddedAt));
        Assert.Equal(ImageKind.Poster, alpha.Poster!.Kind);
        Assert.Matches(@"^api/v1/images/[0-9a-f-]{36}\?st=.+$", alpha.Poster.Url);
        Assert.All(page.Items.Skip(1), r => Assert.Null(r.Poster));

        // Without a library: every library, top-level movies and shows only (no season, no episode).
        var all = await ListAsync(host, "");
        Assert.Equal(["Alpha", "Bravo", "Charlie Amélie", "Delta", "Echo"], all.Items.Select(r => r.Title));
        Assert.Equal((VideoKinds.Show, AdminMatchState.Matched, "1399"), (all.Items[4].Kind, all.Items[4].MatchState, all.Items[4].CatalogueId?.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Search_unmatched_filter_and_paging_narrow_the_rows_and_total(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        Assert.Equal(["Charlie Amélie"], (await ListAsync(host, $"libraryId={s.Movies}&query=%20AMELIE%20")).Items.Select(r => r.Title));
        Assert.Empty((await ListAsync(host, $"libraryId={s.Movies}&query=Echo")).Items);
        var unmatched = await ListAsync(host, $"libraryId={s.Movies}&unmatched=true");
        Assert.Equal((1, "Charlie Amélie"), (unmatched.Total, unmatched.Items.Single().Title));

        var second = await ListAsync(host, $"libraryId={s.Movies}&page=2&pageSize=3");
        Assert.Equal((4, 2, 3), (second.Total, second.Page, second.PageSize));
        Assert.Equal(["Delta"], second.Items.Select(r => r.Title));
        var beyond = await ListAsync(host, $"libraryId={s.Movies}&page=9&pageSize=3");
        Assert.Equal((4, 0), (beyond.Total, beyond.Items.Count));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_sort_orders_both_directions_with_missing_values_last(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        async Task<string[]> TitlesAsync(string sort, bool desc) =>
            [.. (await ListAsync(host, $"libraryId={s.Movies}&sort={sort}&desc={(desc ? "true" : "false")}")).Items.Select(r => r.Title[..1])];

        Assert.Equal(["A", "D", "C", "B"], await TitlesAsync("year", false));
        Assert.Equal(["C", "D", "A", "B"], await TitlesAsync("year", true));
        Assert.Equal(["C", "A", "D", "B"], await TitlesAsync("matchState", false));
        Assert.Equal(["B", "A", "D", "C"], await TitlesAsync("matchState", true));
        // 99 before 603: by number, not by text; rows without a TMDB id last.
        Assert.Equal(["D", "A", "B", "C"], await TitlesAsync("catalogueId", false));
        var raw = await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={s.Movies}&sort=catalogueId");
        using (var page = System.Text.Json.JsonDocument.Parse(await raw.Content.ReadAsStringAsync(Ct)))
        {
            Assert.Equal(["tmdb:99", "tmdb:603", null, null],
                page.RootElement.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("catalogueId").GetString()));
        }
        Assert.Equal(["A", "D", "B", "C"], await TitlesAsync("catalogueId", true));
        Assert.Equal(["B", "D", "A", "C"], await TitlesAsync("addedAt", false));
        Assert.Equal(["C", "A", "D", "B"], await TitlesAsync("addedAt", true));
        Assert.Equal(["D", "C", "B", "A"], await TitlesAsync("title", true));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_catalogue_id_sort_follows_the_registry_order_of_the_shown_catalogue_id(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var seeded = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Both"), new SeedItem("Tmdb only"));
        await IdsAsync(host, seeded[0].Id, ("tmdb", "5"), ("bookdb", "zzz"));
        await IdsAsync(host, seeded[1].Id, ("tmdb", "7"));

        using var page = System.Text.Json.JsonDocument.Parse(
            await (await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={movies.Id}&sort=catalogueId")).Content.ReadAsStringAsync(Ct));

        Assert.Equal([("Both", "tmdb:5"), ("Tmdb only", "tmdb:7")],
            page.RootElement.GetProperty("items").EnumerateArray().Select(r => (r.GetProperty("title").GetString(), r.GetProperty("catalogueId").GetString())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_input_unknown_libraries_and_non_admins_are_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        foreach (var query in new[] { "page=0", "pageSize=0", "pageSize=201", "sort=rating", "sort=1", "sort=tmdbId", "query=" + new string('x', 201) })
        {
            var response = await host.SendAsync(HttpMethod.Get, "/admin/content?" + query);
            Assert.Equal((HttpStatusCode.BadRequest, "item.field_invalid"), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var unknown = await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={Guid.NewGuid()}");
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        Assert.Equal(200, (await ListAsync(host, "pageSize=200")).PageSize);

        var user = await BrowseSeed.UserAsync(host, s.Movies);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={s.Movies}", userId: user)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_fix_match_turns_an_unmatched_row_into_a_manual_one(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var s = await SeedAsync(host);

        var accepted = await host.SendAsync(HttpMethod.Post, $"/items/{s.Charlie.Id}/match", new { provider = "tmdb", value = "194" });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        var row = (await ListAsync(host, $"libraryId={s.Movies}&query=amelie")).Items.Single();
        Assert.Equal((AdminMatchState.Manual, "194"), (row.MatchState, row.CatalogueId?.Key));
        Assert.Equal(0, (await ListAsync(host, $"libraryId={s.Movies}&unmatched=true")).Total);
    }
}
