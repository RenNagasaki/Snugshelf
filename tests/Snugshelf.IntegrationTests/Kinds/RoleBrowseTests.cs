using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Sync;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Root;
using Snugshelf.Server.Views.Routes.Browse;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;
using static Snugshelf.IntegrationTests.Views.Routes.Browse.HomeViewTests;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Item lists, search with its view rows, the recently added hub, delta sync, playlists, card subtitles and library
/// pages decide by role, flag and capability (D165), shown with the test library types. Both providers.
/// </summary>
public sealed class RoleBrowseTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Shelf(Guid Films, Guid Serien, Guid Schnipsel, Item Film, Item Serie, Item Staffel, Item Folge1, Item Folge2, Item Clip);

    /// <summary>
    /// <c>Arrival</c> (<c>film</c>, added first), the <c>serie</c> <c>Dark</c> with <c>staffel</c> 1 and two <c>folge</c>n
    /// (<c>Dark Matter</c>, <c>Lost</c>) and the <c>schnipsel</c> <c>Dark Ident</c>, every playable with a file.
    /// </summary>
    private static async Task<Shelf> ShelfAsync(ItemHost host, DateTimeOffset? added = null)
    {
        var at = added ?? BrowseSeed.Base;
        var filmFolder = host.Folder("filme");
        var serienFolder = host.Folder("serien");
        var schnipselFolder = host.Folder("schnipsel");
        var films = await host.CreateLibraryAsync("Filme", Films, filmFolder);
        var serien = await host.CreateLibraryAsync("Serien", Serien, serienFolder);
        var schnipsel = await host.CreateLibraryAsync("Schnipsel", Schnipsel, schnipselFolder);
        var film = await host.AddItemAsync(films.Id, Film, "Arrival", file: Path.Combine(filmFolder, "arrival.mkv"));
        var serie = await host.AddItemAsync(serien.Id, TestLibraryTypes.Serie, "Dark");
        var staffel = await host.AddItemAsync(serien.Id, Staffel, "Staffel 1", serie.Id, index: 1);
        var folge1 = await host.AddItemAsync(serien.Id, Folge, "Dark Matter", staffel.Id, Path.Combine(serienFolder, "s1e1.mkv"), 1);
        var folge2 = await host.AddItemAsync(serien.Id, Folge, "Lost", staffel.Id, Path.Combine(serienFolder, "s1e2.mkv"), 2);
        var clip = await host.AddItemAsync(schnipsel.Id, SchnipselKind, "Dark Ident", file: Path.Combine(schnipselFolder, "ident.mkv"));
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == film.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, at.AddDays(-2)), Ct);
            await db.Items.Where(i => i.Id != film.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, at.AddDays(-1)), Ct);
        }
        return new Shelf(films.Id, serien.Id, schnipsel.Id, film, serie, staffel, folge1, folge2, clip);
    }

    private static async Task<Guid[]> IdsAsync(ItemHost host, string url, Guid? userId = null) =>
        [.. (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, url, userId: userId))).Items.Select(i => i.Id)];

    private static async Task<Guid[]> ChildrenAsync(ItemHost host, Guid parentId) =>
        [.. (await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{parentId}/children"))).Select(i => i.Id)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Lists_children_search_and_the_recently_added_hub_take_listed_kinds_by_role(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = new KitUser(await BrowseSeed.UserAsync(host, shelf.Films, shelf.Serien, shelf.Schnipsel), Admin: false);

        Assert.Equal([shelf.Film.Id, shelf.Serie.Id, shelf.Folge1.Id, shelf.Folge2.Id, shelf.Staffel.Id], await IdsAsync(host, "/items"));
        Assert.Equal([shelf.Serie.Id, shelf.Folge1.Id, shelf.Folge2.Id, shelf.Staffel.Id], await IdsAsync(host, $"/items?libraryId={shelf.Serien}"));
        Assert.Equal([shelf.Serie.Id], await IdsAsync(host, "/items?kind=serie"));
        Assert.Equal([shelf.Folge1.Id, shelf.Folge2.Id], await IdsAsync(host, "/items?kind=folge"));
        Assert.Empty(await IdsAsync(host, $"/items?libraryId={shelf.Schnipsel}"));
        Assert.Equal([shelf.Staffel.Id], await ChildrenAsync(host, shelf.Serie.Id));
        Assert.Equal([shelf.Folge1.Id, shelf.Folge2.Id], await ChildrenAsync(host, shelf.Staffel.Id));
        var card = (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={shelf.Films}"))).Items.Single();
        Assert.Equal((Film, "Arrival"), (card.Kind, card.Title));

        var found = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=dark", userId: user.Id));
        Assert.Equal([shelf.Serie.Id], found.Items.Select(i => i.Id));
        Assert.Equal([shelf.Folge1.Id], found.Episodes.Select(i => i.Id));

        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, user.Auth);
        var dark = await kit.GetAsync("search?q=dark", KitCatalogue.Full, user);
        Assert.Equal([SearchViewRoute.FieldSection, "shows", "episodes"], SectionIds(dark));
        Assert.Equal(["Dark"], Titles(Section(dark, "shows")));
        Assert.Equal(["Dark Matter"], Titles(Section(dark, "episodes")));
        var arrival = await kit.GetAsync("search?q=arrival", KitCatalogue.Full, user);
        Assert.Equal([SearchViewRoute.FieldSection, "movies"], SectionIds(arrival));
        Assert.Equal(["Arrival"], Titles(Section(arrival, "movies")));

        var hubs = await HubsAsync(host, user.Id, RecentlyAddedHub.Key);
        Assert.Equal([(shelf.Films, new[] { shelf.Film.Id }), (shelf.Serien, new[] { shelf.Serie.Id })],
            hubs.Select(h => (h.LibraryId, h.Items)).ToList(), new HubComparer());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delta_sync_marks_the_serie_and_its_staffel_when_a_folge_changes(DatabaseKind kind)
    {
        var time = new FakeTimeProvider(SyncRig.Start);
        await using var host = await StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(time));
        var shelf = await ShelfAsync(host);
        var user = await BrowseSeed.UserAsync(host, shelf.Films, shelf.Serien);
        time.Advance(TimeSpan.FromMinutes(2));
        var since = await SyncPointAsync(host, user);
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/items/{shelf.Folge2.Id}/state", new { watched = true }, user)).StatusCode);

        var delta = await IdsAsync(host, "/items?limit=500&updatedSince=" + Uri.EscapeDataString(SyncRig.Format(since)), user);
        Assert.Equal(new[] { shelf.Serie.Id, shelf.Staffel.Id, shelf.Folge2.Id }.Order(), delta.Order());
        var children = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get,
            $"/items/{shelf.Staffel.Id}/children?updatedSince={Uri.EscapeDataString(SyncRig.Format(since))}", userId: user));
        Assert.Equal([shelf.Folge2.Id], children.Select(c => c.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_playlist_expands_a_staffel_to_its_folgen_and_refuses_a_schnipsel(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await BrowseSeed.UserAsync(host, shelf.Films, shelf.Serien, shelf.Schnipsel);

        var created = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Abend", itemIds = new[] { shelf.Film.Id, shelf.Staffel.Id } }, user), HttpStatusCode.Created);
        Assert.Equal([shelf.Film.Id, shelf.Folge1.Id, shelf.Folge2.Id], created.Entries.Select(e => e.Item.Id));

        var refused = await host.SendAsync(HttpMethod.Post, $"/playlists/{created.Id}/items", new { itemIds = new[] { shelf.Clip.Id } }, user);
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        var after = await host.ReadAsync<PlaylistView>(await host.SendAsync(HttpMethod.Get, $"/playlists/{created.Id}", userId: user));
        Assert.Equal([shelf.Film.Id, shelf.Folge1.Id, shelf.Folge2.Id], after.Entries.Select(e => e.Item.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_folge_card_carries_the_episode_code_and_a_film_card_year_and_runtime(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var shelf = await ShelfAsync(host);
        var user = await BrowseSeed.UserAsync(host, shelf.Films, shelf.Serien);
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == shelf.Film.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Year, 2016).SetProperty(i => i.Runtime, TimeSpan.FromMinutes(116)), Ct);
            await db.Items.Where(i => i.Id == shelf.Folge2.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Runtime, TimeSpan.FromMinutes(54)).SetProperty(i => i.ParentIndexNumber, 1), Ct);
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = shelf.Folge2.Id, PositionTicks = TimeSpan.FromMinutes(23).Ticks });
            await db.SaveChangesAsync(Ct);
        }
        var auth = TestAuth.User(user);
        var catalogue = await RegisterAsync(host.Client, auth, storePolicy: null);

        var folgen = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{shelf.Staffel.Id}/children", auth, catalogue, "de"));
        var folge = folgen.AsArray().Single(c => c!["id"]!.GetValue<Guid>() == shelf.Folge2.Id)!;
        Assert.Equal("S1 E2 · noch 31 Min.", folge["labels"]!["subtitle"]!.GetValue<string>());
        var films = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items?libraryId={shelf.Films}", auth, catalogue, "en"));
        Assert.Equal("2016 · 1 hr 56 min", films["items"]![0]!["labels"]!["subtitle"]!.GetValue<string>());
        var serie = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, $"/items/{shelf.Serie.Id}", auth, catalogue, "de"));
        Assert.Null(serie["labels"]!["subtitle"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Youtube_and_the_listed_test_types_have_pages_a_schnipsel_library_has_none(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres, AddTo);
        var host = scene.Host;
        var films = await host.CreateLibraryAsync("Testfilme", Films, host.Folder("filme"));
        var serien = await host.CreateLibraryAsync("Testserien", Serien, host.Folder("serien"));
        var schnipsel = await host.CreateLibraryAsync("Testschnipsel", Schnipsel, host.Folder("schnipsel"));
        var youtube = await host.ReadAsync<Server.Libraries.LibraryView>(await host.SendAsync(HttpMethod.Post, "/libraries",
            new { name = "YouTube", type = AddonFixtures.YouTubeType, folders = Array.Empty<string>() }), HttpStatusCode.Created);

        var root = await scene.Kit.GetAsync(RootViewRoute.Route, KitCatalogue.Full, scene.Admin);
        var libraries = NavigationKeys(root).Where(k => k.StartsWith("library:", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { scene.MoviesId, scene.HiddenId, films.Id, serien.Id, youtube.Id }.Select(id => $"library:{id}").Order(StringComparer.Ordinal),
            libraries.Order(StringComparer.Ordinal));

        Assert.Equal(["link"], SectionIds(await scene.Kit.GetAsync($"library/{youtube.Id}", KitCatalogue.Full, scene.Admin)));
        using (var filmPage = await scene.Kit.SendAsync($"library/{films.Id}", KitCatalogue.Full, scene.Admin.Auth))
            Assert.Equal(HttpStatusCode.OK, filmPage.StatusCode);
        using var schnipselPage = await scene.Kit.SendAsync($"library/{schnipsel.Id}", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.NotFound, schnipselPage.StatusCode);
    }

    private static IReadOnlyList<string> NavigationKeys(JsonObject document) =>
        [.. document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == RootViewRoute.NavigationSection)!["block"]!["children"]!.AsArray()
            .Select(b => b!["props"]!["key"]!.GetValue<string>())];

    private static List<string> Titles(JsonObject section) =>
        [.. section["data"]!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>())];

    private static async Task<DateTimeOffset> SyncPointAsync(ItemHost host, Guid userId)
    {
        var response = await host.SendAsync(HttpMethod.Get, "/items?limit=500", userId: userId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return DateTimeOffset.Parse(response.Headers.GetValues(ItemEndpoints.SyncPointHeader).Single(), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal);
    }

    private static async Task<List<(Guid LibraryId, Guid[] Items)>> HubsAsync(ItemHost host, Guid userId, string key)
    {
        var response = await host.SendAsync(HttpMethod.Get, "/home", userId: userId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return [.. JsonNode.Parse(body)!["hubs"]!.AsArray().Where(h => h!["key"]!.GetValue<string>() == key)
            .Select(h => (h!["libraryId"]!.GetValue<Guid>(), h["items"]!.AsArray().Select(c => c!["id"]!.GetValue<Guid>()).ToArray()))];
    }

    private sealed class HubComparer : IEqualityComparer<(Guid LibraryId, Guid[] Items)>
    {
        public bool Equals((Guid LibraryId, Guid[] Items) x, (Guid LibraryId, Guid[] Items) y) => x.LibraryId == y.LibraryId && x.Items.SequenceEqual(y.Items);

        public int GetHashCode((Guid LibraryId, Guid[] Items) obj) => obj.LibraryId.GetHashCode();
    }
}
