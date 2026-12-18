using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Besetzung mit Fotos, Credits der Episoden, Personensuche und Personenseite (D124). Auf beiden Providern.
/// </summary>
public sealed class CastTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ShowJson = """
        {"id":1399,"name":"Game of Thrones","credits":{"cast":[
          {"id":2,"name":"Kit Harington","character":"Jon Snow","order":1},
          {"id":1,"name":"Emilia Clarke","character":"Daenerys","order":0,"profile_path":"/emilia.jpg"}],"crew":[]}}
        """;

    private const string SeasonJson = """
        {"name":"Season 1","episodes":[{"id":63056,"episode_number":1,"name":"Winter Is Coming",
          "guest_stars":[{"id":2,"name":"Kit Harington","character":"Jon Snow","order":0},
                         {"id":3,"name":"Sean Bean","character":"Ned Stark","order":1,"profile_path":"/sean.jpg"}],
          "crew":[{"id":4,"name":"Tim Van Patten","job":"Director"},{"id":5,"name":"Someone","job":"Gaffer"}]}]}
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episode_lists_the_show_cast_then_new_guest_stars_then_its_crew_with_photos(DatabaseKind kind)
    {
        var photo = FakeWeb.Png(10, 15, SKColors.Green);
        var web = new FakeWeb().Json("/3/tv/1399", ShowJson).Json("/3/tv/1399/season/1", SeasonJson).Bytes("/t/p/h632/emilia.jpg", photo);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (library, show, episode) = await ShowAsync(host);
        await host.RefreshItemAsync(show.Id);
        var user = await BrowseSeed.UserAsync(host, library.Id);

        var showView = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}", userId: user));
        Assert.Equal([("Emilia Clarke", CreditKind.Actor, "Daenerys"), ("Kit Harington", CreditKind.Actor, "Jon Snow")],
            showView.Credits!.Select(c => (c.Name, c.Kind, c.Role)));

        var episodeView = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user));
        var credits = episodeView.Credits!;
        Assert.Equal(
            [("Emilia Clarke", CreditKind.Actor), ("Kit Harington", CreditKind.Actor), ("Sean Bean", CreditKind.Actor), ("Tim Van Patten", CreditKind.Director)],
            credits.Select(c => (c.Name, c.Kind)));
        Assert.Equal(showView.Credits![1].PersonId, credits[1].PersonId);
        Assert.StartsWith($"api/v1/people/{credits[0].PersonId}/photo?st=", credits[0].PhotoUrl, StringComparison.Ordinal);
        Assert.StartsWith($"api/v1/people/{credits[2].PersonId}/photo?st=", credits[2].PhotoUrl, StringComparison.Ordinal);
        Assert.Null(credits[1].PhotoUrl);
        Assert.Null(credits[3].PhotoUrl);

        // Ein User (kein Admin) lädt das Foto über Snugshelf, nur mit dem Token aus der URL.
        var response = await host.Client.GetAsync("/" + credits[0].PhotoUrl + "&format=jpeg", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var decoded = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Ct)))
            Assert.Equal((10, 15), (decoded.Width, decoded.Height));
        // A photo token opens only the photo of the person it was signed for.
        var other = await host.Client.GetAsync("/" + credits[0].PhotoUrl!.Replace(credits[0].PersonId.ToString(), credits[2].PersonId.ToString(), StringComparison.Ordinal), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_updates_the_photo_of_a_person(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/tv/1399", ShowJson).Json("/3/tv/1399/season/1", SeasonJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (_, show, _) = await ShowAsync(host);
        await host.RefreshItemAsync(show.Id);
        web.Json("/3/tv/1399", ShowJson.Replace("/emilia.jpg", "/emilia2.jpg", StringComparison.Ordinal)
            .Replace("\"order\":1}", "\"order\":1,\"profile_path\":\"/kit.jpg\"}", StringComparison.Ordinal));
        await host.RefreshItemAsync(show.Id);

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}"));
        Assert.StartsWith($"api/v1/people/{view.Credits![0].PersonId}/photo?st=", view.Credits![0].PhotoUrl, StringComparison.Ordinal);
        Assert.StartsWith($"api/v1/people/{view.Credits![1].PersonId}/photo?st=", view.Credits![1].PhotoUrl, StringComparison.Ordinal);
        await using var db = await host.ContextAsync();
        var paths = await db.People.Where(p => p.ProviderKey == "1" || p.ProviderKey == "2").OrderBy(p => p.ProviderKey).Select(p => p.ProfilePath).ToListAsync(Ct);
        Assert.Equal(["/emilia2.jpg", "/kit.jpg"], paths);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Search_returns_movies_and_shows_episodes_and_people_apart_by_visibility(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = await SeedAsync(host);

        var result = await SearchAsync(host, "keanu", seed.User);
        Assert.Equal([(VideoKinds.Movie, "Keanu"), (VideoKinds.Show, "Keanus World")], result.Items.Select(i => (i.Kind, i.Title)).Order());
        Assert.Equal(["Keanu Returns"], result.Episodes.Select(i => i.Title));
        var person = Assert.Single(result.People);
        Assert.Equal((seed.Reeves, "Keanu Reeves", 2), (person.Id, person.Name, person.ItemCount));
        Assert.Null(person.PhotoUrl);

        // Der Admin sieht auch die verborgene Bibliothek: John Wick zählt mit, „Keanu Hidden“ erscheint.
        var admin = await SearchAsync(host, "keanu");
        Assert.Equal([("Keanu Reeves", 3), ("Keanu Hidden", 1)], admin.People.Select(p => (p.Name, p.ItemCount)));
        Assert.StartsWith($"api/v1/people/{seed.Hidden}/photo?st=", admin.People[1].PhotoUrl, StringComparison.Ordinal);

        // Jedes Wort ist Präfix eines Wortes im Namen, Reihenfolge und Akzente egal; mitten im Wort zählt nicht.
        Assert.Equal(["Keanu Reeves"], (await SearchAsync(host, "rééves ke", seed.User)).People.Select(p => p.Name));
        Assert.Empty((await SearchAsync(host, "eanu", seed.User)).People);
        // Nur Regie, keine Rolle: kein Treffer.
        Assert.Empty((await SearchAsync(host, "director", seed.User)).People);

        var limited = await SearchAsync(host, "keanu", limit: 1);
        Assert.Equal((1, 1, 1), (limited.Items.Count, limited.Episodes.Count, limited.People.Count));
        Assert.Equal("Keanu Reeves", limited.People[0].Name);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Person_page_lists_visible_movies_and_shows_newest_first(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = await SeedAsync(host);

        var page = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{seed.Reeves}", userId: seed.User));
        Assert.Equal((seed.Reeves, "Keanu Reeves"), (page.Id, page.Name));
        Assert.Equal(["Keanus World", "Speed"], page.Items.Select(i => i.Title));

        var admin = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{seed.Reeves}"));
        Assert.Equal(["Keanus World", "John Wick", "Speed"], admin.Items.Select(i => i.Title));

        // D149: directing and writing count for the page (not for the search), one entry per item, an episode for its show.
        var director = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{seed.Director}", userId: seed.User));
        Assert.Equal(["Keanus World", "Speed"], director.Items.Select(i => i.Title));

        foreach (var (id, user) in new[] { (seed.Hidden, (Guid?)seed.User), (Guid.CreateVersion7(), null) })
        {
            var missing = await host.SendAsync(HttpMethod.Get, $"/people/{id}", userId: user);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(PersonService.NotFoundCode, await ItemHost.CodeAsync(missing));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Migrator_backfills_search_keys_of_people_from_before_the_migration(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(new Person { Name = "Zoë Saldaña", NameKey = "zoë saldaña" }, new Person { Name = "--", NameKey = "--" });
            await db.SaveChangesAsync(Ct);
            await db.People.ExecuteUpdateAsync(u => u.SetProperty(p => p.SearchKey, ""), Ct);
        }
        var migrator = host.Host.Services.GetRequiredService<DatabaseMigrator>();

        Assert.Equal(1, await migrator.BackfillPersonKeysAsync(Ct));
        await using var check = await host.ContextAsync();
        Assert.Equal(" zoe saldana", (await check.People.SingleAsync(p => p.Name != "--", Ct)).SearchKey);
        Assert.Equal(0, await migrator.BackfillPersonKeysAsync(Ct));
    }

    private sealed record Seed(Guid User, Guid Reeves, Guid Hidden, Guid Director);

    /// <summary>
    /// Filme „Keanu“, „Speed“ (1994) und eine Serie „Keanus World“ (2021) mit Episode „Keanu Returns“ sichtbar, „John Wick“
    /// (2014) in einer Bibliothek ohne Zugriff. Keanu Reeves spielt in Speed, in der Episode und in John Wick, Keanu Hidden nur
    /// in John Wick, Keanu Director führt Regie und schreibt bei Speed und schreibt die Episode, ohne Rolle.
    /// </summary>
    private static async Task<Seed> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var visibleMovies = await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Keanu", Year: 2000), new SeedItem("Speed", Year: 1994));
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Keanus World", VideoKinds.Show, Year: 2021)))[0];
        var season = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1)))[0];
        var episode = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Keanu Returns", VideoKinds.Episode, ParentId: season.Id, Index: 1)))[0];
        var wick = (await BrowseSeed.AddAsync(host, hidden.Id, new SeedItem("John Wick", Year: 2014)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);

        var reeves = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves" };
        var hiddenPerson = new Person { Name = "Keanu Hidden", NameKey = "keanu hidden", ProfilePath = "/hidden.jpg" };
        var director = new Person { Name = "Keanu Director", NameKey = "keanu director" };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(reeves, hiddenPerson, director);
            db.Credits.AddRange(
                new Credit { ItemId = visibleMovies[1].Id, PersonId = reeves.Id, Kind = CreditKind.Actor, Order = 0 },
                new Credit { ItemId = episode.Id, PersonId = reeves.Id, Kind = CreditKind.Actor, Order = 0 },
                new Credit { ItemId = wick.Id, PersonId = reeves.Id, Kind = CreditKind.Actor, Order = 0 },
                new Credit { ItemId = wick.Id, PersonId = hiddenPerson.Id, Kind = CreditKind.Actor, Order = 1 },
                new Credit { ItemId = visibleMovies[1].Id, PersonId = director.Id, Kind = CreditKind.Director, Order = 1 },
                new Credit { ItemId = visibleMovies[1].Id, PersonId = director.Id, Kind = CreditKind.Writer, Order = 2 },
                new Credit { ItemId = episode.Id, PersonId = director.Id, Kind = CreditKind.Writer, Order = 1 });
            await db.SaveChangesAsync(Ct);
        }
        return new Seed(user, reeves.Id, hiddenPerson.Id, director.Id);
    }

    private static async Task<SearchResult> SearchAsync(ItemHost host, string query, Guid? user = null, int? limit = null) =>
        await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get,
            "/search?q=" + Uri.EscapeDataString(query) + (limit is { } l ? $"&limit={l}" : ""), userId: user));

    private static async Task<(Snugshelf.Server.Libraries.LibraryView Library, Item Show, Item Episode)> ShowAsync(ItemHost host)
    {
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var showFolder = Path.Combine(root, "Game of Thrones (2011)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"),
            """<tvshow><title>Game of Thrones</title><uniqueid type="tmdb">1399</uniqueid></tvshow>""", Ct);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Game of Thrones");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var file = Path.Combine(seasonFolder, "Game of Thrones - S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", season.Id, file, 1, library.Folders[0].Id);
        return (library, show, episode);
    }
}
