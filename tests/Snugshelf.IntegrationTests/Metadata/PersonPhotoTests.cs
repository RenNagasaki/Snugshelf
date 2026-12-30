using Snugshelf.Core.Catalogue;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Person photos on disk (D162): the refresh prefetch stores the photos of a title's own credits content-addressed in the
/// image cache, <c>GET /people/{id}/photo</c> serves them in fixed sizes and fetches a missing one once. Both providers.
/// </summary>
public sealed class PersonPhotoTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Early in an image window (UTC), after the nightly chain.</summary>
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 4, 0, 0, TimeSpan.Zero);

    private const string Photo = "/t/p/h632/";

    private static string MovieJson(int id, string cast) => $$$"""
        {"id":{{{id}}},"title":"Title {{{id}}}","credits":{"cast":[{{{cast}}}],
          "crew":[{"id":3,"name":"Cleo Director","job":"Director","profile_path":"/c.jpg"}]}}
        """;

    private const string Cast = """
        {"id":1,"name":"Ann Actor","character":"Hero","order":0,"profile_path":"/a.jpg"},
        {"id":2,"name":"Ben Actor","character":"Villain","order":1,"profile_path":"/b.jpg"}
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_stores_cast_photos_outside_the_transaction_and_follows_a_changed_path(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MovieJson(603, Cast));
        foreach (var (name, width) in new[] { ("a", 40), ("b", 50), ("c", 60), ("a2", 70) })
            web.Bytes($"{Photo}{name}.jpg", FakeWeb.Png(width, 90, SKColors.Teal));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movie = await MovieAsync(host, "Movies", 603);
        var probes = ProbeWrites(host, web);

        await host.RefreshItemAsync(movie);
        web.OnRequest = null;

        Assert.All(await Task.WhenAll(probes.Select(async p => (p.Path, Written: await p.Written))),
            p => Assert.True(p.Written, $"Write blocked during {p.Path}"));
        Assert.Equal([$"{Photo}a.jpg", $"{Photo}b.jpg", $"{Photo}c.jpg"], PhotoRequests(web).Order(StringComparer.Ordinal));
        var store = host.Host.Services.GetRequiredService<ImageStore>();
        var stored = await PeopleAsync(host);
        foreach (var (tmdbId, path, width) in new[] { ("1", "/a.jpg", 40), ("2", "/b.jpg", 50), ("3", "/c.jpg", 60) })
        {
            var person = stored[tmdbId];
            Assert.Equal(ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, path), person.PhotoPath);
            Assert.Equal(await store.BlurHashOfAsync(person.PhotoPath!, Ct), person.PhotoBlurHash);
            using var original = SKBitmap.Decode(Path.Combine(store.Root, person.PhotoPath!));
            Assert.Equal(width, original.Width);
        }

        web.Json("/3/movie/603", MovieJson(603, Cast.Replace("/a.jpg", "/a2.jpg", StringComparison.Ordinal)));
        await host.RefreshItemAsync(movie);

        Assert.Equal([$"{Photo}a.jpg", $"{Photo}b.jpg", $"{Photo}c.jpg", $"{Photo}a2.jpg"], PhotoRequests(web));
        var ann = (await PeopleAsync(host))["1"];
        Assert.Equal(("/a2.jpg", ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/a2.jpg")), (ann.ProfilePath, ann.PhotoPath));
        Assert.Equal(await store.BlurHashOfAsync(ann.PhotoPath!, Ct), ann.PhotoBlurHash);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_title_crediting_a_stored_path_downloads_nothing(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/movie/603", MovieJson(603, """{"id":10,"name":"Xena First","order":0,"profile_path":"/shared.jpg"}"""))
            .Json("/3/movie/604", MovieJson(604, """{"id":11,"name":"Yuri Second","order":0,"profile_path":"/shared.jpg"}"""))
            .Bytes($"{Photo}shared.jpg", FakeWeb.Png(30, 45, SKColors.Orange))
            .Bytes($"{Photo}c.jpg", FakeWeb.Png(30, 45, SKColors.Gray));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var first = await MovieAsync(host, "Movies", 603);
        await host.RefreshItemAsync(first);
        var downloads = PhotoRequests(web).Count;
        var second = await MovieAsync(host, "More", 604);

        await host.RefreshItemAsync(second);

        Assert.Equal(downloads, PhotoRequests(web).Count);
        var people = await PeopleAsync(host);
        Assert.Equal(ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/shared.jpg"), people["11"].PhotoPath);
        Assert.Equal((people["10"].PhotoPath, people["10"].PhotoBlurHash), (people["11"].PhotoPath, people["11"].PhotoBlurHash));
        Assert.NotNull(people["11"].PhotoBlurHash);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Guest_stars_are_fetched_by_the_photo_route_not_by_the_refresh(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/tv/1399", """{"id":1399,"name":"Game of Thrones","credits":{"cast":[{"id":1,"name":"Emilia Clarke","order":0,"profile_path":"/emilia.jpg"}],"crew":[]}}""")
            .Json("/3/tv/1399/season/1", """
                {"name":"Season 1","episodes":[{"id":63056,"episode_number":1,"name":"Winter Is Coming",
                  "guest_stars":[{"id":3,"name":"Sean Bean","character":"Ned Stark","order":0,"profile_path":"/sean.jpg"}],"crew":[]}]}
                """)
            .Bytes($"{Photo}emilia.jpg", FakeWeb.Png(20, 30, SKColors.Green))
            .Bytes($"{Photo}sean.jpg", FakeWeb.Png(24, 36, SKColors.Blue));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (library, show, episode) = await ShowAsync(host);

        await host.RefreshItemAsync(show);

        Assert.Equal([$"{Photo}emilia.jpg"], PhotoRequests(web));
        var sean = (await PeopleAsync(host))["3"];
        Assert.Equal(("/sean.jpg", (string?)null, (string?)null), (sean.ProfilePath, sean.PhotoPath, sean.PhotoBlurHash));

        var user = await BrowseSeed.UserAsync(host, library);
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode}", userId: user));
        var guest = Assert.Single(view.Credits!, c => c.Name == "Sean Bean");
        var response = await host.Client.GetAsync("/" + guest.PhotoUrl, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([$"{Photo}emilia.jpg", $"{Photo}sean.jpg"], PhotoRequests(web));
        sean = (await PeopleAsync(host))["3"];
        Assert.Equal(ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/sean.jpg"), sean.PhotoPath);
        Assert.Equal(await host.Host.Services.GetRequiredService<ImageStore>().BlurHashOfAsync(sean.PhotoPath!, Ct), sean.PhotoBlurHash);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Photo_route_serves_fixed_widths_and_formats_and_checks_token_and_visibility(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes($"{Photo}p.jpg", FakeWeb.Png(400, 600, SKColors.Purple));
        await using var scene = await SceneAsync(kind, web);
        var url = await PhotoUrlAsync(scene, scene.Visible);

        var sized = await scene.Host.Client.GetAsync($"/{url}&w=300", Ct);
        Assert.Equal((HttpStatusCode.OK, "image/webp"), (sized.StatusCode, sized.Content.Headers.ContentType?.MediaType));
        Assert.Equal(320, Width(await sized.Content.ReadAsByteArrayAsync(Ct)));
        var jpeg = await scene.Host.Client.GetAsync($"/{url}&w=160&format=jpeg", Ct);
        Assert.Equal((HttpStatusCode.OK, "image/jpeg"), (jpeg.StatusCode, jpeg.Content.Headers.ContentType?.MediaType));
        Assert.Equal(160, Width(await jpeg.Content.ReadAsByteArrayAsync(Ct)));
        var full = await scene.Host.Client.GetAsync($"/{url}", Ct);
        Assert.Equal(400, Width(await full.Content.ReadAsByteArrayAsync(Ct)));
        Assert.Equal([$"{Photo}p.jpg"], PhotoRequests(web));

        var again = new HttpRequestMessage(HttpMethod.Get, $"/{url}&w=300");
        again.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(sized.Headers.ETag!.ToString()));
        Assert.Equal(HttpStatusCode.NotModified, (await scene.Host.Client.SendAsync(again, Ct)).StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, ImageService.WidthInvalidCode), await GetAsync(scene, $"/{url}&w=0"));
        Assert.Equal((HttpStatusCode.BadRequest, ImageService.FormatInvalidCode), await GetAsync(scene, $"/{url}&format=gif"));

        // Signed for one person, it opens no other; no or a foreign token is invalid.
        Assert.Equal((HttpStatusCode.Unauthorized, ImageService.TokenInvalidCode),
            await GetAsync(scene, "/" + url.Replace(scene.Visible.ToString(), scene.NoPhoto.ToString(), StringComparison.Ordinal)));
        Assert.Equal((HttpStatusCode.Unauthorized, ImageService.TokenInvalidCode), await GetAsync(scene, $"/api/v1/people/{scene.Visible}/photo"));
        // Credited only on an item the user does not see, or unknown: not found. Without a photo: image.not_found.
        Assert.Equal((HttpStatusCode.NotFound, PersonService.NotFoundCode), await GetAsync(scene, "/" + await SignedAsync(scene, scene.Hidden)));
        Assert.Equal((HttpStatusCode.NotFound, PersonService.NotFoundCode), await GetAsync(scene, "/" + await SignedAsync(scene, Guid.CreateVersion7())));
        Assert.Equal((HttpStatusCode.NotFound, ImageService.NotFoundCode), await GetAsync(scene, "/" + await SignedAsync(scene, scene.NoPhoto)));
        Assert.Equal("Diese Person hat kein Foto. Lade die Seite neu.", await DetailAsync(scene, "/" + await SignedAsync(scene, scene.NoPhoto), "de"));
        Assert.Equal("This person does not exist. Reload the page.", await DetailAsync(scene, "/" + await SignedAsync(scene, scene.Hidden), "en"));

        scene.Time.Advance(TimeSpan.FromDays(3));
        Assert.Equal((HttpStatusCode.Unauthorized, ImageService.TokenExpiredCode), await GetAsync(scene, $"/{url}"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_photo_is_downloaded_once_for_parallel_requests_and_a_failure_is_remembered_ten_minutes(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes($"{Photo}p.jpg", FakeWeb.Png(40, 60, SKColors.Purple));
        await using var scene = await SceneAsync(kind, web);
        var url = await PhotoUrlAsync(scene, scene.Visible);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        web.OnRequest = _ =>
        {
            entered.TrySetResult();
            return release.Task;
        };

        // The second request starts while the first one's download is still running.
        var first = scene.Host.Client.GetAsync($"/{url}&w=160", Ct);
        await entered.Task.WaitAsync(Ct);
        var second = scene.Host.Client.GetAsync($"/{url}&w=160", Ct);
        release.SetResult();
        var responses = await Task.WhenAll(first, second);
        web.OnRequest = null;

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(await responses[0].Content.ReadAsByteArrayAsync(Ct), await responses[1].Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal([$"{Photo}p.jpg"], PhotoRequests(web));

        var failing = await PhotoUrlAsync(scene, scene.Failing);
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await GetAsync(scene, $"/{failing}"));
        Assert.Equal("Der Anbieter „tmdb“ hat das Foto nicht geliefert. Versuch es später noch einmal.", await DetailAsync(scene, $"/{failing}", "de"));
        web.Bytes($"{Photo}q.jpg", FakeWeb.Png(40, 60, SKColors.Yellow));
        scene.Time.Advance(PersonPhotoService.FailureFor - TimeSpan.FromSeconds(1));
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await GetAsync(scene, $"/{failing}"));
        Assert.Equal(1, PhotoRequests(web).Count(p => p == $"{Photo}q.jpg"));

        scene.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, (await scene.Host.Client.GetAsync($"/{failing}", Ct)).StatusCode);
        Assert.Equal(2, PhotoRequests(web).Count(p => p == $"{Photo}q.jpg"));
    }

    /// <summary>A restore with an empty cache: the stored path has no file, the route fetches it again and rewrites the BlurHash.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_photo_lost_from_the_cache_is_fetched_again_and_its_blurhash_rewritten(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes($"{Photo}p.jpg", FakeWeb.Png(40, 60, SKColors.Purple));
        await using var scene = await SceneAsync(kind, web);
        await using (var db = await scene.Host.ContextAsync())
        {
            await db.People.Where(p => p.Id == scene.Visible).ExecuteUpdateAsync(u => u
                .SetProperty(p => p.PhotoPath, ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/p.jpg"))
                .SetProperty(p => p.PhotoBlurHash, "stale"), Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await scene.Host.Client.GetAsync("/" + await PhotoUrlAsync(scene, scene.Visible), Ct)).StatusCode);

        Assert.Equal([$"{Photo}p.jpg"], PhotoRequests(web));
        await using var check = await scene.Host.ContextAsync();
        var person = await check.People.SingleAsync(p => p.Id == scene.Visible, Ct);
        Assert.Equal(await scene.Host.Host.Services.GetRequiredService<ImageStore>().BlurHashOfAsync(person.PhotoPath!, Ct), person.PhotoBlurHash);
        Assert.NotEqual("stale", person.PhotoBlurHash);
    }

    /// <summary>The same for a person of an addon provider: the route asks the provider in <c>Person.ProviderId</c> (D169 (13)).</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bookdb_photo_lost_from_the_cache_is_fetched_again_from_bookdb(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await using var host = await AddonFixtures.StartAsync(db, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var library = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        var series = await host.AddItemAsync(library.Id, ItemKind.Parse("book-series"), "The Long Road");
        await host.RefreshItemAsync(series.Id);
        var store = host.Host.Services.GetRequiredService<ImageStore>();
        var path = ImageStore.PersonPhotoPathFor("bookdb", "p1.png");
        File.Delete(Path.Combine(store.Root, path));
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{series.Id}"));
        var writer = Assert.Single(view.Credits!);

        var response = await host.Client.GetAsync("/" + writer.PhotoUrl, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(store.Exists(path));
        await using var check = await host.ContextAsync();
        var person = await check.People.AsNoTracking().SingleAsync(p => p.Id == writer.PersonId, Ct);
        Assert.Equal(("bookdb", "p1.png", path), (person.ProviderId, person.ProfilePath, person.PhotoPath));
        Assert.Equal(await store.BlurHashOfAsync(path, Ct), person.PhotoBlurHash);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_photo_urls_use_the_photo_route_and_a_discover_only_person_keeps_the_pass_through(DatabaseKind kind)
    {
        await using var scene = await SceneAsync(kind, new FakeWeb());
        var discoverOnly = new Person { Name = "Dora Discover", NameKey = "dora discover", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "77", ProfilePath = "/dora.jpg", CatalogueSeenAt = Start };
        await using (var db = await scene.Host.ContextAsync())
        {
            db.People.Add(discoverOnly);
            await db.SaveChangesAsync(Ct);
        }
        var host = scene.Host;
        var route = $"api/v1/people/{scene.Visible}/photo?st=";

        var search = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=pia", userId: scene.User));
        Assert.StartsWith(route, Assert.Single(search.People).PhotoUrl, StringComparison.Ordinal);
        var library = await host.ReadAsync<List<PersonHit>>(
            await host.SendAsync(HttpMethod.Get, $"/libraries/{scene.Library}/people?query=pia", userId: scene.User));
        Assert.StartsWith(route, Assert.Single(library).PhotoUrl, StringComparison.Ordinal);
        var page = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{scene.Visible}", userId: scene.User));
        Assert.StartsWith(route, page.PhotoUrl, StringComparison.Ordinal);

        var discover = await host.ReadAsync<PersonView>(await host.SendAsync(HttpMethod.Get, $"/people/{discoverOnly.Id}", userId: scene.User));
        Assert.StartsWith("api/v1/images/tmdb/dora.jpg?st=", discover.PhotoUrl, StringComparison.Ordinal);
    }

    private sealed record Scene(ItemHost Host, FakeTimeProvider Time, Guid User, Guid Library, Guid Visible, Guid Hidden, Guid NoPhoto, Guid Failing)
        : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// A user who sees the library "Movies" but not "Hidden". Pia Photo (<c>/p.jpg</c>) and Nils NoPhoto (no profile path)
    /// act in a visible movie, Quinn Failing (<c>/q.jpg</c>) produces it, Hank Hidden (<c>/h.jpg</c>) acts only in a hidden one.
    /// </summary>
    private async Task<Scene> SceneAsync(DatabaseKind kind, FakeWeb web)
    {
        var time = new FakeTimeProvider(Start);
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            s.AddSingleton<TimeProvider>(time);
        });
        var shared = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var visible = await host.AddItemAsync(shared.Id, VideoKinds.Movie, "Visible");
        var hidden = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Hidden");
        var pia = new Person { Name = "Pia Photo", NameKey = "pia photo", ProfilePath = "/p.jpg" };
        var nils = new Person { Name = "Nils NoPhoto", NameKey = "nils nophoto" };
        var quinn = new Person { Name = "Quinn Failing", NameKey = "quinn failing", ProfilePath = "/q.jpg" };
        var hank = new Person { Name = "Hank Hidden", NameKey = "hank hidden", ProfilePath = "/h.jpg" };
        await using (var db = await host.ContextAsync())
        {
            db.People.AddRange(pia, nils, quinn, hank);
            db.Credits.AddRange(
                new Credit { ItemId = visible.Id, PersonId = pia.Id, Kind = CreditKind.Actor, Order = 0 },
                new Credit { ItemId = visible.Id, PersonId = nils.Id, Kind = CreditKind.Actor, Order = 1 },
                new Credit { ItemId = visible.Id, PersonId = quinn.Id, Kind = CreditKind.Producer, Order = 2 },
                new Credit { ItemId = hidden.Id, PersonId = hank.Id, Kind = CreditKind.Actor, Order = 0 });
            await db.SaveChangesAsync(Ct);
        }
        var user = await BrowseSeed.UserAsync(host, shared.Id);
        return new Scene(host, time, user, shared.Id, pia.Id, hank.Id, nils.Id, quinn.Id);
    }

    /// <summary>The photo URL the user gets in the credits of the visible movie.</summary>
    private static async Task<string> PhotoUrlAsync(Scene scene, Guid personId)
    {
        await using var db = await scene.Host.ContextAsync();
        var item = await db.Credits.Where(c => c.PersonId == personId).Select(c => c.ItemId).FirstAsync(Ct);
        var view = await scene.Host.ReadAsync<ItemView>(await scene.Host.SendAsync(HttpMethod.Get, $"/items/{item}", userId: scene.User));
        return Assert.Single(view.Credits!, c => c.PersonId == personId).PhotoUrl!;
    }

    private static async Task<string> SignedAsync(Scene scene, Guid personId)
    {
        await using var db = await scene.Host.ContextAsync();
        var generation = await db.Users.Where(u => u.Id == scene.User).Select(u => u.TokenGeneration).SingleAsync(Ct);
        var token = scene.Host.Host.Services.GetRequiredService<IMediaUrlSigner>().SignProviderImage(scene.User, generation, PersonPhotoService.Reference(personId));
        return $"api/v1/people/{personId}/photo?st={Uri.EscapeDataString(token)}";
    }

    private static async Task<(HttpStatusCode, string)> GetAsync(Scene scene, string url)
    {
        var response = await scene.Host.Client.GetAsync(url, Ct);
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    private static async Task<string?> DetailAsync(Scene scene, string url, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await scene.Host.Client.SendAsync(request, Ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("detail").GetString();
    }

    private static int Width(byte[] image)
    {
        using var decoded = SKBitmap.Decode(image);
        return decoded.Width;
    }

    private static List<string> PhotoRequests(FakeWeb web) => [.. web.Requests.Where(r => r.StartsWith(Photo, StringComparison.Ordinal))];

    private static async Task<Dictionary<string, Person>> PeopleAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.People.AsNoTracking().Where(p => p.ProviderKey != null).ToDictionaryAsync(p => p.ProviderKey!, Ct);
    }

    /// <summary>
    /// Every request to the fake web tries a write meanwhile: under SQLite it only succeeds while no write transaction is
    /// open (Microsoft.Data.Sqlite begins with <c>BEGIN IMMEDIATE</c>).
    /// </summary>
    private static ConcurrentQueue<(string Path, Task<bool> Written)> ProbeWrites(ItemHost host, FakeWeb web)
    {
        var probes = new ConcurrentQueue<(string Path, Task<bool> Written)>();
        var n = 0;
        web.OnRequest = request =>
        {
            var write = Task.Run(async () =>
            {
                await using var context = await host.ContextAsync();
                var name = $"probe-{Interlocked.Increment(ref n)}";
                context.Tags.Add(new Tag { Name = name, NameKey = name });
                await context.SaveChangesAsync(CancellationToken.None);
            }, CancellationToken.None);
            var written = Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None))
                .ContinueWith(t => t.Result == write && write.IsCompletedSuccessfully, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            probes.Enqueue((request.RequestUri!.AbsolutePath, written));
            return written;
        };
        return probes;
    }

    private static async Task<Guid> MovieAsync(ItemHost host, string libraryName, int tmdbId)
    {
        var library = await host.CreateLibraryAsync(libraryName, ItemHost.Movies, host.Folder(libraryName.ToLowerInvariant()));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Unknown");
        await using var context = await host.ContextAsync();
        context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await context.SaveChangesAsync(Ct);
        // Search term as after the match (D119), otherwise the refresh searches once more first.
        await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchKey, "Unknown|"), Ct);
        return movie.Id;
    }

    private static async Task<(Guid Library, Guid Show, Guid Episode)> ShowAsync(ItemHost host)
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
        return (library.Id, show.Id, episode.Id);
    }
}
