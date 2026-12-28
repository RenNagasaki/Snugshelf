using Snugshelf.Core.Catalogue;
using System.Data.Common;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>The Discover detail page (D149): TMDB details, local people, image sizes of the pass-through, on both providers.</summary>
public sealed partial class DiscoverDetailsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string MovieJson = """
        {"adult": false, "id": 603, "title": "The Matrix", "original_title": "The Matrix", "original_language": "en",
         "tagline": "Welcome to the Real World.", "overview": "A hacker learns the truth.", "release_date": "1999-03-31", "runtime": 136,
         "genres": [{"id": 28, "name": "Action"}], "vote_average": 8.2, "vote_count": 26000, "poster_path": "/poster.jpg", "backdrop_path": "/backdrop.jpg",
         "images": {
           "backdrops": [{"file_path": "/b1.jpg", "iso_639_1": null, "width": 3840, "height": 2160}, {"file_path": "/b2.jpg", "iso_639_1": "en", "width": 1920, "height": 1080}],
           "posters": [{"file_path": "/p1.jpg", "iso_639_1": "en", "width": 2000, "height": 3000}]},
         "videos": {"results": [
           {"iso_639_1": "en", "name": "Teaser", "key": "teaser_0001", "site": "YouTube", "type": "Teaser", "official": false, "published_at": "2021-01-01T00:00:00.000Z"},
           {"iso_639_1": "en", "name": "Behind the scenes", "key": "featurette1", "site": "YouTube", "type": "Featurette", "official": true},
           {"iso_639_1": "en", "name": "Official Trailer", "key": "vKQi3bBA1y8", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2019-01-01T00:00:00.000Z"}]},
         "credits": {
           "cast": [
             {"id": 6384, "name": "Keanu Reeves", "profile_path": "/keanu.jpg", "character": "Neo", "order": 0},
             {"id": 530, "name": "Carrie-Anne Moss", "profile_path": "/carrie.jpg", "character": "Trinity", "order": 1}],
           "crew": [{"id": 9340, "name": "Lana Wachowski", "profile_path": "/lana.jpg", "department": "Directing", "job": "Director"}]},
         "release_dates": {"results": [
           {"iso_3166_1": "DE", "release_dates": [{"certification": "16", "type": 3}]},
           {"iso_3166_1": "US", "release_dates": [{"certification": "R", "type": 3}]},
           {"iso_3166_1": "FR", "release_dates": [{"certification": "12", "type": 3}]}]},
         "translations": {"translations": [
           {"iso_3166_1": "DE", "iso_639_1": "de", "data": {"title": "Matrix", "overview": "", "tagline": "Willkommen in der realen Welt."}},
           {"iso_3166_1": "US", "iso_639_1": "en", "data": {"title": "The Matrix", "overview": "A hacker learns the truth.", "tagline": "Welcome to the Real World."}}]}}
        """;

    private const string ShowJson = """
        {"adult": false, "id": 1399, "name": "Game of Thrones", "original_name": "Game of Thrones", "original_language": "en", "first_air_date": "2011-04-17",
         "episode_run_time": [], "vote_average": 8.4, "vote_count": 24000,
         "created_by": [{"id": 9813, "name": "David Benioff", "profile_path": "/benioff.jpg"}],
         "aggregate_credits": {
           "cast": [{"id": 22970, "name": "Peter Dinklage", "roles": [{"character": "Tyrion Lannister", "episode_count": 67}], "total_episode_count": 67, "order": 0}],
           "crew": [
             {"id": 47005, "name": "Alan Taylor", "jobs": [{"job": "Director", "episode_count": 7}], "total_episode_count": 7},
             {"id": 1223784, "name": "Bryan Cogman", "jobs": [{"job": "Writer", "episode_count": 11}], "total_episode_count": 11}]},
         "content_ratings": {"results": [{"iso_3166_1": "US", "rating": "TV-MA"}]}}
        """;

    private const string TrendingJson = """
        {"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/poster.jpg"}]}
        """;

    private static FakeWeb Web() => new FakeWeb()
        .JsonFor("/3/movie/603", "append_to_response=images", MovieJson)
        .JsonFor("/3/tv/1399", "append_to_response=images", ShowJson)
        .JsonFor("/3/movie/77", "append_to_response=images", """{"id": 77, "title": "Adult film", "adult": true}""")
        .Json("/3/trending/movie/week", TrendingJson);

    private static Task<HttpResponseMessage> DetailsAsync(ItemHost host, string path, Guid user) =>
        host.SendAsync(HttpMethod.Get, $"/discover/{path}/details", userId: user);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_movie_has_its_facts_gallery_trailers_and_local_people(DatabaseKind kind)
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var matrix = (await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Matrix (local)", Year: 1999)))[0];
        var user = await BrowseSeed.UserAsync(host, movies.Id);
        var keanu = new Person { Name = "K. Reeves", NameKey = "k reeves", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "6384" };
        var carrie = new Person { Name = "Carrie-Anne Moss", NameKey = "carrie anne moss", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "530", ProfilePath = "/old.jpg" };
        await using (var db = await host.ContextAsync())
        {
            db.ExternalIds.Add(new ExternalId { ItemId = matrix.Id, Provider = "tmdb", Value = "603" });
            db.People.AddRange(keanu, carrie);
            await db.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "movie/tmdb:603", user));

        Assert.Equal(
            ("The Matrix", "The Matrix", 1999, "Welcome to the Real World.", "A hacker learns the truth.", 136, "R", 18, 82, 26000),
            (view.Title, view.OriginalTitle, view.Year, view.Tagline, view.Overview, view.RuntimeMinutes, view.ContentRating, view.AgeRating, view.Rating, view.VoteCount));
        Assert.Equal(["Action"], view.Genres);
        Assert.Matches(@"^api/v1/images/tmdb/poster\.jpg\?st=[^&]+&size=w780$", view.PosterUrl);
        Assert.Matches(@"^api/v1/images/tmdb/backdrop\.jpg\?st=[^&]+&size=w1280$", view.BackdropUrl);
        Assert.Equal(
            [(TmdbImageKind.Backdrop, "b1", "w300", "w1280", 3840), (TmdbImageKind.Backdrop, "b2", "w300", "w1280", 1920), (TmdbImageKind.Poster, "p1", "w185", "w780", 2000)],
            view.Gallery.Select(g => (g.Kind, Name(g.Url), Size(g.ThumbUrl), Size(g.Url), g.Width ?? 0)));
        Assert.Equal([new DiscoverVideoView("vKQi3bBA1y8", "Official Trailer", "Trailer", "en"), new DiscoverVideoView("teaser_0001", "Teaser", "Teaser", "en")], view.Trailers);
        Assert.Equal(
            [(keanu.Id, "Keanu Reeves", CreditKind.Actor, "Neo"), (carrie.Id, "Carrie-Anne Moss", CreditKind.Actor, "Trinity")],
            view.Cast.Select(c => (c.PersonId, c.Name, c.Kind, c.Role)));
        Assert.StartsWith("api/v1/images/tmdb/keanu.jpg?st=", view.Cast[0].PhotoUrl, StringComparison.Ordinal);
        var lana = Assert.Single(view.Crew);
        Assert.Equal(("Lana Wachowski", CreditKind.Director, "Director"), (lana.Name, lana.Kind, lana.Role));

        // Existing people keep their name and photo, an empty photo is filled, a new person is inserted with the stamp.
        await using (var db = await host.ContextAsync())
        {
            var people = await db.People.AsNoTracking().OrderBy(p => p.ProviderKey).ToListAsync(Ct);
            Assert.Equal(
                [("530", "Carrie-Anne Moss", "/old.jpg"), ("6384", "K. Reeves", "/keanu.jpg"), ("9340", "Lana Wachowski", "/lana.jpg")],
                people.Select(p => (p.ProviderKey, p.Name, p.ProfilePath)));
            var added = people.Single(p => p.ProviderKey == "9340");
            Assert.Equal((lana.PersonId, "lana wachowski", " lana wachowski"), (added.Id, added.NameKey, added.SearchKey));
            Assert.All(people, p => Assert.NotNull(p.CatalogueSeenAt));
        }

        // itemId, watchlist and availability as the Discover list computes them.
        var listed = Assert.Single((await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, "/discover?category=movies&list=trending", userId: user))).Items);
        Assert.Equal((matrix.Id, false), (view.ItemId, view.Watchlist));
        Assert.Equal(listed.Availability, view.Availability);
        await host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "movie", catalogueId = "tmdb:603" }, user);
        Assert.True((await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "movie/tmdb:603", user))).Watchlist);

        // The age follows the region of the server language: DE has a table, FR does not.
        await host.ReadAsync<ServerSettingsBody>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" }));
        var german = await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "movie/tmdb:603", user));
        Assert.Equal(("Matrix", "Willkommen in der realen Welt.", "A hacker learns the truth.", "16", 16),
            (german.Title, german.Tagline, german.Overview, german.ContentRating, german.AgeRating));
        await host.ReadAsync<ServerSettingsBody>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "fr-FR" }));
        var french = await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "movie/tmdb:603", user));
        Assert.Equal(("The Matrix", "12", (int?)null), (french.Title, french.ContentRating, french.AgeRating));
        var query = Uri.UnescapeDataString(web.Requests.Last(r => r.Contains("/3/movie/603", StringComparison.Ordinal)));
        Assert.Contains("language=fr-FR&append_to_response=images,videos,credits,release_dates,translations&include_image_language=fr,null,en&include_video_language=en,fr,null", query, StringComparison.Ordinal);
    }

    private sealed record ServerSettingsBody(string MetadataLanguage);

    private static string Name(string url) => NamePattern().Match(url).Groups[1].Value;

    private static string Size(string url) => SizePattern().Match(url).Groups[1].Value;

    [GeneratedRegex(@"tmdb/([A-Za-z0-9_-]+)\.")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"[?&]size=(w\d+)")]
    private static partial Regex SizePattern();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_lists_its_creators_as_writers_first_and_has_no_runtime_without_episode_run_time(DatabaseKind kind)
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var user = await host.AddUserAsync();

        var view = await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "show/tmdb:1399", user));

        Assert.Equal(
            [("David Benioff", CreditKind.Writer, "Creator"), ("Bryan Cogman", CreditKind.Writer, "Writer"), ("Alan Taylor", CreditKind.Director, "Director")],
            view.Crew.Select(c => (c.Name, c.Kind, c.Role)));
        Assert.Equal([("Peter Dinklage", "Tyrion Lannister")], view.Cast.Select(c => (c.Name, c.Role)));
        Assert.Equal(((int?)null, "TV-MA", (int?)18, (Guid?)null), (view.RuntimeMinutes, view.ContentRating, view.AgeRating, view.ItemId));
        Assert.Empty(view.Trailers);
        Assert.Null(view.PosterUrl);
        await using var db = await host.ContextAsync();
        var ids = view.Cast.Concat(view.Crew).Select(c => c.PersonId).ToList();
        Assert.Equal(4, await db.People.CountAsync(p => ids.Contains(p.Id), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Adult_unknown_and_bad_titles_and_a_tmdb_outage_answer_with_their_codes(DatabaseKind kind)
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var user = await host.AddUserAsync();
        async Task<(HttpStatusCode, string?)> GetAsync(string path)
        {
            var response = await DetailsAsync(host, path, user);
            return (response.StatusCode, response.IsSuccessStatusCode ? null : await ItemHost.CodeAsync(response));
        }

        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await GetAsync("movie/tmdb:77"));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await GetAsync("movie/tmdb:404"));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found"), await GetAsync("movie/other:603"));
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), await GetAsync("movie/603"));
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), await GetAsync("movie/tmdb:abc"));
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), await GetAsync("movie/tmdb:0603"));
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), await GetAsync("person/tmdb:603"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/v1/discover/movie/tmdb:603/details", Ct)).StatusCode);
        web.Down = true;
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "metadata.provider_unavailable"), await GetAsync("movie/tmdb:603"));
        web.Down = false;
        Assert.Equal((HttpStatusCode.OK, (string?)null), await GetAsync("movie/tmdb:603"));
        await using var db = await host.ContextAsync();
        Assert.Equal(3, await db.People.CountAsync(Ct));
    }

    private const string LanguagesJson = """
        {"adult": false, "id": 700, "title": "Languages", "original_language": "en",
         "videos": {"results": [
           {"iso_639_1": null, "name": "No language", "key": "none_video1", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2024-01-01T00:00:00.000Z"},
           {"iso_639_1": "en", "name": "English", "key": "english_vid", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2020-01-01T00:00:00.000Z"},
           {"iso_639_1": "de", "name": "Deutsch", "key": "german_vid1", "site": "YouTube", "type": "Trailer", "official": false, "published_at": "2010-01-01T00:00:00.000Z"}]}}
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trailers_follow_the_audio_language_and_viewers_with_the_same_language_set_share_one_tmdb_call(DatabaseKind kind)
    {
        var web = new FakeWeb().JsonFor("/3/movie/700", "append_to_response=images", LanguagesJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        await host.ReadAsync<ServerSettingsBody>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" }));
        async Task<Guid> UserWithAudioAsync(string? audio)
        {
            var user = await host.AddUserAsync();
            if (audio is not null)
            {
                await using var db = await host.ContextAsync();
                var row = await db.Users.SingleAsync(u => u.Id == user, Ct);
                row.PlaybackPrefs = $$"""{"audioLang":"{{audio}}"}""";
                await db.SaveChangesAsync(Ct);
            }
            return user;
        }
        async Task<IEnumerable<string>> KeysAsync(Guid user) =>
            (await host.ReadAsync<DiscoverDetailsView>(await DetailsAsync(host, "movie/tmdb:700", user))).Trailers.Select(t => t.Key);
        int Calls() => web.Requests.Count(r => r.StartsWith("/3/movie/700", StringComparison.Ordinal));

        // German audio and no audio language (German server) both rank German first, then English, then no language.
        Assert.Equal(["german_vid1", "english_vid", "none_video1"], await KeysAsync(await UserWithAudioAsync("ger")));
        Assert.Equal(["german_vid1", "english_vid", "none_video1"], await KeysAsync(await UserWithAudioAsync(null)));
        // English audio has the same language set: the same cache entry, ranked English first.
        Assert.Equal(["english_vid", "german_vid1", "none_video1"], await KeysAsync(await UserWithAudioAsync("eng")));
        Assert.Equal(1, Calls());
        Assert.Contains("include_video_language=de,en,null", Uri.UnescapeDataString(web.Requests.Single(r => r.StartsWith("/3/movie/700", StringComparison.Ordinal))), StringComparison.Ordinal);

        // French audio is another set: its own TMDB call, French named in the filter.
        Assert.Equal(["german_vid1", "english_vid", "none_video1"], await KeysAsync(await UserWithAudioAsync("fre")));
        Assert.Equal(2, Calls());
        Assert.Contains("include_video_language=de,en,fr,null", Uri.UnescapeDataString(web.Requests.Last(r => r.StartsWith("/3/movie/700", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_tmdb_key_the_details_are_an_absent_feature(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, Web(), withTmdb: false));
        var response = await DetailsAsync(host, "movie/tmdb:603", await host.AddUserAsync());
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), (response.StatusCode, await ItemHost.CodeAsync(response)));
    }

    /// <summary>Counts writes to the table <c>Person</c> and can run a hook at the first matching commands (<see cref="HookTimes"/>).</summary>
    private sealed partial class PersonWrites : DbCommandInterceptor
    {
        private int _count;
        private int _fired;

        public int Count => Volatile.Read(ref _count);

        public Regex? HookOn { get; set; }

        /// <summary>Run the hook after the matching command executed (a read), otherwise right before it (a write).</summary>
        public bool HookAfter { get; set; }

        public int HookTimes { get; init; } = 1;

        public Func<Task>? Hook { get; set; }

        [GeneratedRegex("\\b(INSERT INTO|UPDATE|DELETE FROM)\\s+\"Person\"", RegexOptions.IgnoreCase)]
        private static partial Regex Write();

        private async Task SeeAsync(DbCommand command, bool executed)
        {
            if (!executed && Write().IsMatch(command.CommandText))
                Interlocked.Increment(ref _count);
            if (executed == HookAfter && Hook is { } hook && HookOn?.IsMatch(command.CommandText) == true && Interlocked.Increment(ref _fired) <= HookTimes)
                await hook();
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await SeeAsync(command, false);
            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            await SeeAsync(command, true);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await SeeAsync(command, false);
            return result;
        }
    }

    private Task<ItemHost> StartAsync(DatabaseKind kind, FakeWeb web, PersonWrites writes) =>
        ItemHost.StartAsync(kind, postgres, s =>
        {
            FakeProviders.Use(s, web);
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), writes)));
        });

    private static async Task<ItemViewer> ViewerAsync(ItemHost host, Guid user) =>
        (await host.Host.Services.GetRequiredService<ItemService>().ViewerAsync(user, false, Ct))!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_repeat_view_within_a_day_writes_nothing_and_a_day_later_stamps_again(DatabaseKind kind)
    {
        var writes = new PersonWrites();
        await using var host = await StartAsync(kind, Web(), writes);
        var discover = host.Host.Services.GetRequiredService<DiscoverService>();
        var viewer = await ViewerAsync(host, await host.AddUserAsync());

        Assert.Equal(200, (await discover.DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct)).Status);
        var afterFirst = writes.Count;
        Assert.True(afterFirst > 0);
        Assert.Equal(200, (await discover.DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct)).Status);
        Assert.Equal(afterFirst, writes.Count);

        var old = DateTimeOffset.UtcNow.AddDays(-2);
        await using (var db = await host.ContextAsync())
            await db.People.ExecuteUpdateAsync(s => s.SetProperty(p => p.CatalogueSeenAt, old), Ct);
        var before = writes.Count;
        Assert.Equal(200, (await discover.DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct)).Status);
        Assert.Equal(before + 1, writes.Count);
        await using (var db = await host.ContextAsync())
            Assert.All(await db.People.Select(p => p.CatalogueSeenAt).ToListAsync(Ct), seen => Assert.True(seen > old.AddDays(1)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_first_views_create_each_person_once(DatabaseKind kind)
    {
        var arrived = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Both views have read "no such person" before either inserts; the provider call itself is shared (D176).
        var writes = new PersonWrites
        {
            HookOn = ReadPattern(),
            HookAfter = true,
            HookTimes = 2,
            Hook = async () =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                    both.TrySetResult();
                await both.Task.WaitAsync(ItemHost.Wait, Ct);
            },
        };
        await using var host = await StartAsync(kind, Web(), writes);
        var discover = host.Host.Services.GetRequiredService<DiscoverService>();
        var first = await ViewerAsync(host, await host.AddUserAsync());
        var second = await ViewerAsync(host, await host.AddUserAsync());

        var views = await Task.WhenAll(
            Task.Run(() => discover.DetailsAsync(first, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct), Ct),
            Task.Run(() => discover.DetailsAsync(second, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct), Ct));

        Assert.Equal([200, 200], views.Select(v => v.Status));
        Assert.Equal(views[0].Value!.Cast.Select(c => c.PersonId), views[1].Value!.Cast.Select(c => c.PersonId));
        await using var db = await host.ContextAsync();
        Assert.Equal(
            [("530", 1), ("6384", 1), ("9340", 1)],
            (await db.People.Select(p => p.ProviderKey!).ToListAsync(Ct)).GroupBy(t => t).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_unique_race_on_insert_rereads_and_answers_with_the_rows_of_the_other_view(DatabaseKind kind)
    {
        var writes = new PersonWrites { HookOn = ReadPattern(), HookAfter = true };
        await using var host = await StartAsync(kind, Web(), writes);
        var other = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "6384" };
        writes.Hook = async () =>
        {
            await using var db = await host.ContextAsync();
            db.People.Add(other);
            await db.SaveChangesAsync(Ct);
        };
        var viewer = await ViewerAsync(host, await host.AddUserAsync());

        var view = await host.Host.Services.GetRequiredService<DiscoverService>().DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct);

        Assert.Equal(200, view.Status);
        Assert.Equal(other.Id, view.Value!.Cast[0].PersonId);
        await using var context = await host.ContextAsync();
        Assert.Equal(["530", "6384", "9340"], await context.People.OrderBy(p => p.ProviderKey).Select(p => p.ProviderKey!).ToListAsync(Ct));
    }

    [GeneratedRegex("\"CatalogueSeenAt\"\\s+FROM\\s+\"Person\"", RegexOptions.IgnoreCase)]
    private static partial Regex ReadPattern();

    [GeneratedRegex("UPDATE\\s+\"Person\".*CatalogueSeenAt", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StampPattern();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_stamp_that_hits_a_person_housekeeping_just_deleted_inserts_it_again(DatabaseKind kind)
    {
        var writes = new PersonWrites { HookOn = StampPattern() };
        await using var host = await StartAsync(kind, Web(), writes);
        var discover = host.Host.Services.GetRequiredService<DiscoverService>();
        var viewer = await ViewerAsync(host, await host.AddUserAsync());
        Assert.Equal(200, (await discover.DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct)).Status);
        await using (var db = await host.ContextAsync())
            await db.People.ExecuteUpdateAsync(s => s.SetProperty(p => p.CatalogueSeenAt, DateTimeOffset.UtcNow.AddDays(-2)), Ct);
        writes.Hook = async () =>
        {
            await using var db = await host.ContextAsync();
            await db.People.Where(p => p.ProviderKey == "9340").ExecuteDeleteAsync(Ct);
        };

        var view = await discover.DetailsAsync(viewer, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("603"), Ct);

        Assert.Equal(200, view.Status);
        var lana = Assert.Single(view.Value!.Crew);
        await using var context = await host.ContextAsync();
        var row = await context.People.AsNoTracking().SingleAsync(p => p.ProviderKey == "9340", Ct);
        Assert.Equal((lana.PersonId, "Lana Wachowski", "/lana.jpg"), (row.Id, row.Name, row.ProfilePath));
        Assert.Equal(3, await context.People.CountAsync(Ct));
    }

    [Fact]
    public async Task The_pass_through_serves_each_size_with_its_bytes_and_binds_the_token_to_the_size()
    {
        var web = new FakeWeb();
        var sizes = new[] { "w185", "w300", "w780", "w1280" };
        var bytes = sizes.ToDictionary(s => s, s => FakeWeb.Png(int.Parse(s[1..], System.Globalization.CultureInfo.InvariantCulture) / 10, 10, SKColors.Red));
        foreach (var (size, body) in bytes)
            web.Bytes($"/t/p/{size}/img.jpg", body);
        var big = new byte[5 * 1024 * 1024];
        web.Bytes("/t/p/w1280/big.jpg", big);
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var user = await host.AddUserAsync();
        var posters = host.Host.Services.GetRequiredService<CandidatePosters>();
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        async Task<(HttpStatusCode Status, byte[]? Body, string? Code)> GetAsync(string url)
        {
            var response = await host.Client.GetAsync("/" + url.TrimStart('/'), Ct);
            return response.IsSuccessStatusCode
                ? (response.StatusCode, await response.Content.ReadAsByteArrayAsync(Ct), null)
                : (response.StatusCode, null, await ItemHost.CodeAsync(response));
        }

        var urls = new (TmdbImageKind Kind, string Size)[]
        {
            (TmdbImageKind.Backdrop, "w300"), (TmdbImageKind.Backdrop, "w780"), (TmdbImageKind.Backdrop, "w1280"),
            (TmdbImageKind.Poster, "w185"), (TmdbImageKind.Poster, "w780"), (TmdbImageKind.Profile, "w185"),
        }.Select(u => (u.Size, Url: posters.DiscoverUrlFor(user, 0, TmdbIds.ProviderId, "/img.jpg", u.Kind, u.Size)!)).ToList();
        foreach (var (size, url) in urls)
        {
            var (status, body, _) = await GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(bytes[size], body);
            Assert.Equal(bytes[size], (await GetAsync(url)).Body);
        }
        var calls = web.Calls;
        foreach (var (size, url) in urls)
            Assert.Equal(bytes[size], (await GetAsync(url)).Body);
        Assert.Equal(calls, web.Calls);
        Assert.Equal(4, calls);

        // An old Discover token (before sizes) is w185 and only w185.
        var legacy = $"api/v1/images/tmdb/img.jpg?st={Uri.EscapeDataString(signer.SignProviderImage(user, 0, "tmdb-discover:/img.jpg"))}";
        Assert.Equal(bytes["w185"], (await GetAsync(legacy)).Body);
        var legacyAsW780 = await GetAsync(legacy + "&size=w780");
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (legacyAsW780.Status, legacyAsW780.Code));

        var w780 = urls.First(u => u.Size == "w780").Url;
        var otherSize = await GetAsync(w780.Replace("size=w780", "size=w1280", StringComparison.Ordinal));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), (otherSize.Status, otherSize.Code));
        var unknownSize = await GetAsync(w780.Replace("size=w780", "size=w500", StringComparison.Ordinal));
        Assert.Equal((HttpStatusCode.BadRequest, "image.path_invalid"), (unknownSize.Status, unknownSize.Code));
        Assert.Throws<ArgumentOutOfRangeException>(() => posters.DiscoverUrlFor(user, 0, TmdbIds.ProviderId, "/img.jpg", TmdbImageKind.Profile, "w780"));
        Assert.Throws<ArgumentOutOfRangeException>(() => posters.DiscoverUrlFor(user, 0, TmdbIds.ProviderId, "/img.jpg", TmdbImageKind.Backdrop, "w185"));

        // An image above the entry limit is served but not kept, the cache stays within its bound.
        var bigUrl = posters.DiscoverUrlFor(user, 0, TmdbIds.ProviderId, "/big.jpg", TmdbImageKind.Backdrop, "w1280")!;
        calls = web.Calls;
        Assert.Equal(big.Length, (await GetAsync(bigUrl)).Body!.Length);
        Assert.Equal(big.Length, (await GetAsync(bigUrl)).Body!.Length);
        Assert.Equal(calls + 2, web.Calls);
        Assert.Equal(bytes.Values.Sum(b => (long)b.Length), posters.Cache.Bytes);
        Assert.InRange(posters.Cache.Bytes, 1, TmdbImageCache.DefaultMaxBytes);
    }
}
