using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Views.Golden;

/// <summary>
/// The fixed data set of the golden views: a fake clock, the users Jane (the viewer), Bob (reviews and recommends) and
/// Carl (blocked by Jane) with fixed ids and names, the libraries Filme, Privat (hidden from Jane), Serien (show with
/// specials, two seasons and episodes), Clips and YouTube (live through <see cref="FakeYouTube"/>, linked for Jane), and
/// the per-user rows the built-in routes read. <see cref="Names"/> maps every seeded id to a stable token. With the
/// catalogue (<see cref="GoldenCatalogue"/>) also TMDB and AniList answers, the library Anime (Frieren), TMDB ids on
/// Arrival, Verborgen, Dark, Frieren and Amy Adams, and Jane's wish for Severance; without it no catalogue provider.
/// </summary>
internal sealed class GoldenScene : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    public static readonly Guid JaneId = new("00000000-0000-0000-0000-00000000a001");
    public static readonly Guid BobId = new("00000000-0000-0000-0000-00000000a002");
    public static readonly Guid CarlId = new("00000000-0000-0000-0000-00000000a003");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Dictionary<Guid, string> _names = [];
    private readonly Dictionary<string, Genre> _genres = new(StringComparer.Ordinal);
    private int _fixedCount;

    private readonly bool _catalogue;

    private GoldenScene(ItemHost host, bool catalogue) => (Host, _catalogue) = (host, catalogue);

    public ItemHost Host { get; }

    public ViewTestKit Kit { get; private set; } = null!;

    public KitUser Jane { get; } = new(JaneId, Admin: false);

    public KitUser Admin => new(Host.AdminId, Admin: true);

    public IReadOnlyDictionary<Guid, string> Names => _names;

    public Guid Movies { get; private set; }

    public Guid Hidden { get; private set; }

    public Guid Shows { get; private set; }

    public Guid Clips { get; private set; }

    public Guid YouTube { get; private set; }

    public Guid Arrival { get; private set; }

    public Guid Dune { get; private set; }

    public Guid HiddenMovie { get; private set; }

    public Guid Dark { get; private set; }

    public Guid Specials { get; private set; }

    public Guid Season1 { get; private set; }

    public Guid Season2 { get; private set; }

    public Guid Special1 { get; private set; }

    public Guid Episode1x2 { get; private set; }

    public Guid Clip { get; private set; }

    public Guid Person { get; private set; }

    public Guid Collection { get; private set; }

    public Guid Playlist { get; private set; }

    public Guid Channel { get; private set; }

    public Guid Anime { get; private set; }

    public static async Task<GoldenScene> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool catalogue = false)
    {
        var time = new FakeTimeProvider(Start);
        var fake = YouTubeFake();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            YouTubeHosts.Configure(s, fake, time);
            s.AddSingleton<IHomeSeedSource>(new FixedSeed());
            if (catalogue)
                GoldenCatalogue.Use(s, GoldenCatalogue.Tmdb(), GoldenCatalogue.AniList(), time);
        });
        var scene = new GoldenScene(host, catalogue);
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

    private static FakeYouTube YouTubeFake()
    {
        var fake = new FakeYouTube { Subscriptions = [new(YouTubeHosts.ChannelA, "Kochkanal", Start.AddYears(-1))] };
        fake.Feed(YouTubeHosts.ChannelA, "Kochkanal", null, ("vidAAAAAAA1", "Pasta", Start.AddDays(-1)), ("vidAAAAAAA2", "Brot", Start.AddDays(-2)));
        fake.Uploads[YouTubeHosts.ChannelA] = [new("vidAAAAAAA1", "Pasta", Start.AddDays(-1))];
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Später", [new("vidAAAAAAA1", "Pasta", Start)]);
        return fake;
    }

    private Guid Name(Guid id, string name)
    {
        _names[id] = name;
        return id;
    }

    /// <summary>The next fixed id of the scene, named <paramref name="name"/>.</summary>
    private Guid Fixed(string name) => Name(new Guid($"00000000-0000-0000-0000-{0xb000 + ++_fixedCount:x12}"), name);

    /// <summary>Like <see cref="BrowseSeed.AddAsync"/> with a fixed id: the surprise pick and every id tie-break depend on the ids.</summary>
    private Guid Item(SnugshelfDbContext db, Guid libraryId, string name, SeedItem seed)
    {
        var added = seed.AddedAt ?? Start;
        var item = new Item
        {
            Id = Fixed(name), LibraryId = libraryId, Kind = seed.Kind ?? VideoKinds.Movie, Title = seed.Title, SortTitle = seed.Title, Year = seed.Year,
            Rating = seed.Rating, AddedAt = added, CreatedAt = added, UpdatedAt = added, ParentId = seed.ParentId, IndexNumber = seed.Index,
        };
        db.Items.Add(item);
        foreach (var genreName in seed.Genres ?? [])
        {
            var genreKey = MetadataLinks.Key(genreName);
            if (!_genres.TryGetValue(genreKey, out var genre))
            {
                _genres[genreKey] = genre = new Genre { Id = Fixed("genre-" + genreName.ToLowerInvariant().Replace(' ', '-')), Name = genreName, NameKey = genreKey };
                db.Genres.Add(genre);
            }
            db.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = genre.Id });
        }
        var version = 0;
        foreach (var (width, height) in seed.Versions ?? [])
            db.MediaVersions.Add(new MediaVersion { Id = Fixed($"{name}-v{++version}"), ItemId = item.Id, Width = width, Height = height });
        return item.Id;
    }

    private async Task SeedAsync()
    {
        Name(Host.AdminId, "admin");
        await using (var db = await Host.ContextAsync())
        {
            foreach (var (id, name) in new[] { (JaneId, "Jane"), (BobId, "Bob"), (CarlId, "Carl") })
            {
                db.Users.Add(new User { Id = id, Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CreatedAt = Start.AddYears(-1) });
                Name(id, name.ToLowerInvariant());
            }
            await db.SaveChangesAsync(Ct);
        }

        Movies = Name((await Host.CreateLibraryAsync("Filme", LibraryTypeNames.Movies, Host.Folder("movies"))).Id, "lib-movies");
        Hidden = Name((await Host.CreateLibraryAsync("Privat", LibraryTypeNames.Movies, Host.Folder("private"))).Id, "lib-private");
        Shows = Name((await Host.CreateLibraryAsync("Serien", LibraryTypeNames.Shows, Host.Folder("shows"))).Id, "lib-shows");
        Clips = Name((await Host.CreateLibraryAsync("Clips", LibraryTypeNames.Clips, Host.Folder("clips"))).Id, "lib-clips");
        YouTube = Name((await YouTubeHosts.CreateLibraryAsync(Host)).Id, "lib-youtube");
        await YouTubeHosts.ConfigureClientAsync(Host);
        await AccessAsync(JaneId, Movies, Shows, Clips, YouTube);
        await AccessAsync(BobId, Movies, Shows);
        await AccessAsync(CarlId, Movies);

        await using (var db = await Host.ContextAsync())
        {
            Arrival = Item(db, Movies, "arrival", new SeedItem("Arrival", Year: 2016, Rating: 8, AddedAt: Start.AddDays(-3), Genres: ["Science Fiction"], Versions: [(1920, 1080)]));
            Item(db, Movies, "casablanca", new SeedItem("Casablanca", Year: 1942, Rating: 9, AddedAt: Start.AddDays(-30), Genres: ["Drama"]));
            Dune = Item(db, Movies, "dune", new SeedItem("Dune", Year: 2021, Rating: 7, AddedAt: Start.AddDays(-2), Genres: ["Science Fiction"], Versions: [(1920, 1080), (3840, 2160)]));
            HiddenMovie = Item(db, Hidden, "hidden-movie", new SeedItem("Verborgen",Year: 2020, AddedAt: Start.AddDays(-4)));
            Dark = Item(db, Shows, "dark", new SeedItem("Dark", VideoKinds.Show, Year: 2017, AddedAt: Start.AddDays(-5), Genres: ["Drama"]));
            Specials = Item(db, Shows, "dark-s0", new SeedItem("Specials", VideoKinds.Season, ParentId: Dark, Index: 0, AddedAt: Start.AddDays(-5)));
            Season1 = Item(db, Shows, "dark-s1", new SeedItem("Staffel 1", VideoKinds.Season, ParentId: Dark, Index: 1, AddedAt: Start.AddDays(-5)));
            Season2 = Item(db, Shows, "dark-s2", new SeedItem("Staffel 2", VideoKinds.Season, ParentId: Dark, Index: 2, AddedAt: Start.AddDays(-5)));
            Special1 = Item(db, Shows, "dark-s0e1", new SeedItem("Hinter der Kamera", VideoKinds.Episode, ParentId: Specials, Index: 1, AddedAt: Start.AddDays(-5), Versions: [(1920, 1080)]));
            var episode1x1 = Item(db, Shows, "dark-s1e1", new SeedItem("Geheimnisse", VideoKinds.Episode, ParentId: Season1, Index: 1, AddedAt: Start.AddDays(-5), Versions: [(1920, 1080)]));
            Episode1x2 = Item(db, Shows, "dark-s1e2", new SeedItem("Lügen", VideoKinds.Episode, ParentId: Season1, Index: 2, AddedAt: Start.AddDays(-5), Versions: [(1920, 1080)]));
            Item(db, Shows, "dark-s2e1", new SeedItem("Anfänge und Enden", VideoKinds.Episode, ParentId: Season2, Index: 1, AddedAt: Start.AddDays(-5), Versions: [(1920, 1080)]));
            Clip = Item(db, Clips, "clip", new SeedItem("Urlaub", VideoKinds.Clip, AddedAt: Start.AddDays(-6), Versions: [(1280, 720)]));

            db.ItemImages.Add(new ItemImage { Id = Fixed("image-arrival-poster"), ItemId = Arrival, Kind = ImageKind.Poster, Path = "posters/arrival.jpg" });
            db.ExternalIds.Add(new ExternalId { ItemId = Arrival, Provider = "tmdb", Value = "329865" });
            Person = Fixed("amy-adams");
            db.People.Add(new Person { Id = Person, Name = "Amy Adams", NameKey = "AMY ADAMS" });
            db.Credits.Add(new Credit { ItemId = Arrival, PersonId = Person, Kind = CreditKind.Actor, Role = "Louise Banks", Order = 0 });
            db.UserItemStates.AddRange(
                new UserItemState { UserId = JaneId, ItemId = episode1x1, Watched = true, LastPlayedAt = Start.AddDays(-2), PlayCount = 1 },
                new UserItemState
                {
                    UserId = JaneId, ItemId = Episode1x2, LastPlayedAt = Start.AddDays(-1), PlayCount = 1, PositionTicks = TimeSpan.FromSeconds(600).Ticks,
                });
            db.KeepMarks.Add(new KeepMark { Id = Fixed("keep-dune"), ItemId = Dune, UserId = JaneId, CreatedAt = Start, ExpiresAt = Start.AddDays(3) });
            db.PlayEvents.Add(new PlayEvent { Id = Fixed("play-arrival"), UserId = JaneId, ItemId = Arrival, PlayedAt = Start.AddHours(-2), Origin = PlayOrigin.Session });
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = await Host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == Episode1x2).ExecuteUpdateAsync(s => s.SetProperty(i => i.Runtime, TimeSpan.FromSeconds(1200)), Ct);
            // ItemHost stores the admin's NameKey in lower case, which sorts differently on SQLite and Postgres.
            await db.Users.Where(u => u.Id == Host.AdminId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Name, "Admin").SetProperty(u => u.NameKey, User.NormalizeName("Admin")), Ct);
        }

        Ok(await Host.SendAsync(HttpMethod.Put, $"/items/{Arrival}/state", new { favorite = true }, JaneId));
        Ok(await Host.SendAsync(HttpMethod.Put, $"/items/{Dune}/state", new { watchlist = true }, JaneId));
        Name((await SocialSeed.ReviewAsync(Host, Arrival, BobId, "Großartig.")).Id, "review-bob");
        Name((await SocialSeed.ReviewAsync(Host, Arrival, JaneId, "Meine Meinung.")).Id, "review-jane");
        Name(await SocialSeed.RecommendAsync(Host, BobId, Arrival, JaneId, "Musst du sehen."), "recommendation");
        Assert.Equal(HttpStatusCode.NoContent, (await Host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{CarlId}", null, JaneId)).StatusCode);

        using (var created = await Host.SendAsync(HttpMethod.Post, "/collections",
                   new { libraryId = Movies, name = "Abend", kind = "manual", itemIds = new[] { Arrival, Dune } }, JaneId))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Collection = Name(System.Text.Json.Nodes.JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<Guid>(), "collection");
        }
        var playlist = await Host.ReadAsync<PlaylistView>(await Host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Kinoabend", itemIds = new[] { Arrival, Dune } }, JaneId), HttpStatusCode.Created);
        Playlist = Name(playlist.Id, "playlist");
        foreach (var entry in playlist.Entries)
            Name(entry.EntryId, "playlist-entry-" + _names[entry.Item.Id]);

        Channel = Name(await ChannelAsync("Kino"), "channel");
        var own = Name(await ChannelAsync("Nachrichten"), "channel-jane");
        await using (var db = await Host.ContextAsync())
        {
            await db.Channels.Where(c => c.Id == Channel || c.Id == own).ExecuteUpdateAsync(s => s.SetProperty(c => c.RatingStale, false), Ct);
            await db.Channels.Where(c => c.Id == own).ExecuteUpdateAsync(s => s.SetProperty(c => c.OwnerUserId, JaneId), Ct);
        }

        await YouTubeHosts.SeedLinkAsync(Host, JaneId, Start.AddDays(-1));
        if (_catalogue)
            await SeedCatalogueAsync();
        BrowseSeed.InvalidateVisibility(Host);
        Kit = await ViewTestKit.CreateAsync(Host.Host, Host.Client, Jane.Auth);
    }

    private async Task SeedCatalogueAsync()
    {
        Anime = Name((await Host.CreateLibraryAsync("Anime", LibraryTypeNames.Shows, Host.Folder("anime"), new { Anime = true })).Id, "lib-anime");
        await AccessAsync(JaneId, Movies, Shows, Clips, YouTube, Anime);
        await using (var db = await Host.ContextAsync())
        {
            var frieren = Item(db, Anime, "frieren", new SeedItem("Frieren", VideoKinds.Show, Year: 2023, AddedAt: Start.AddDays(-7), Genres: ["Animation"]));
            db.ExternalIds.AddRange(
                new ExternalId { ItemId = HiddenMovie, Provider = "tmdb", Value = GoldenCatalogue.HiddenMovieTmdb },
                new ExternalId { ItemId = Dark, Provider = "tmdb", Value = GoldenCatalogue.DarkTmdb },
                new ExternalId { ItemId = frieren, Provider = "tmdb", Value = GoldenCatalogue.FrierenTmdb });
            await db.SaveChangesAsync(Ct);
            await db.People.Where(p => p.Id == Person)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ProviderId, "tmdb").SetProperty(p => p.ProviderKey, GoldenCatalogue.AmyAdamsTmdb), Ct);
        }
        await Host.Host.Services.GetRequiredService<AnimeMappingStore>()
            .ReplaceAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(GoldenCatalogue.Mapping)), Ct);
        Ok(await Host.SendAsync(HttpMethod.Put, "/discover/watchlist", new { kind = "show", catalogueId = "tmdb:" + GoldenCatalogue.SeveranceTmdb }, JaneId));
    }

    private async Task<Guid> ChannelAsync(string name) =>
        (await Host.ReadAsync<ChannelView>(await Host.SendAsync(HttpMethod.Post, "/channels", new
        {
            name,
            visibility = "allUsers",
            playback = "default",
            profileKey = "1080p",
            subtitleRule = "off",
            timeZone = "UTC",
        }), HttpStatusCode.Created)).Id;

    private async Task AccessAsync(Guid user, params Guid[] libraryIds) =>
        Ok(await Host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds }));

    private static void Ok(HttpResponseMessage response)
    {
        using (response)
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}");
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>The seed routes draw when the route carries none (library start, <c>surprise</c> without <c>seed</c>).</summary>
internal sealed class FixedSeed : IHomeSeedSource
{
    public int Next() => 11;
}
