using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUpgrade;

/// <summary>
/// The titles of the upgrade tests as the scanner leaves them (<see cref="AddScannedAsync"/>), the NFO files and pictures
/// next to them, the TMDB that knows them (<see cref="Web"/>) and what a refresh stored of them, as text
/// (<see cref="StoredAsync"/>). Ids, type names, kinds and settings are literals of the stored format.
/// </summary>
internal static class UpgradeScene
{
    public const string MovieSettings = """{"Anime":true}""";
    public const string ShowSettings = """{"EpisodeOrdering":"tmdb.aired","MetadataProviders":["tmdb"]}""";
    public const string GermanSettings = """{"Language":"de-DE"}""";
    public const string FileOrdering = """{"EpisodeOrdering":"file"}""";

    public static readonly DateTimeOffset ScannedAt = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);

    public static readonly Guid Movies = Id(1);
    public static readonly Guid Shows = Id(2);
    public static readonly Guid GermanShows = Id(3);

    public static readonly Guid Heat = Id(11);
    public static readonly Guid Akira = Id(12);
    public static readonly Guid Dark = Id(21);
    public static readonly Guid DarkSeason = Id(22);
    public static readonly Guid DarkOne = Id(23);
    public static readonly Guid DarkTwo = Id(24);
    public static readonly Guid Frieren = Id(31);
    public static readonly Guid FrierenSeason = Id(32);
    public static readonly Guid FrierenOne = Id(33);
    public static readonly Guid Thrones = Id(41);
    public static readonly Guid ThronesSeason = Id(42);
    public static readonly Guid ThronesOne = Id(43);

    private static readonly DateTime PictureWrittenAt = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static readonly Dictionary<Guid, string> Names = new()
    {
        [Heat] = "heat", [Akira] = "akira", [Dark] = "dark", [DarkSeason] = "dark.s1", [DarkOne] = "dark.s1e1", [DarkTwo] = "dark.s1e2",
        [Frieren] = "frieren", [FrierenSeason] = "frieren.s1", [FrierenOne] = "frieren.s1e1",
        [Thrones] = "thrones", [ThronesSeason] = "thrones.s1", [ThronesOne] = "thrones.s1e1",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string NameOf(Guid item) => Names[item];

    public static byte[] Picture(string name) => FakeWeb.Png(40, 60, name switch
    {
        "heat-poster" => SKColors.Red,
        "heat-backdrop" => SKColors.Blue,
        "akira-poster" => SKColors.Orange,
        "dark-poster" => SKColors.Green,
        "dark-season" => SKColors.Teal,
        "dark-e1" => SKColors.Gray,
        "frieren-poster" => SKColors.White,
        "pacino" => SKColors.Purple,
        "mann" => SKColors.Brown,
        "guest" => SKColors.Yellow,
        "fight" => SKColors.Pink,
        "stranger" => SKColors.Black,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    });

    /// <summary>TMDB with every title and picture of the scene.</summary>
    public static FakeWeb Web()
    {
        var web = new FakeWeb()
            .JsonFor("/3/search/movie", "query=Heat", """{"results":[{"id":949,"title":"Heat","original_title":"Heat","release_date":"1995-12-15"}]}""")
            .JsonFor("/3/search/tv", "query=Dark", """{"results":[{"id":70523,"name":"Dark","original_name":"Dark","first_air_date":"2017-12-01"}]}""")
            .JsonFor("/3/search/tv", "query=Game of Thrones", """{"results":[{"id":1399,"name":"Game of Thrones","original_name":"Game of Thrones","first_air_date":"2011-04-17"}]}""")
            .Json("/3/movie/949", """
                {"id":949,"title":"Heat","original_title":"Heat","overview":"A thief and a detective.","release_date":"1995-12-15","runtime":170,
                 "vote_average":7.9,"vote_count":7000,"original_language":"en","poster_path":"/heat-poster.jpg","backdrop_path":"/heat-backdrop.jpg",
                 "genres":[{"id":80,"name":"Crime"},{"id":18,"name":"Drama"}],"keywords":{"keywords":[{"id":1,"name":"heist"}]},
                 "external_ids":{"imdb_id":"tt0113277"},"belongs_to_collection":{"id":7001,"name":"Heat Collection"},
                 "release_dates":{"results":[{"iso_3166_1":"DE","release_dates":[{"certification":"16"}]}]},
                 "credits":{"cast":[{"id":1158,"name":"Al Pacino","character":"Vincent Hanna","order":0,"profile_path":"/pacino.jpg"}],
                            "crew":[{"id":638,"name":"Michael Mann","job":"Director","profile_path":"/mann.jpg"}]}}
                """)
            .Json("/3/movie/149", """
                {"id":149,"title":"Akira","original_title":"AKIRA","overview":"Neo-Tokyo.","release_date":"1988-06-10","runtime":124,"original_language":"ja",
                 "external_ids":{"imdb_id":"tt0094625"},"poster_path":"/not-used.jpg"}
                """)
            .Json("/3/tv/70523", """
                {"id":70523,"name":"Dark","original_name":"Dark","overview":"A child disappears.","first_air_date":"2017-12-01","status":"Ended",
                 "original_language":"de","poster_path":"/dark-poster.jpg","genres":[{"id":18,"name":"Drama"}],
                 "external_ids":{"imdb_id":"tt5753856","tvdb_id":334824},
                 "content_ratings":{"results":[{"iso_3166_1":"DE","rating":"16"}]}}
                """)
            .Json("/3/tv/70523/season/1", """
                {"name":"Season 1","overview":"The first cycle.","air_date":"2017-12-01","poster_path":"/dark-season.jpg","episodes":[
                  {"id":1387341,"episode_number":1,"name":"Secrets","overview":"Mikkel is gone.","air_date":"2017-12-01","runtime":52,"still_path":"/dark-e1.jpg",
                   "guest_stars":[{"id":3001,"name":"Greta Guest","character":"Neighbour","order":0,"profile_path":"/guest.jpg"}],"crew":[]},
                  {"id":1387342,"episode_number":2,"name":"Lies","overview":"The search begins.","air_date":"2017-12-01","runtime":45}]}
                """)
            .Json("/3/tv/209867", """
                {"id":209867,"name":"Frieren","original_name":"Sousou no Frieren","first_air_date":"2023-09-29","status":"Returning Series","original_language":"ja",
                 "poster_path":"/frieren-poster.jpg",
                 "translations":{"translations":[{"iso_639_1":"de","iso_3166_1":"DE","data":{"name":"Frieren DE","overview":"Nach dem Ende der Reise."}}]}}
                """)
            .Json("/3/tv/209867/season/1", """
                {"name":"Staffel 1","overview":"Die Reise.","episodes":[{"id":4655479,"episode_number":1,"name":"Das Ende","overview":"Von TMDB.","air_date":"2023-09-29"}]}
                """)
            .Json("/3/tv/1399", """
                {"id":1399,"name":"Game of Thrones","original_name":"Game of Thrones","first_air_date":"2011-04-17","status":"Ended","original_language":"en",
                 "translations":{"translations":[{"iso_639_1":"de","iso_3166_1":"DE","data":{"overview":"Sieben Reiche."}}]}}
                """)
            .Json("/3/movie/550", """{"id":550,"title":"Fight Club","release_date":"1999-10-15","poster_path":"/fight.jpg"}""")
            .Json("/3/tv/66732", """{"id":66732,"name":"Stranger Things","first_air_date":"2016-07-15","poster_path":"/stranger.jpg"}""")
            .Bytes("/t/p/original/heat-poster.jpg", Picture("heat-poster")).Bytes("/t/p/original/heat-backdrop.jpg", Picture("heat-backdrop"))
            .Bytes("/t/p/original/dark-poster.jpg", Picture("dark-poster")).Bytes("/t/p/original/dark-season.jpg", Picture("dark-season"))
            .Bytes("/t/p/original/dark-e1.jpg", Picture("dark-e1")).Bytes("/t/p/original/frieren-poster.jpg", Picture("frieren-poster"));
        foreach (var photo in new[] { "pacino", "mann", "guest" })
            web.Bytes($"/t/p/h632/{photo}.jpg", Picture(photo));
        foreach (var poster in new[] { "fight", "stranger" })
            web.Bytes($"/t/p/w185/{poster}.jpg", Picture(poster));
        return web;
    }

    /// <summary>Three libraries with titles that never saw a refresh, and their NFO files and pictures.</summary>
    public static async Task AddScannedAsync(TestDatabase db)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        var movies = Library(db, Movies, "Movies", "movies", MovieSettings);
        var shows = Library(db, Shows, "Shows", "shows", ShowSettings);
        var german = Library(db, GermanShows, "Serien", "shows", GermanSettings);
        context.AddRange(movies, shows, german);

        var akira = Item(movies, Akira, "movie", "Akira", year: 1988);
        (akira.AddedAtSource, akira.AddedAtProvider) = (AddedAtSource.Provider, "snugshelf.nfo");
        var thrones = Item(german, Thrones, "show", "Game of Thrones", year: 2011);
        thrones.ExtraJson = FileOrdering;
        context.Items.AddRange(
            Item(movies, Heat, "movie", "Heat", year: 1995), akira,
            Item(shows, Dark, "show", "Dark", year: 2017), Item(shows, DarkSeason, "season", "Season 1", Dark, 1),
            Item(shows, DarkOne, "episode", "Episode 1", DarkSeason, 1, 1), Item(shows, DarkTwo, "episode", "Episode 2", DarkSeason, 2, 1),
            Item(german, Frieren, "show", "Frieren", year: 2023), Item(german, FrierenSeason, "season", "Season 1", Frieren, 1),
            Item(german, FrierenOne, "episode", "Episode 1", FrierenSeason, 1, 1),
            thrones, Item(german, ThronesSeason, "season", "Season 1", Thrones, 1), Item(german, ThronesOne, "episode", "Episode 1", ThronesSeason, 1, 1));
        AddFile(context, movies, Heat, "Heat (1995)", "Heat (1995).mkv");
        AddFile(context, movies, Akira, "Akira (1988)", "Akira (1988).mkv");
        AddFile(context, shows, DarkOne, "Dark (2017)", "Season 01", "Dark S01E01.mkv");
        AddFile(context, shows, DarkTwo, "Dark (2017)", "Season 01", "Dark S01E02.mkv");
        AddFile(context, german, FrierenOne, "Frieren (2023)", "Season 01", "Frieren S01E01.mkv");
        AddFile(context, german, ThronesOne, "Game of Thrones (2011)", "Season 01", "Game of Thrones S01E01.mkv");
        await context.SaveChangesAsync(Ct);

        await WriteAsync(Path.Combine(movies.Folders[0].Path, "Akira (1988)", "Akira (1988).nfo"), """
            <movie><title>Akira (NFO)</title><plot>From the file.</plot><genre>Anime</genre><uniqueid type="tmdb" default="true">149</uniqueid>
              <set tmdbcolid="7002"><name>Akira Collection</name></set>
              <actor><name>Mitsuo Iwata</name><role>Kaneda</role><tmdbid>2001</tmdbid></actor><director>Katsuhiro Otomo</director></movie>
            """u8.ToArray());
        await WriteAsync(LocalPoster(db), Picture("akira-poster"));
        File.SetLastWriteTimeUtc(LocalPoster(db), PictureWrittenAt);
        await WriteAsync(Path.Combine(german.Folders[0].Path, "Frieren (2023)", "tvshow.nfo"),
            """<tvshow><title>Frieren (NFO)</title><uniqueid type="tmdb">209867</uniqueid></tvshow>"""u8.ToArray());
        await WriteAsync(Path.Combine(german.Folders[0].Path, "Frieren (2023)", "Season 01", "Frieren S01E01.nfo"),
            """<episodedetails><title>The Journey's End</title></episodedetails>"""u8.ToArray());
    }

    /// <summary>
    /// What is stored of the titles, one line per row without row ids and write times: items, external ids, pictures, genres,
    /// tags, collections, credits and people. The picture of the local poster, whose name follows the test folder, is <c>{local}</c>.
    /// </summary>
    public static async Task<IReadOnlyList<string>> StoredAsync(TestDatabase db)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        List<string> lines = [];
        lines.AddRange((await context.Items.AsNoTracking().ToListAsync(Ct)).Select(i => Line("item", Names[i.Id], i.Title, i.SortTitle, i.OriginalTitle, i.Year,
            i.ReleaseDate, i.Summary, i.Rating, i.ContentRating, i.AgeRating, i.EffectiveAgeRating, i.Runtime, i.SeriesStatus, i.OriginalLanguage, i.MatchKey,
            i.LockedFields, i.ExtraJson, i.AddedAtSource, i.AddedAtProvider)));
        lines.AddRange((await context.ExternalIds.AsNoTracking().ToListAsync(Ct)).Select(e => Line("id", Names[e.ItemId], e.Provider, e.Value)));
        var local = LocalPosterPath(db);
        lines.AddRange((await context.ItemImages.AsNoTracking().ToListAsync(Ct))
            .Select(i => Line("image", Names[i.ItemId], i.Kind, i.Path == local ? "{local}" : i.Path, i.BlurHash)));
        lines.AddRange((await context.ItemGenres.AsNoTracking().Join(context.Genres, l => l.GenreId, g => g.Id, (l, g) => new { l.ItemId, g.Name, g.NameKey }).ToListAsync(Ct))
            .Select(g => Line("genre", Names[g.ItemId], g.Name, g.NameKey)));
        lines.AddRange((await context.ItemTags.AsNoTracking().Join(context.Tags, l => l.TagId, t => t.Id, (l, t) => new { l.ItemId, t.Name, t.NameKey }).ToListAsync(Ct))
            .Select(t => Line("tag", Names[t.ItemId], t.Name, t.NameKey)));
        lines.AddRange((await context.ItemCollections.AsNoTracking().Join(context.Collections, l => l.CollectionId, c => c.Id, (l, c) => new { l.ItemId, Collection = c })
            .ToListAsync(Ct)).Select(c => Line("collection", Names[c.ItemId], c.Collection.Name, c.Collection.NameKey, c.Collection.Kind, c.Collection.ProviderId, c.Collection.ProviderKey)));
        lines.AddRange((await context.Credits.AsNoTracking().Join(context.People, c => c.PersonId, p => p.Id, (c, p) => new { Credit = c, p.Name }).ToListAsync(Ct))
            .Select(c => Line("credit", Names[c.Credit.ItemId], c.Credit.Order, c.Credit.Kind, c.Credit.Role, c.Name)));
        lines.AddRange((await context.People.AsNoTracking().ToListAsync(Ct))
            .Select(p => Line("person", p.Name, p.NameKey, p.ProviderId, p.ProviderKey, p.ProfilePath, p.PhotoPath, p.PhotoBlurHash)));
        return [.. lines.Order(StringComparer.Ordinal)];
    }

    public static string CacheFile(TestDatabase db, string path) => Path.Combine([db.Root, "cache", "images", .. path.Split('/')]);

    /// <summary>The cache path of the local poster: the built-in NFO provider hashed path, size and write time.</summary>
    public static string LocalPosterPath(TestDatabase db)
    {
        var source = string.Create(CultureInfo.InvariantCulture, $"file:{LocalPoster(db)}|{Picture("akira-poster").Length}|{PictureWrittenAt.Ticks}");
        return $"{Akira:N}/poster-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16]}";
    }

    public static async Task WriteAsync(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, Ct);
    }

    private static string LocalPoster(TestDatabase db) => Path.Combine(db.Root, "media", "Movies", "Akira (1988)", "poster.png");

    private static Guid Id(int number) => new($"00000000-0000-7000-8000-{number:D12}");

    private static string Line(params object?[] values) =>
        string.Join(" | ", values.Select(v => v is null ? "-" : v is IFormattable f ? f.ToString(v is DateOnly ? "yyyy-MM-dd" : null, CultureInfo.InvariantCulture) : v.ToString()));

    private static Library Library(TestDatabase db, Guid id, string name, string type, string settings)
    {
        var library = new Library { Id = id, Name = name, Type = type, Settings = settings, RatingCountry = "DE", CreatedAt = ScannedAt };
        library.Folders.Add(new LibraryFolder { Path = Path.Combine(db.Root, "media", name), InitialScanCompletedAt = ScannedAt });
        return library;
    }

    private static Item Item(Library library, Guid id, string kind, string title, Guid? parent = null, int? index = null, int? parentIndex = null, int? year = null) => new()
    {
        Id = id, LibraryId = library.Id, Kind = ItemKind.FromStored(kind), Title = title, SortTitle = title, ParentId = parent, Year = year, IndexNumber = index,
        ParentIndexNumber = parentIndex, AddedAt = ScannedAt, AddedAtSource = AddedAtSource.Scan, CreatedAt = ScannedAt, UpdatedAt = ScannedAt,
    };

    private static void AddFile(DbContext context, Library library, Guid item, params string[] path)
    {
        var version = new MediaVersion { ItemId = item, Container = "mkv", Width = 1920, Height = 1080, Runtime = TimeSpan.FromMinutes(5) };
        var file = new MediaFile
        {
            MediaVersionId = version.Id, LibraryFolderId = library.Folders[0].Id, Path = Path.Combine([library.Folders[0].Path, .. path]), Size = 1_000,
            MTime = ScannedAt, ChaptersProbedAt = ScannedAt,
        };
        // Fully probed as after a scan, or the start queues the stream-details backfill.
        context.AddRange(version, file, new MediaStream
        {
            MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", Level = 41, BitDepth = 8, Width = 1920,
            Height = 1080, FrameRate = 24,
        });
    }
}
