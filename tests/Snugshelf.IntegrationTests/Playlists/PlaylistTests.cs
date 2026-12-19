using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Playlists;

namespace Snugshelf.IntegrationTests.Playlists;

/// <summary>
/// <c>/playlists</c> (D123): Auflösen von Serie und Staffel, keine Doppelten, Grenze 1.000, Umsortieren, Umbenennen mit
/// Version, nur eigene Playlists, unsichtbare Einträge beim Lesen, harte Löschung, Zusammenführen, Löschen eines Users,
/// Export. Auf beiden Providern.
/// </summary>
public sealed class PlaylistTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Shelf(Guid MovieLibrary, Guid ShowLibrary, Item MovieA, Item MovieB, Item Show, Item S1, Item S1E1, Item S1E2, Item S2E1,
        Item Special);

    /// <summary>
    /// Filme A und B, eine Serie mit Staffel 2 (eine Folge), Staffel 1 (Folge 2, Folge 1, Folge 3 ohne Datei, in dieser
    /// Reihenfolge angelegt) und Specials (Staffel 0) mit einer Folge.
    /// </summary>
    private static async Task<Shelf> ShelfAsync(ItemHost host)
    {
        var movies = host.Folder("movies");
        var shows = host.Folder("shows");
        var movieLibrary = await host.CreateLibraryAsync("Movies", ItemHost.Movies, movies);
        var showLibrary = await host.CreateLibraryAsync("Shows", ItemHost.Shows, shows);
        var a = await host.AddItemAsync(movieLibrary.Id, VideoKinds.Movie, "A", file: Path.Combine(movies, "a.mkv"));
        var b = await host.AddItemAsync(movieLibrary.Id, VideoKinds.Movie, "B", file: Path.Combine(movies, "b.mkv"));
        var show = await host.AddItemAsync(showLibrary.Id, VideoKinds.Show, "Show");
        var s2 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Season, "S2", show.Id, index: 2);
        var s0 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Season, "Specials", show.Id, index: 0);
        var s1 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Season, "S1", show.Id, index: 1);
        var s2e1 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "S2E1", s2.Id, Path.Combine(shows, "s2e1.mkv"), 1);
        var special = await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "S0E1", s0.Id, Path.Combine(shows, "s0e1.mkv"), 1);
        var s1e2 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "S1E2", s1.Id, Path.Combine(shows, "s1e2.mkv"), 2);
        var s1e1 = await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "S1E1", s1.Id, Path.Combine(shows, "s1e1.mkv"), 1);
        await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "S1E3", s1.Id, index: 3);
        return new Shelf(movieLibrary.Id, showLibrary.Id, a, b, show, s1, s1e1, s1e2, s2e1, special);
    }

    private static async Task<Guid> UserAsync(ItemHost host, Shelf shelf, object? restrictions = null)
    {
        var user = await BrowseSeed.UserAsync(host, shelf.MovieLibrary, shelf.ShowLibrary);
        if (restrictions is not null)
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", restrictions)).StatusCode);
        return user;
    }

    private static async Task<PlaylistView> CreateAsync(ItemHost host, Guid user, string name, params Guid[] itemIds) =>
        await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Post, "/playlists", new { name, itemIds }, user), HttpStatusCode.Created);

    private static async Task<PlaylistView> GetAsync(ItemHost host, Guid user, Guid id) =>
        await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Get, $"/playlists/{id}", userId: user));

    private static List<string> Titles(PlaylistView playlist) => [.. playlist.Entries.Select(e => e.Item.Title)];

    private static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shows_and_seasons_expand_to_episodes_with_a_file_in_order_and_duplicates_are_skipped(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await UserAsync(host, shelf);

        var created = await CreateAsync(host, user, "  Abend  ", shelf.MovieA.Id, shelf.S1E2.Id, shelf.Show.Id, shelf.MovieA.Id);

        Assert.Equal("Abend", created.Name);
        Assert.Equal(["A", "S1E2", "S1E1", "S2E1", "S0E1"], Titles(created));
        Assert.Equal(created.Entries.Select(e => e.Item.Id), (await GetAsync(host, user, created.Id)).Entries.Select(e => e.Item.Id));

        var added = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Post, $"/playlists/{created.Id}/items",
            new { itemIds = new[] { shelf.S1.Id, shelf.MovieB.Id, shelf.MovieA.Id } }, user));
        Assert.Equal(["A", "S1E2", "S1E1", "S2E1", "S0E1", "B"], Titles(added));

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/playlists/{created.Id}/items",
            new { itemIds = new[] { shelf.MovieB.Id, Guid.CreateVersion7() } }, user)));
        Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.RequestInvalidCode), await ProblemAsync(host.SendAsync(HttpMethod.Post,
            $"/playlists/{created.Id}/items", new { }, user)));
        Assert.Equal(6, (await GetAsync(host, user, created.Id)).Entries.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_playlist_holds_at_most_a_thousand_entries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movies = await BrowseSeed.AddAsync(host, library.Id, [.. Enumerable.Range(0, Playlist.MaxEntries + 1).Select(n => new SeedItem($"M{n:0000}"))]);
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var ids = movies.Select(m => m.Id).ToList();

        Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.TooLargeCode), await ProblemAsync(host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Alle", itemIds = ids }, user)));
        var playlist = await CreateAsync(host, user, "Fast alle", [.. ids.Take(Playlist.MaxEntries - 1)]);
        Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.TooLargeCode), await ProblemAsync(host.SendAsync(HttpMethod.Post,
            $"/playlists/{playlist.Id}/items", new { itemIds = ids.Skip(Playlist.MaxEntries - 1) }, user)));

        // Schon vorhandene zählen nicht doppelt: genau bis zur Grenze geht.
        var full = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Post, $"/playlists/{playlist.Id}/items",
            new { itemIds = new[] { ids[0], ids[Playlist.MaxEntries - 1] } }, user));
        Assert.Equal(Playlist.MaxEntries, full.Entries.Count);
        Assert.Equal("M0999", full.Entries[^1].Item.Title);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reorder_needs_exactly_the_visible_entries_and_hidden_ones_keep_their_place(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movies = await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("A", AgeRating: 0), new SeedItem("B", AgeRating: 18), new SeedItem("C", AgeRating: 0), new SeedItem("D", AgeRating: 0));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var playlist = await CreateAsync(host, user, "Liste", [.. movies.Select(m => m.Id)]);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxAge = 12 })).StatusCode);

        var visible = await GetAsync(host, user, playlist.Id);
        Assert.Equal(["A", "C", "D"], Titles(visible));
        var entry = visible.Entries.ToDictionary(e => e.Item.Title, e => e.EntryId);
        var hiddenEntry = playlist.Entries.Single(e => e.Item.Title == "B").EntryId;

        foreach (var invalid in new[]
        {
            new[] { entry["D"], entry["A"] },
            new[] { entry["D"], entry["A"], entry["C"], hiddenEntry },
            new[] { entry["D"], entry["A"], entry["A"] },
            new[] { entry["D"], entry["A"], Guid.CreateVersion7() },
        })
        {
            Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.OrderInvalidCode), await ProblemAsync(host.SendAsync(HttpMethod.Put,
                $"/playlists/{playlist.Id}/order", new { entryIds = invalid }, user)));
        }

        var reordered = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Put, $"/playlists/{playlist.Id}/order",
            new { entryIds = new[] { entry["D"], entry["A"], entry["C"] } }, user));
        Assert.Equal(["D", "A", "C"], Titles(reordered));

        // Wieder sichtbar: B steht weiter an zweiter Stelle.
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { clearMaxAge = true })).StatusCode);
        Assert.Equal(["D", "B", "A", "C"], Titles(await GetAsync(host, user, playlist.Id)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/playlists/{playlist.Id}/items/{entry["A"]}", userId: user)).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, PlaylistService.EntryNotFoundCode), await ProblemAsync(host.SendAsync(HttpMethod.Delete,
            $"/playlists/{playlist.Id}/items/{entry["A"]}", userId: user)));
        Assert.Equal(["D", "B", "C"], Titles(await GetAsync(host, user, playlist.Id)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rename_checks_name_and_version(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var playlist = await CreateAsync(host, user, "Alt");

        var renamed = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Put, $"/playlists/{playlist.Id}",
            new { name = "Neu", version = playlist.Version }, user));
        Assert.Equal("Neu", renamed.Name);
        Assert.Equal(playlist.Version + 1, renamed.Version);

        Assert.Equal((HttpStatusCode.Conflict, PlaylistService.ConflictCode), await ProblemAsync(host.SendAsync(HttpMethod.Put,
            $"/playlists/{playlist.Id}", new { name = "Später", version = playlist.Version }, user)));
        foreach (var name in new[] { "   ", new string('x', Playlist.MaxNameLength + 1) })
        {
            Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.RequestInvalidCode), await ProblemAsync(host.SendAsync(HttpMethod.Put,
                $"/playlists/{playlist.Id}", new { name, version = renamed.Version }, user)));
        }
        Assert.Equal((HttpStatusCode.BadRequest, PlaylistService.RequestInvalidCode), await ProblemAsync(host.SendAsync(HttpMethod.Post,
            "/playlists", new { name = "" }, user)));
        var exact = new string('x', Playlist.MaxNameLength);
        Assert.Equal(exact, (await CreateAsync(host, user, exact)).Name);
        Assert.Equal("Neu", (await GetAsync(host, user, playlist.Id)).Name);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playlists_of_other_users_do_not_exist(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var owner = await UserAsync(host, shelf);
        var other = await UserAsync(host, shelf);
        var playlist = await CreateAsync(host, owner, "Privat", shelf.MovieA.Id);
        var entryId = playlist.Entries[0].EntryId;

        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"/playlists/{playlist.Id}", null),
            (HttpMethod.Put, $"/playlists/{playlist.Id}", new { name = "Meins", version = playlist.Version }),
            (HttpMethod.Post, $"/playlists/{playlist.Id}/items", new { itemIds = new[] { shelf.MovieB.Id } }),
            (HttpMethod.Put, $"/playlists/{playlist.Id}/order", new { entryIds = new[] { entryId } }),
            (HttpMethod.Delete, $"/playlists/{playlist.Id}/items/{entryId}", null),
            (HttpMethod.Delete, $"/playlists/{playlist.Id}", null),
            (HttpMethod.Get, $"/playlists/{Guid.CreateVersion7()}", null),
        })
        {
            Assert.Equal((HttpStatusCode.NotFound, PlaylistService.NotFoundCode), await ProblemAsync(host.SendAsync(method, url, body, other)));
        }
        // Auch ein Admin sieht fremde Playlists nicht.
        Assert.Equal((HttpStatusCode.NotFound, PlaylistService.NotFoundCode), await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/playlists/{playlist.Id}")));

        Assert.Empty(await host.ReadAsync<List<PlaylistSummary>>(await host.SendAsync(HttpMethod.Get, "/playlists", userId: other)));
        var own = Assert.Single(await host.ReadAsync<List<PlaylistSummary>>(await host.SendAsync(HttpMethod.Get, "/playlists", userId: owner)));
        Assert.Equal(("Privat", 1), (own.Name, own.EntryCount));
        Assert.Equal(["A"], Titles(await GetAsync(host, owner, playlist.Id)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/playlists/{playlist.Id}", userId: owner)).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, PlaylistService.NotFoundCode), await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/playlists/{playlist.Id}", userId: owner)));
        await using var db = await host.ContextAsync();
        Assert.False(await db.PlaylistEntries.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Hidden_entries_are_left_out_on_read_but_kept(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await UserAsync(host, shelf);
        var playlist = await CreateAsync(host, user, "Gemischt", shelf.MovieA.Id, shelf.S1E1.Id, shelf.MovieB.Id);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { shelf.MovieLibrary } })).StatusCode);

        Assert.Equal(["A", "B"], Titles(await GetAsync(host, user, playlist.Id)));
        Assert.Equal(2, Assert.Single(await host.ReadAsync<List<PlaylistSummary>>(await host.SendAsync(HttpMethod.Get, "/playlists", userId: user))).EntryCount);
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/playlists/{playlist.Id}/items",
            new { itemIds = new[] { shelf.S1E2.Id } }, user)));
        await using var db = await host.ContextAsync();
        Assert.Equal(3, await db.PlaylistEntries.CountAsync(e => e.PlaylistId == playlist.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purging_an_item_removes_its_entries_and_keeps_the_playlist(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await UserAsync(host, shelf);
        var playlist = await CreateAsync(host, user, "Liste", shelf.MovieA.Id, shelf.MovieB.Id);
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == shelf.MovieA.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, DateTimeOffset.UtcNow), Ct);

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().PurgeItemAsync(shelf.MovieA.Id, host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["playlists.entries"]);
        await using var check = await host.ContextAsync();
        Assert.Equal([shelf.MovieB.Id], await check.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).Select(e => e.ItemId).ToListAsync(Ct));
        Assert.Equal(["B"], Titles(await GetAsync(host, user, playlist.Id)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_entries_and_drops_the_later_duplicate(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await UserAsync(host, shelf);
        var from = shelf.MovieA;
        var into = shelf.MovieB;
        var both = await CreateAsync(host, user, "Beide", shelf.S1E1.Id, from.Id, shelf.S2E1.Id, into.Id);
        var intoFirst = await CreateAsync(host, user, "Ziel zuerst", into.Id, from.Id);
        var onlyFrom = await CreateAsync(host, user, "Nur Quelle", shelf.S1E1.Id, from.Id);

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        Assert.Contains(participants, p => p.Module == "playlists");
        var merge = new ItemMerge(shelf.MovieLibrary, [new ItemMergePair(from.Id, into.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == from.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["S1E1", "B", "S2E1"], Titles(await GetAsync(host, user, both.Id)));
        Assert.Equal(["B"], Titles(await GetAsync(host, user, intoFirst.Id)));
        Assert.Equal(["S1E1", "B"], Titles(await GetAsync(host, user, onlyFrom.Id)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Export_lists_playlists_only_in_full_scope_and_deleting_the_user_removes_them(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await UserAsync(host, shelf);
        var keep = await UserAsync(host, shelf);
        await CreateAsync(host, user, "Weg", shelf.MovieB.Id, shelf.MovieA.Id);
        var kept = await CreateAsync(host, keep, "Bleibt", shelf.MovieA.Id);

        var history = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        var full = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.False(history.ContainsKey("playlists"));
        var exported = Assert.Single(full["playlists"]!.AsArray())!;
        Assert.Equal("Weg", exported["name"]!.GetValue<string>());
        Assert.Equal([shelf.MovieB.Id.ToString("D"), shelf.MovieA.Id.ToString("D")],
            exported["entries"]!.AsArray().Select(e => e!["itemId"]!.GetValue<string>()));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false")).StatusCode);

        await using var db = await host.ContextAsync();
        Assert.Equal([kept.Id], await db.Playlists.Select(p => p.Id).ToListAsync(Ct));
        Assert.Equal([shelf.MovieA.Id], await db.PlaylistEntries.Select(e => e.ItemId).ToListAsync(Ct));
    }
}
