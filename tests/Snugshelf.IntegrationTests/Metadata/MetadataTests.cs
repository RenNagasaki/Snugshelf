using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Metadaten (M1, ARCHITECTURE §5, D48): NFO und lokale Bilder, TMDB über einen Fake, feste Felder, Fix-Match,
/// <c>ItemIdentityChanged</c>, Episodenordnung, Bilder mit Token, Wiederaufnahme von <c>metadata-refresh</c>.
/// </summary>
public sealed class MetadataTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string MovieNfo = """
        <movie>
          <title>The Matrix</title>
          <year>1999</year>
          <plot>Neo.</plot>
          <uniqueid type="tmdb" default="true">603</uniqueid>
          <genre>Action</genre>
          <genre>Science Fiction</genre>
          <set><name>The Matrix Collection</name></set>
          <actor><name>Keanu Reeves</name><role>Neo</role></actor>
        </movie>
        """;

    private static ConcurrentQueue<ItemIdentityChanged> Capture(ItemHost host)
    {
        var events = new ConcurrentQueue<ItemIdentityChanged>();
        host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemIdentityChanged>(events.Enqueue);
        return events;
    }

    private static async Task<(LibraryView Library, Item Movie, string Folder)> MovieWithNfoAsync(ItemHost host)
    {
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var folder = Path.Combine(root, "The Matrix (1999)");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "The Matrix (1999).mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "The Matrix (1999).nfo"), MovieNfo, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "poster.jpg"), FakeWeb.Png(200, 300, SKColors.Green), Ct);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix 1999", file: file, folderId: library.Folders[0].Id);
        return (library, movie, folder);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_reads_nfo_and_local_images(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var events = Capture(host);
        var (_, movie, _) = await MovieWithNfoAsync(host);

        await host.RefreshItemAsync(movie.Id);

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Equal("The Matrix", view.Title);
        Assert.Equal(1999, view.Year);
        Assert.Equal("Neo.", view.Summary);
        Assert.Equal(["Action", "Science Fiction"], view.Genres);
        Assert.Equal(["The Matrix Collection"], view.Collections);
        Assert.Equal("Keanu Reeves", Assert.Single(view.Credits!).Name);
        Assert.Equal("603", view.ExternalIds["tmdb"]);
        var poster = Assert.Single(view.Images);
        Assert.Equal(ImageKind.Poster, poster.Kind);
        Assert.NotNull(poster.BlurHash);
        Assert.StartsWith($"api/v1/images/{poster.Id}?st=", poster.Url, StringComparison.Ordinal);
        Assert.Equal([movie.Id], Assert.Single(events).ItemIds);

        // Gleiche Quellen: kein neues Event, kein neues Bild.
        await host.RefreshItemAsync(movie.Id);
        var again = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Single(events);
        Assert.Equal(poster.Id, Assert.Single(again.Images).Id);
    }

    [Fact]
    public async Task Images_need_a_valid_token_and_access()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var (library, movie, _) = await MovieWithNfoAsync(host);
        await host.RefreshItemAsync(movie.Id);
        var poster = Assert.Single((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"))).Images);

        var image = await host.Client.GetAsync("/" + poster.Url + "&w=160", Ct);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/webp", image.Content.Headers.ContentType!.MediaType);
        Assert.True(image.Headers.CacheControl!.Private);
        Assert.True(image.Headers.CacheControl.MaxAge > TimeSpan.FromHours(24));
        using (var decoded = SKBitmap.Decode(await image.Content.ReadAsByteArrayAsync(Ct)))
            Assert.Equal(160, decoded.Width);
        var jpeg = await host.Client.GetAsync("/" + poster.Url + "&w=320&format=jpeg", Ct);
        Assert.Equal("image/jpeg", jpeg.Content.Headers.ContentType!.MediaType);

        var conditional = new HttpRequestMessage(HttpMethod.Get, "/" + poster.Url + "&w=160");
        conditional.Headers.IfNoneMatch.Add(image.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await host.Client.SendAsync(conditional, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/api/v1/images/{poster.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/api/v1/images/{poster.Id}?st=i1.broken", Ct)).StatusCode);
        Assert.Equal(ImageService.FormatInvalidCode, await ItemHost.CodeAsync(await host.Client.GetAsync("/" + poster.Url + "&format=gif", Ct)));

        // Ein User ohne Zugriff auf die Bibliothek sieht das Bild nicht, auch mit gültigem Token; mit Zugriff schon.
        var user = await host.AddUserAsync();
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        var url = $"/api/v1/images/{poster.Id}?st={Uri.EscapeDataString(signer.SignImage(user, 0, poster.Id))}";
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(url, Ct)).StatusCode);
        await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } });
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(url, Ct)).StatusCode);
        var signed = await host.ReadAsync<List<SignedImage>>(await host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = new[] { poster.Id, Guid.CreateVersion7() } }, userId: user));
        Assert.Equal([poster.Id], signed.Select(s => s.Id));

        // Eine neue Generation (Passwortwechsel, Abmelden überall) macht das Token ungültig.
        await using (var context = await host.ContextAsync())
            await context.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenGeneration, 1), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Locked_fields_survive_refresh_until_unlocked()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var (_, movie, _) = await MovieWithNfoAsync(host);

        var patched = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { title = "Mine", genres = new[] { "Favorites" } }));
        Assert.Equal(["genres", "title"], patched.LockedFields!.Order(StringComparer.Ordinal));

        await host.RefreshItemAsync(movie.Id);
        var refreshed = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Equal("Mine", refreshed.Title);
        Assert.Equal(["Favorites"], refreshed.Genres);
        Assert.Equal("Neo.", refreshed.Summary);

        await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { unlock = new[] { "title" } });
        await host.RefreshItemAsync(movie.Id);
        Assert.Equal("The Matrix", (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"))).Title);

        Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { unlock = new[] { "nope" } })));
        Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { rating = 101 })));
        Assert.Equal(ItemService.ConflictCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { title = "X", version = 0 })));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_locks_the_id_and_tmdb_fills_the_rest(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/movie/603", """
                {"id":603,"title":"The Matrix","release_date":"1999-03-30","overview":"From TMDB.","poster_path":"/p.jpg","imdb_id":"tt0133093",
                 "genres":[{"id":28,"name":"Action"}],"credits":{"cast":[{"id":6384,"name":"Keanu Reeves","character":"Neo"}],"crew":[]}}
                """)
            .Bytes("/t/p/original/p.jpg", FakeWeb.Png(100, 150, SKColors.Blue));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var events = Capture(host);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Matrix, The");
        await using (var context = await host.ContextAsync())
        {
            context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "imdb", Value = "tt9999999" });
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/items/{movie.Id}/match", new { provider = "tmdb", value = "abc" })));
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{movie.Id}/match", new { provider = "tmdb", value = "603" }), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Equal("The Matrix", view.Title);
        Assert.Equal("From TMDB.", view.Summary);
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603", ["imdb"] = "tt0133093" }, view.ExternalIds);
        Assert.Contains(LockedFields.ExternalIds, view.LockedFields!);
        Assert.Equal(ImageKind.Poster, Assert.Single(view.Images).Kind);
        // Erst das Match (tmdb ersetzt die falsche imdb-ID), dann der Refresh (ergänzt imdb von TMDB).
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal([movie.Id], e.ItemIds));
    }

    [Fact]
    public async Task Match_candidates_come_from_the_tmdb_search_and_fail_without_provider()
    {
        var web = new FakeWeb().Json("/3/search/movie", """
            {"results":[{"id":603,"title":"The Matrix","original_title":"The Matrix","release_date":"1999-03-30","overview":"Neo.","poster_path":"/p.jpg"},
                        {"id":604,"title":"The Matrix Reloaded","release_date":"2003-05-15"},{"id":1,"release_date":"2000-01-01"}]}
            """);
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Matrix");

        var candidates = await host.ReadAsync<List<MatchCandidate>>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates?query=matrix"));

        // Treffer ohne Titel fallen weg. Poster-URLs signiert Snugshelf selbst (D120, löst D64 ab), geprüft in CandidatePosterTests.
        Assert.Equal([new MatchCandidate("tmdb", "603", "The Matrix", "The Matrix", 1999, "Neo."), new MatchCandidate("tmdb", "604", "The Matrix Reloaded", null, 2003, null)],
            candidates.Select(c => c with { PosterUrl = null }));
        Assert.Equal([true, false], candidates.Select(c => c.PosterUrl is not null));
        Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates?year=1700")));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{Guid.CreateVersion7()}/match/candidates")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates", userId: await host.AddUserAsync())).StatusCode);
        web.Down = true;
        var down = await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(down));

        await using var noKey = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var shows = await noKey.CreateLibraryAsync("Shows", ItemHost.Shows, noKey.Folder("shows"));
        var show = await noKey.AddItemAsync(shows.Id, VideoKinds.Show, "Show");
        var season = await noKey.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var noProvider = await noKey.SendAsync(HttpMethod.Get, $"/items/{show.Id}/match/candidates");
        Assert.Equal((HttpStatusCode.Conflict, ItemErrors.NoProvider), (noProvider.StatusCode, await ItemHost.CodeAsync(noProvider)));
        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await noKey.SendAsync(HttpMethod.Get, $"/items/{season.Id}/match/candidates")));
    }

    [Fact]
    public async Task Scanned_items_are_matched_by_search_and_the_rest_is_unmatched()
    {
        var web = new FakeWeb().Json("/3/search/movie", """{"results":[{"id":11,"title":"Known","release_date":"2000-01-01"}]}""")
            .Json("/3/movie/11", """{"id":11,"title":"Known","release_date":"2000-01-01"}""");
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var known = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Known");
        var unknown = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Unknown");
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == known.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.Year, 2000), Ct);

        // Wie der Scanner: Event nach dem Commit, der Abonnent stellt nur einen Job ein.
        host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemsScanned(library.Id, [known.Id, unknown.Id]));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        await using var check = await host.ContextAsync();
        var job = await check.Jobs.SingleAsync(j => j.Kind == JobKinds.MetadataRefresh, Ct);
        Assert.Equal((JobState.Succeeded, JobTargetTypes.Library, (Guid?)library.Id), (job.State, job.TargetType, job.TargetId));
        Assert.Equal("11", (await check.ExternalIds.SingleAsync(e => e.ItemId == known.Id, Ct)).Value);
        var unmatched = await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/unmatched"));
        Assert.Equal([unknown.Id], unmatched.Items.Select(i => i.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/libraries/{Guid.CreateVersion7()}/unmatched")).StatusCode);
    }

    [Fact]
    public async Task Item_list_pages_with_a_cursor_and_filters()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var shows = new List<Item>();
        foreach (var title in new[] { "C", "A", "B" })
            shows.Add(await host.AddItemAsync(library.Id, VideoKinds.Show, title));
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", shows[0].Id, index: 1);

        var first = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&kind=show&limit=2"));
        Assert.Equal(["A", "B"], first.Items.Select(i => i.Title));
        var second = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}&kind=show&limit=2&cursor={first.NextCursor}"));
        Assert.Equal(["C"], second.Items.Select(i => i.Title));
        Assert.Null(second.NextCursor);
        Assert.Equal([season.Id], (await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{shows[0].Id}/children"))).Select(i => i.Id));
        Assert.Equal(ItemService.CursorInvalidCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/items?cursor=@@")));
        Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, "/items?kind=album")));
        // User ohne Bibliothekszugriff (M2 Welle 0b): leere Liste statt 403, Schreiben bleibt Admins vorbehalten.
        var user = await host.AddUserAsync();
        Assert.Empty((await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items", userId: user))).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{shows[0].Id}", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Patch, $"/items/{shows[0].Id}", new { title = "X" }, userId: user)).StatusCode);
    }

    private const string ShowNfo = """<tvshow><title>Game of Thrones</title><uniqueid type="tmdb">1399</uniqueid></tvshow>""";

    private static FakeWeb ShowWeb() => new FakeWeb()
        .Json("/3/tv/1399", """{"id":1399,"name":"Game of Thrones","first_air_date":"2011-04-17","status":"Ended"}""")
        .Json("/3/tv/1399/season/1", """
            {"name":"Season 1","episodes":[{"id":63056,"episode_number":1,"name":"Winter Is Coming"},{"id":63057,"episode_number":2,"name":"The Kingsroad"}]}
            """);

    private static async Task<(LibraryView Library, Item Show, Item[] Episodes)> ShowAsync(ItemHost host, string? showOrdering = null)
    {
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var showFolder = Path.Combine(root, "Game of Thrones (2011)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"), ShowNfo, Ct);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Game of Thrones");
        if (showOrdering is not null)
        {
            await using var context = await host.ContextAsync();
            await context.Items.Where(i => i.Id == show.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ExtraJson, $$"""{"EpisodeOrdering":"{{showOrdering}}"}"""), Ct);
        }
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episodes = new Item[2];
        for (var n = 1; n <= 2; n++)
        {
            var file = Path.Combine(seasonFolder, $"Game of Thrones - S01E0{n}.mkv");
            await File.WriteAllTextAsync(file, "", Ct);
            episodes[n - 1] = await host.AddItemAsync(library.Id, VideoKinds.Episode, $"Episode {n}", season.Id, file, n, library.Folders[0].Id);
        }
        return (library, show, episodes);
    }

    private static async Task<Dictionary<Guid, string?>> EpisodeTmdbIdsAsync(ItemHost host, Item[] episodes)
    {
        await using var context = await host.ContextAsync();
        var ids = episodes.Select(e => e.Id).ToList();
        var rows = await context.ExternalIds.Where(e => ids.Contains(e.ItemId) && e.Provider == "tmdb").ToListAsync(Ct);
        return ids.ToDictionary(id => id, id => rows.FirstOrDefault(r => r.ItemId == id)?.Value);
    }

    /// <summary>
    /// B1-d: Die Dateien aller Folgen kommen in Blöcken (<see cref="MetadataRefreshJobHandler.IdChunk"/>), je Folge zählt die
    /// erste vorhandene Datei einer aktiven Version, erst danach fehlende, Dateien entfernter Versionen nie.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_reads_the_first_present_file_of_every_episode(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var seasonFolder = Path.Combine(root, "Bulk Show (2020)", "Season 01");
        Directory.CreateDirectory(seasonFolder);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Bulk Show");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var count = MetadataRefreshJobHandler.IdChunk + 1;
        var now = DateTimeOffset.UtcNow;
        var episodes = new List<Item>();
        await using (var context = await host.ContextAsync())
        {
            async Task AddFileAsync(Guid itemId, string name, string title, DateTimeOffset? missingSince = null, DateTimeOffset? versionRemovedAt = null)
            {
                var path = Path.Combine(seasonFolder, name + ".mkv");
                await File.WriteAllTextAsync(path, "", Ct);
                await File.WriteAllTextAsync(Path.Combine(seasonFolder, name + ".nfo"), $"<episodedetails><title>{title}</title></episodedetails>", Ct);
                var version = new MediaVersion { ItemId = itemId, RemovedAt = versionRemovedAt };
                context.AddRange(version, new MediaFile
                {
                    MediaVersionId = version.Id, Path = path, MTime = now, Size = 1, MissingSince = missingSince, LibraryFolderId = library.Folders[0].Id,
                });
            }

            for (var n = 1; n <= count; n++)
            {
                var episode = new Item
                {
                    LibraryId = library.Id, ParentId = season.Id, Kind = VideoKinds.Episode, Title = $"Episode {n}", SortTitle = $"Episode {n}",
                    IndexNumber = n, AddedAt = now, CreatedAt = now, UpdatedAt = now,
                };
                context.Items.Add(episode);
                episodes.Add(episode);
                await AddFileAsync(episode.Id, $"Bulk Show - S01E{n:000}", $"From file {n}");
            }
            // Folge 1: eine fehlende Datei sortiert vor der vorhandenen. Folge 2: eine Datei einer entfernten Version ebenso.
            await AddFileAsync(episodes[0].Id, "A missing", "Missing", missingSince: now);
            await AddFileAsync(episodes[1].Id, "A removed", "Removed", versionRemovedAt: now);
            await context.SaveChangesAsync(Ct);
        }

        await host.RefreshItemAsync(show.Id);

        await using var check = await host.ContextAsync();
        var titles = await check.Items.AsNoTracking().Where(i => i.ParentId == season.Id).ToDictionaryAsync(i => i.IndexNumber!.Value, i => i.Title, Ct);
        Assert.Equal(count, titles.Count);
        Assert.All(titles, t => Assert.Equal($"From file {t.Key}", t.Value));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episode_ordering_change_remaps_episodes_before_the_event(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, ShowWeb()));
        var (library, show, episodes) = await ShowAsync(host);
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(["63056", "63057"], (await EpisodeTmdbIdsAsync(host, episodes)).Values);
        await using (var context = await host.ContextAsync())
        {
            // TMDB-Status der Serie für die Ausnahme „Laufende Serie“ (M4), nur an der Serie.
            Assert.Equal(SeriesStatus.Ended, (await context.Items.SingleAsync(i => i.Id == show.Id, Ct)).SeriesStatus);
            Assert.All(await context.Items.Where(i => i.ParentId == show.Id).ToListAsync(Ct), i => Assert.Null(i.SeriesStatus));
        }
        var titles = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}/children"));
        Assert.Equal("Season 1", Assert.Single(titles).Title);
        var events = Capture(host);

        Assert.Equal(ItemErrors.OrderingUnavailable, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Patch, $"/items/{show.Id}", new { episodeOrdering = "tvdb.dvd" })));
        var patched = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Patch, $"/items/{show.Id}", new { episodeOrdering = "file" }));
        Assert.Equal("file", patched.EpisodeOrdering);
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        Assert.All((await EpisodeTmdbIdsAsync(host, episodes)).Values, Assert.Null);
        Assert.Equal(episodes.Select(e => e.Id).Order(), Assert.Single(events).ItemIds.Order());
        await using (var context = await host.ContextAsync())
        {
            var job = await context.Jobs.Where(j => j.Kind == JobKinds.MetadataRefresh).OrderByDescending(j => j.CreatedAt).FirstAsync(Ct);
            Assert.Equal((JobTargetTypes.Item, (Guid?)show.Id), (job.TargetType, job.TargetId));
            Assert.Contains("\"orderingChanged\":true", job.Parameters, StringComparison.Ordinal);
        }

        // Wieder auf die Ordnung der Bibliothek (leer), dann die Bibliothek selbst umstellen: ein Refresh der ganzen Bibliothek.
        await host.SendAsync(HttpMethod.Patch, $"/items/{show.Id}", new { episodeOrdering = "" });
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        Assert.Equal(["63056", "63057"], (await EpisodeTmdbIdsAsync(host, episodes)).Values);
        var folders = library.Folders.Select(f => f.Path).ToArray();
        Assert.Equal(ItemErrors.OrderingUnavailable, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Shows", folders, settings = new { EpisodeOrdering = "bogus" } })));
        var updated = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Shows", folders, settings = new { EpisodeOrdering = "file", FileNumbering = "tvdb.aired" } }));
        Assert.Equal("file", updated.Settings["EpisodeOrdering"]!.GetValue<string>());
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        Assert.All((await EpisodeTmdbIdsAsync(host, episodes)).Values, Assert.Null);
        await using (var context = await host.ContextAsync())
        {
            var job = await context.Jobs.Where(j => j.Kind == JobKinds.MetadataRefresh).OrderByDescending(j => j.CreatedAt).FirstAsync(Ct);
            Assert.Equal((JobTargetTypes.Library, (Guid?)library.Id), (job.TargetType, job.TargetId));
        }
    }

    /// <summary>
    /// R-H1/B1-b: TMDB-Abrufe und Bild-Downloads laufen vor der Schreibtransaktion. Während jedes Abrufs schreibt ein
    /// zweiter Kontext unter SQLite; hielte der Refresh die Sperre, wartete er bis zum Commit.
    /// </summary>
    [Fact]
    public async Task Refresh_holds_no_write_lock_during_remote_calls()
    {
        var web = ShowWeb()
            .Json("/3/tv/1399", """{"id":1399,"name":"Game of Thrones","first_air_date":"2011-04-17","poster_path":"/show.jpg"}""")
            .Json("/3/tv/1399/season/1", """
                {"name":"Season 1","poster_path":"/season.jpg","episodes":[{"id":63056,"episode_number":1,"name":"Winter Is Coming","still_path":"/e1.jpg"},
                 {"id":63057,"episode_number":2,"name":"The Kingsroad","still_path":"/e2.jpg"}]}
                """);
        foreach (var image in new[] { "show", "season", "e1", "e2" })
            web.Bytes($"/t/p/original/{image}.jpg", FakeWeb.Png(40, 60, SKColors.Red));
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episodes) = await ShowAsync(host);

        var probes = new ConcurrentQueue<(string Path, bool Written)>();
        var pending = new ConcurrentQueue<Task>();
        var n = 0;
        web.OnRequest = async request =>
        {
            var write = Task.Run(async () =>
            {
                await using var context = await host.ContextAsync();
                var name = $"probe-{Interlocked.Increment(ref n)}";
                context.Tags.Add(new Tag { Name = name, NameKey = name });
                await context.SaveChangesAsync(CancellationToken.None);
            }, CancellationToken.None);
            pending.Enqueue(write);
            var finished = await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None)) == write;
            probes.Enqueue((request.RequestUri!.AbsolutePath, finished && write.IsCompletedSuccessfully));
        };

        await host.RefreshItemAsync(show.Id);
        web.OnRequest = null;
        foreach (var write in pending)
            await write.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        var paths = probes.Select(p => p.Path).ToList();
        Assert.Contains("/3/tv/1399", paths);
        Assert.Contains("/3/tv/1399/season/1", paths);
        Assert.Contains("/t/p/original/e2.jpg", paths);
        Assert.All(probes, p => Assert.True(p.Written, $"Write blocked during {p.Path}"));
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episodes[1].Id}"));
        Assert.Equal("The Kingsroad", view.Title);
        Assert.Equal(ImageKind.Thumb, Assert.Single(view.Images).Kind);
        Assert.Equal("63057", (await EpisodeTmdbIdsAsync(host, episodes))[episodes[1].Id]);
    }

    /// <summary>
    /// Ändert sich das Item zwischen Vorlauf und Transaktion (hier die TMDB-ID während des Abrufs), fehlt der Abruf im
    /// Zwischenspeicher: einmal nachholen. Fehlt er beim zweiten Mal wieder, ruft die Transaktion keinen Provider (D169 (14)):
    /// the missing result counts as a TMDB failure for this item, its stored data and the id at commit stay.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Changes_between_prefetch_and_transaction_fetch_again(DatabaseKind kind)
    {
        var web = new FakeWeb();
        foreach (var id in new[] { 603, 604, 605 })
            web.Json($"/3/movie/{id}", $$"""{"id":{{id}},"title":"Title {{id}}"}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Unknown");
        await using (var context = await host.ContextAsync())
        {
            context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "603" });
            await context.SaveChangesAsync(Ct);
            // Suchbegriff wie nach dem Match (D119), sonst sucht der Refresh vorher einmal neu.
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchKey, "Unknown|"), Ct);
        }

        var requested = new ConcurrentQueue<string>();
        web.OnRequest = async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            requested.Enqueue(path);
            // Im ersten Vorlauf und im Nachholen: Die ID ändert sich, während TMDB antwortet.
            if (path is "/3/movie/603" or "/3/movie/604")
            {
                var next = path == "/3/movie/603" ? "604" : "605";
                await using var context = await host.ContextAsync();
                await context.ExternalIds.Where(e => e.ItemId == movie.Id && e.Provider == "tmdb")
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.Value, next), CancellationToken.None);
            }
        };

        await host.RefreshItemAsync(movie.Id);

        Assert.Equal(["/3/movie/603", "/3/movie/604"], requested);
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Equal("Unknown", view.Title);
        Assert.Equal("605", view.ExternalIds["tmdb"]);
    }

    [Fact]
    public async Task Unreachable_tmdb_keeps_the_old_ordering_and_raises_a_notice()
    {
        var web = ShowWeb();
        web.Down = true;
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episodes) = await ShowAsync(host, showOrdering: "file");
        var events = Capture(host);

        await host.SendAsync(HttpMethod.Patch, $"/items/{show.Id}", new { episodeOrdering = "tmdb.aired" });
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        Assert.All((await EpisodeTmdbIdsAsync(host, episodes)).Values, Assert.Null);
        // Die Serie hat ihre ID aus tvshow.nfo bekommen, die Episoden bleiben in der alten Zuordnung, ohne Event.
        Assert.DoesNotContain(events.SelectMany(e => e.ItemIds), id => episodes.Any(e => e.Id == id));
        await using var context = await host.ContextAsync();
        Assert.True(await context.AdminNotices.AnyAsync(n => n.Code == MetadataRefreshJobHandler.OrderingFailedNotice, Ct));
        Assert.Equal("Game of Thrones", (await context.Items.SingleAsync(i => i.Id == show.Id, Ct)).Title);
    }

    [Fact]
    public async Task Interrupted_refresh_is_resumed_unless_restored()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        var resumed = Guid.CreateVersion7();
        var restored = Guid.CreateVersion7();
        var parameters = """{"itemIds":null,"orderingChanged":true}""";
        await using (var first = await ItemHost.StartHostAsync(db))
        {
            await using var context = await first.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
            var at = DateTimeOffset.UtcNow;
            context.Jobs.AddRange(
                new Job { Kind = JobKinds.MetadataRefresh, State = JobState.Interrupted, Error = "jobs.restarted", TargetType = JobTargetTypes.Library, TargetId = resumed, Parameters = parameters, CreatedAt = at },
                new Job { Kind = JobKinds.MetadataRefresh, State = JobState.Interrupted, Error = "db.restored", TargetType = JobTargetTypes.Library, TargetId = restored, Parameters = parameters, CreatedAt = at });
            await context.SaveChangesAsync(Ct);
        }

        await using var second = await ItemHost.StartHostAsync(db);
        var contexts = second.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var check = await contexts.CreateDbContextAsync(Ct);
            // Only a finished job: one still running at the next stop is interrupted again and rightly resumed once more.
            var again = await check.Jobs.Where(j => j.TargetId == resumed && (j.State == JobState.Succeeded || j.State == JobState.Failed)).ToListAsync(Ct);
            if (again.Count == 1)
            {
                Assert.Equal(parameters.Replace(" ", "", StringComparison.Ordinal), again[0].Parameters.Replace(" ", "", StringComparison.Ordinal));
                Assert.Equal(1, await check.Jobs.CountAsync(j => j.TargetId == restored, Ct));
                break;
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail("metadata-refresh was not resumed\n" + second.Messages);
            await Task.Delay(20, Ct);
        }

        // Ein weiterer Start stellt ihn nicht noch einmal ein: Es gibt schon einen späteren Auftrag für dasselbe Ziel.
        await second.DisposeAsync();
        await using var third = await ItemHost.StartHostAsync(db);
        await Task.Delay(500, Ct);
        await using var final = await third.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        Assert.Equal(2, await final.Jobs.CountAsync(j => j.TargetId == resumed, Ct));
    }

    [Fact]
    public async Task Settings_are_validated_on_create()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var response = await host.SendAsync(HttpMethod.Post, "/libraries",
            new { name = "M", type = ItemHost.Movies, folders = new[] { host.Folder("m") }, settings = new JsonObject { ["EpisodeOrdering"] = "tmdb.aired" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ItemErrors.SettingInvalid, await ItemHost.CodeAsync(response));
        var created = await host.CreateLibraryAsync("S", ItemHost.Shows, host.Folder("s"), new { Language = "de-DE" });
        Assert.Equal("de-DE", created.Settings["Language"]!.GetValue<string>());
    }
}
