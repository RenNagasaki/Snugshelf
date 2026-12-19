using Snugshelf.Core.Catalogue;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Views.Catalogue;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Streaming.Trickplay;

namespace Snugshelf.IntegrationTests.Etags;

/// <summary>
/// One host on a fake clock with data behind every row of the ETag table in <c>src/Snugshelf.Server/Api/etags.CLAUDE.md</c>:
/// a movie and a show with posters, a person with a TMDB photo, avatars for the admin and a second user, a play event,
/// a collection, a playlist, a review, a recommendation, a request, a watchlist wish, a channel with a logo and two preview
/// frames of the movie, a second movie the movie's TMDB recommendations name; TMDB is a <see cref="FakeWeb"/> that knows the
/// trending list, the movie search, movie 603 with its recommendations and person 500.
/// The show has no external id, so it is unmatched. The caller of every row is the admin.
/// </summary>
internal sealed class EtagScene : IAsyncDisposable
{
    /// <summary>90 minutes before an image window boundary (UTC midnight) and far from the nightly chain (03:00).</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 13, 22, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private EtagScene(ItemHost host, FakeTimeProvider time)
    {
        Host = host;
        Time = time;
    }

    public ItemHost Host { get; }

    public FakeTimeProvider Time { get; }

    public Guid MovieLibraryId { get; private set; }

    public Guid ShowLibraryId { get; private set; }

    public Guid MovieId { get; private set; }

    public Guid ShowId { get; private set; }

    public Guid PersonId { get; private set; }

    public Guid CollectionId { get; private set; }

    public Guid PlaylistId { get; private set; }

    public Guid RequestId { get; private set; }

    public Guid ChannelId { get; private set; }

    public static async Task<EtagScene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var time = new FakeTimeProvider(Start);
        var web = new FakeWeb()
            .Json("/3/trending/movie/week", """
                {"page": 1, "total_pages": 1, "results": [
                  {"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "poster_path": "/fight.jpg"}]}
                """)
            .Json("/3/movie/603", """{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "original_language": "en", "genres": [{"id": 28}]}""")
            .JsonFor("/3/movie/603", "append_to_response=images", """
                {"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "backdrop_path": "/backdrop.jpg",
                 "images": {"backdrops": [{"file_path": "/b1.jpg", "width": 1920, "height": 1080}], "posters": []}}
                """)
            .Json("/3/movie/603/recommendations", """{"results": [{"id": 604, "media_type": "movie", "title": "The Matrix Reloaded"}]}""")
            .Json("/3/search/movie", """{"results": [{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg"}]}""")
            .Json("/3/person/500", """{"id": 500, "name": "Keanu Reeves", "biography": "An actor."}""")
            .Json("/3/person/500/combined_credits", """
                {"id": 500, "cast": [{"id": 603, "media_type": "movie", "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg"}], "crew": []}
                """);
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(time);
            FakeProviders.Use(s, web);
        });
        var scene = new EtagScene(host, time);
        try
        {
            await scene.SeedAsync();
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
        return scene;
    }

    private async Task SeedAsync()
    {
        var movies = await Host.CreateLibraryAsync("Movies", ItemHost.Movies, Host.Folder("movies"));
        var shows = await Host.CreateLibraryAsync("Shows", ItemHost.Shows, Host.Folder("shows"));
        MovieLibraryId = movies.Id;
        ShowLibraryId = shows.Id;
        var movie = await Host.AddItemAsync(movies.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(Host.Folder("movies"), "matrix.mkv"));
        var reloaded = await Host.AddItemAsync(movies.Id, VideoKinds.Movie, "The Matrix Reloaded");
        var show = await Host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var season = await Host.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        await Host.AddItemAsync(shows.Id, VideoKinds.Episode, "Secrets", parentId: season.Id, index: 1, file: Path.Combine(Host.Folder("shows"), "dark.mkv"));
        MovieId = movie.Id;
        ShowId = show.Id;
        var friend = await Host.AddUserAsync();
        var blocked = await Host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await Host.SendAsync(HttpMethod.Put, $"/users/{friend}/libraries", new { libraryIds = new[] { movies.Id } })).StatusCode);

        var person = new Person { Name = "Keanu Reeves", NameKey = "keanu reeves", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", ProfilePath = "/keanu.jpg" };
        var channel = new Channel
        {
            Number = 1, Name = "Channel 1", OwnerUserId = Host.AdminId, Visibility = ChannelVisibility.AllUsers, Playback = ChannelPlayback.Default,
            Seed = 42, Epoch = Start, TimeZone = "UTC", ProfileKey = "1080p", CreatedAt = Start, UpdatedAt = Start, Version = 1, ScheduleVersion = 1,
            LogoHash = "abc123",
        };
        var request = new MediaRequest
        {
            UserId = Host.AdminId, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", Title = "The Matrix", Year = 1999, PosterPath = "/matrix.jpg",
            Status = MediaRequestStatus.Pending, CreatedAt = Start,
        };
        await using (var db = await Host.ContextAsync())
        {
            db.ItemImages.AddRange(
                new ItemImage { ItemId = movie.Id, Kind = ImageKind.Poster, Path = "posters/matrix.jpg" },
                new ItemImage { ItemId = reloaded.Id, Kind = ImageKind.Poster, Path = "posters/reloaded.jpg" },
                new ItemImage { ItemId = show.Id, Kind = ImageKind.Poster, Path = "posters/dark.jpg" },
                new ItemImage { ItemId = season.Id, Kind = ImageKind.Poster, Path = "posters/dark-s1.jpg" });
            db.ExternalIds.AddRange(
                new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "603" },
                new ExternalId { ItemId = reloaded.Id, Provider = "tmdb", Value = "604" });
            db.People.Add(person);
            db.Credits.Add(new Credit { ItemId = movie.Id, PersonId = person.Id, Kind = CreditKind.Actor, Order = 0 });
            foreach (var user in db.Users.Where(u => u.Id == Host.AdminId || u.Id == friend || u.Id == blocked))
                user.AvatarFile = $"user-{user.Id:D}-0123abcd.webp";
            db.PlayEvents.Add(new PlayEvent { UserId = Host.AdminId, ItemId = movie.Id, PlayedAt = Start.AddHours(-1), Origin = PlayOrigin.Session });
            db.MediaRequests.Add(request);
            db.WatchlistWishes.Add(new WatchlistWish
            {
                UserId = Host.AdminId, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "550", Title = "Fight Club", Year = 1999, PosterPath = "/fight.jpg", AddedAt = Start,
            });
            db.Channels.Add(channel);
            await db.SaveChangesAsync(Ct);
            var version = await db.MediaVersions.SingleAsync(v => v.ItemId == movie.Id, Ct);
            version.TrickplayCount = 2;
            await db.SaveChangesAsync(Ct);
            var frames = Host.Host.Services.GetRequiredService<TrickplayFiles>();
            Directory.CreateDirectory(frames.DirectoryOf(version.Id));
            foreach (var index in new[] { 0, 1 })
                await File.WriteAllBytesAsync(frames.FrameOf(version.Id, index), [1], Ct);
        }
        PersonId = person.Id;
        RequestId = request.Id;
        ChannelId = channel.Id;

        CollectionId = (await Host.ReadAsync<IdOnly>(await Host.SendAsync(HttpMethod.Post, "/collections",
            new { libraryId = movies.Id, name = "Favourites", kind = "manual", itemIds = new[] { movie.Id } }), HttpStatusCode.Created)).Id;
        PlaylistId = (await Host.ReadAsync<IdOnly>(await Host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Evening", itemIds = new[] { movie.Id } }), HttpStatusCode.Created)).Id;
        Assert.Equal(HttpStatusCode.OK, (await Host.SendAsync(HttpMethod.Put, $"/items/{movie.Id}/reviews/me", new { text = "Still great." })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Host.SendAsync(HttpMethod.Post, "/recommendations",
            new { itemId = movie.Id, userIds = new[] { Host.AdminId } }, userId: friend)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{blocked}", null)).StatusCode);
    }

    /// <summary>GET as the admin with an optional <c>If-None-Match</c> and <c>Snugshelf-Catalogue</c>.</summary>
    public async Task<HttpResponseMessage> GetAsync(string url, string? ifNoneMatch = null, string? catalogue = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
        request.Headers.Authorization = TestAuth.Admin(Host.AdminId);
        if (catalogue is not null)
            request.Headers.Add(ClientCatalogueContext.HeaderName, catalogue);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await Host.Client.SendAsync(request, Ct);
    }

    /// <summary>Moves the clock past the next image window boundary (UTC midnight), still before the nightly chain.</summary>
    public void CrossImageWindow() => Time.Advance(TimeSpan.FromHours(2));

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private sealed record IdOnly(Guid Id);
}
