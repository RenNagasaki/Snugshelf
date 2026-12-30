using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUpgrade;

/// <summary>
/// What the image with the built-in TMDB and NFO code left behind for the titles of <see cref="UpgradeScene"/>, written
/// without a host: <see cref="Stored"/> is the recorded output of that image's own refresh of the scene (both database
/// providers, 2026-12-29), <see cref="FirstRequests"/> and <see cref="KnownRequests"/> what its first and its second refresh
/// asked TMDB. Never adapt them to the code of today. Wishes, requests and the mapping file have the stored form too.
/// </summary>
internal sealed record OldTmdbData(Guid Reader)
{
    public const string AnimeMappingKind = "anime-mapping";

    /// <summary>The photo of a guest star, which that image loads only when somebody opens it.</summary>
    public const string GuestPhotoPath = "people/6d3dace5cb21818a";

    public const string OldMapping = """[{"anilist_id":1,"themoviedb_id":{"tv":1}}]""";

    public static readonly DateTimeOffset StoredAt = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    public static readonly IReadOnlyList<string> Stored = Lines("""
        collection | akira | Akira Collection | akira collection | Provider | tmdb | 7002
        collection | heat | Heat Collection | heat collection | Provider | tmdb | 7001
        credit | akira | 0 | Actor | Kaneda | Mitsuo Iwata
        credit | akira | 1 | Director | - | Katsuhiro Otomo
        credit | dark.s1e1 | 0 | Actor | Neighbour | Greta Guest
        credit | heat | 0 | Actor | Vincent Hanna | Al Pacino
        credit | heat | 1 | Director | Director | Michael Mann
        genre | akira | Anime | anime
        genre | dark | Drama | drama
        genre | heat | Crime | crime
        genre | heat | Drama | drama
        id | akira | imdb | tt0094625
        id | akira | tmdb | 149
        id | dark | imdb | tt5753856
        id | dark | tmdb | 70523
        id | dark | tvdb | 334824
        id | dark.s1e1 | tmdb | 1387341
        id | dark.s1e2 | tmdb | 1387342
        id | frieren | tmdb | 209867
        id | frieren.s1e1 | tmdb | 4655479
        id | heat | imdb | tt0113277
        id | heat | tmdb | 949
        id | thrones | tmdb | 1399
        image | akira | Poster | {local} | L9TO}c}.fQ}.=[j@fQj@fQfQfQfQ
        image | dark | Poster | 00000000000070008000000000000021/poster-aa19a6b8dc93215e | L104#+hVfQhVhCfjfQfjfQfQfQfQ
        image | dark.s1 | Poster | 00000000000070008000000000000022/poster-217ae03690954983 | L104%ShefQhehKfkfQfkfQfQfQfQ
        image | dark.s1e1 | Thumb | 00000000000070008000000000000023/thumb-43cc3631fb068461 | L1Eyb[~qfQ~q_3j[fQj[fQfQfQfQ
        image | frieren | Poster | 00000000000070008000000000000031/poster-bc3cb326a3a95482 | L9TSUA~qfQ~q?bj[fQj[fQfQfQfQ
        image | heat | Backdrop | 00000000000070008000000000000011/backdrop-c5326d50487c1978 | L90036fZfQfZfXfRfQfRfQfQfQfQ
        image | heat | Poster | 00000000000070008000000000000011/poster-ff71fd2c53c30a12 | L9TI:j|cfQ|c;$jtfQjtfQfQfQfQ
        item | akira | Akira (NFO) | Akira (NFO) | AKIRA | 1988 | 1988-06-10 | From the file. | - | - | - | - | 02:04:00 | - | ja | - | [] | {} | Provider | snugshelf.nfo
        item | dark | Dark | Dark | Dark | 2017 | 2017-12-01 | A child disappears. | - | DE:16 | 16 | 16 | - | Ended | de | Dark|2017 | [] | {} | Scan | -
        item | dark.s1 | Season 1 | Season 1 | - | 2017 | 2017-12-01 | The first cycle. | - | - | - | 16 | - | - | - | - | [] | {} | Scan | -
        item | dark.s1e1 | Secrets | Secrets | - | 2017 | 2017-12-01 | Mikkel is gone. | - | - | - | 16 | 00:52:00 | - | - | - | [] | {} | Scan | -
        item | dark.s1e2 | Lies | Lies | - | 2017 | 2017-12-01 | The search begins. | - | - | - | 16 | 00:45:00 | - | - | - | [] | {} | Scan | -
        item | frieren | Frieren (NFO) | Frieren (NFO) | Sousou no Frieren | 2023 | 2023-09-29 | Nach dem Ende der Reise. | - | - | - | - | - | Continuing | ja | - | [] | {} | Scan | -
        item | frieren.s1 | Staffel 1 | Staffel 1 | - | - | - | Die Reise. | - | - | - | - | - | - | - | - | [] | {} | Scan | -
        item | frieren.s1e1 | The Journey's End | The Journey's End | - | 2023 | 2023-09-29 | Von TMDB. | - | - | - | - | - | - | - | - | [] | {} | Scan | -
        item | heat | Heat | Heat | Heat | 1995 | 1995-12-15 | A thief and a detective. | 79 | DE:16 | 16 | 16 | 02:50:00 | - | en | Heat|1995 | [] | {} | Scan | -
        item | thrones | Game of Thrones | Game of Thrones | Game of Thrones | 2011 | 2011-04-17 | Sieben Reiche. | - | - | - | - | - | Ended | en | Game of Thrones|2011 | [] | {"EpisodeOrdering":"file"} | Scan | -
        item | thrones.s1 | Season 1 | Season 1 | - | - | - | - | - | - | - | - | - | - | - | - | [] | {} | Scan | -
        item | thrones.s1e1 | Episode 1 | Episode 1 | - | - | - | - | - | - | - | - | - | - | - | - | [] | {} | Scan | -
        person | Al Pacino | al pacino | tmdb | 1158 | /pacino.jpg | people/61606f11ff34ded3 | L1Etw9|lfQ|l]HjufQjufQfQfQfQ
        person | Greta Guest | greta guest | tmdb | 3001 | /guest.jpg | - | -
        person | Katsuhiro Otomo | katsuhiro otomo | - | - | - | - | -
        person | Michael Mann | michael mann | tmdb | 638 | /mann.jpg | people/83353123aa8499af | L3I^Jc|_fQ|_=KjtfQjtfQfQfQfQ
        person | Mitsuo Iwata | mitsuo iwata | tmdb | 2001 | - | - | -
        tag | heat | heist | heist
        """);

    /// <summary>The first refresh of the scanned titles, library by library.</summary>
    public static readonly IReadOnlyList<string> FirstRequests = Lines("""
        /3/movie/149?language=en-US&append_to_response=credits,release_dates,external_ids,keywords&api_key=old-key
        /3/search/movie?query=Heat&language=en-US&include_adult=false&year=1995&api_key=old-key
        /3/movie/949?language=en-US&append_to_response=credits,release_dates,external_ids,keywords&api_key=old-key
        /t/p/original/heat-poster.jpg
        /t/p/original/heat-backdrop.jpg
        /t/p/h632/pacino.jpg
        /t/p/h632/mann.jpg
        /3/search/tv?query=Dark&language=en-US&include_adult=false&first_air_date_year=2017&api_key=old-key
        /3/tv/70523?language=en-US&append_to_response=credits,content_ratings,external_ids,keywords&api_key=old-key
        /t/p/original/dark-poster.jpg
        /3/tv/70523/season/1?language=en-US&api_key=old-key
        /t/p/original/dark-season.jpg
        /t/p/original/dark-e1.jpg
        /3/tv/209867?language=de-DE&append_to_response=credits,content_ratings,external_ids,keywords,translations,images&include_image_language=de,en,null&api_key=old-key
        /t/p/original/frieren-poster.jpg
        /3/tv/209867/season/1?language=de-DE&api_key=old-key
        /3/search/tv?query=Game%20of%20Thrones&language=de-DE&include_adult=false&first_air_date_year=2011&api_key=old-key
        /3/search/tv?query=Game%20of%20Thrones&language=en-US&include_adult=false&first_air_date_year=2011&api_key=old-key
        /3/tv/1399?language=de-DE&append_to_response=credits,content_ratings,external_ids,keywords,translations,images&include_image_language=de,en,null&api_key=old-key
        """);

    /// <summary>A refresh of the stored titles: no search and no picture.</summary>
    public static readonly IReadOnlyList<string> KnownRequests = Lines("""
        /3/movie/149?language=en-US&append_to_response=credits,release_dates,external_ids,keywords&api_key=old-key
        /3/movie/949?language=en-US&append_to_response=credits,release_dates,external_ids,keywords&api_key=old-key
        /3/tv/70523?language=en-US&append_to_response=credits,content_ratings,external_ids,keywords&api_key=old-key
        /3/tv/70523/season/1?language=en-US&api_key=old-key
        /3/tv/209867?language=de-DE&append_to_response=credits,content_ratings,external_ids,keywords,translations,images&include_image_language=de,en,null&api_key=old-key
        /3/tv/209867/season/1?language=de-DE&api_key=old-key
        /3/tv/1399?language=de-DE&append_to_response=credits,content_ratings,external_ids,keywords,translations,images&include_image_language=de,en,null&api_key=old-key
        """);

    private static readonly Dictionary<string, string> Pictures = new(StringComparer.Ordinal)
    {
        ["heat Poster"] = "heat-poster", ["heat Backdrop"] = "heat-backdrop", ["akira Poster"] = "akira-poster", ["dark Poster"] = "dark-poster",
        ["dark.s1 Poster"] = "dark-season", ["dark.s1e1 Thumb"] = "dark-e1", ["frieren Poster"] = "frieren-poster",
        ["/pacino.jpg"] = "pacino", ["/mann.jpg"] = "mann",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string MappingFile(TestDatabase db) => Path.Combine(db.Root, "cache", "anime", "anime-list-full.json");

    public static async Task<OldTmdbData> SeedAsync(TestDatabase db)
    {
        await UpgradeScene.AddScannedAsync(db);
        await using var context = db.CreateContexts().CreateDbContext();
        await AddStoredAsync(db, context);
        var reader = new User { Name = "reader", NameKey = User.NormalizeName("reader"), Role = UserRole.User, CreatedAt = StoredAt };
        context.Users.Add(reader);
        context.UserLibraryAccess.AddRange(new[] { UpgradeScene.Movies, UpgradeScene.Shows, UpgradeScene.GermanShows }
            .Select(l => new UserLibraryAccess { UserId = reader.Id, LibraryId = l }));
        context.UserItemStates.Add(new UserItemState { UserId = reader.Id, ItemId = UpgradeScene.Dark, WatchlistAddedAt = StoredAt, UpdatedAt = StoredAt });
        context.WatchlistWishes.AddRange(
            new WatchlistWish
            {
                UserId = reader.Id, Kind = DiscoverKind.Movie, CatalogueProvider = "tmdb", CatalogueKey = "550", Title = "Fight Club", Year = 1999,
                PosterPath = "/fight.jpg", AddedAt = StoredAt,
            },
            new WatchlistWish
            {
                UserId = reader.Id, Kind = DiscoverKind.Show, CatalogueProvider = "tmdb", CatalogueKey = "66732", Title = "Stranger Things", Year = 2016,
                PosterPath = "/stranger.jpg", AddedAt = StoredAt.AddMinutes(1),
            });
        context.MediaRequests.AddRange(
            new MediaRequest
            {
                UserId = reader.Id, Kind = DiscoverKind.Movie, CatalogueProvider = "tmdb", CatalogueKey = "550", Title = "Fight Club", Year = 1999,
                PosterPath = "/fight.jpg", Status = MediaRequestStatus.Pending, CreatedAt = StoredAt,
            },
            new MediaRequest
            {
                UserId = reader.Id, Kind = DiscoverKind.Show, CatalogueProvider = "tmdb", CatalogueKey = "66732",
                AlternateIds = new Dictionary<string, string> { ["tvdb"] = "305288" }, Title = "Stranger Things", Year = 2016, PosterPath = "/stranger.jpg",
                Seasons = [1, 2], AiredEpisodes = new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [1] }, AiredEpisodesAt = StoredAt,
                Status = MediaRequestStatus.Pending, CreatedAt = StoredAt.AddMinutes(1),
            });
        await context.SaveChangesAsync(Ct);
        await UpgradeScene.WriteAsync(MappingFile(db), System.Text.Encoding.UTF8.GetBytes(OldMapping));
        File.SetLastWriteTimeUtc(MappingFile(db), StoredAt.UtcDateTime);
        Assert.Equal(Stored, await UpgradeScene.StoredAsync(db));
        return new OldTmdbData(reader.Id);
    }

    /// <summary>The job as the timer of that image queued it.</summary>
    public static async Task<Guid> QueueMappingAsync(TestDatabase db, DateTimeOffset at)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        var job = new Job { Kind = AnimeMappingKind, State = JobState.Queued, CreatedAt = at };
        context.Jobs.Add(job);
        await context.SaveChangesAsync(Ct);
        return job.Id;
    }

    /// <summary>Writes <see cref="Stored"/> back into rows, and the pictures its paths name into the image cache.</summary>
    private static async Task AddStoredAsync(TestDatabase db, SnugshelfDbContext context)
    {
        var items = (await context.Items.ToListAsync(Ct)).ToDictionary(i => UpgradeScene.NameOf(i.Id));
        var genres = new Dictionary<string, Genre>(StringComparer.Ordinal);
        var people = new Dictionary<string, Person>(StringComparer.Ordinal);
        foreach (var row in Stored.Select(l => l.Split(" | ").Select(v => v == "-" ? null : v).ToArray()).OrderBy(r => r[0] == "person" ? 0 : 1))
        {
            var item = items.GetValueOrDefault(row[1]!);
            switch (row[0])
            {
                case "item":
                    Fill(item!, row);
                    break;
                case "id":
                    context.ExternalIds.Add(new ExternalId { ItemId = item!.Id, Provider = row[2]!, Value = row[3]! });
                    break;
                case "image":
                    var path = row[3] == "{local}" ? UpgradeScene.LocalPosterPath(db) : row[3]!;
                    context.ItemImages.Add(new ItemImage { ItemId = item!.Id, Kind = Enum.Parse<ImageKind>(row[2]!), Path = path, BlurHash = row[4] });
                    await UpgradeScene.WriteAsync(UpgradeScene.CacheFile(db, path), UpgradeScene.Picture(Pictures[$"{row[1]} {row[2]}"]));
                    break;
                case "genre":
                    if (!genres.TryGetValue(row[3]!, out var genre))
                        context.Genres.Add(genres[row[3]!] = genre = new Genre { Name = row[2]!, NameKey = row[3]! });
                    context.ItemGenres.Add(new ItemGenre { ItemId = item!.Id, GenreId = genre.Id });
                    break;
                case "tag":
                    var tag = new Tag { Name = row[2]!, NameKey = row[3]! };
                    context.AddRange(tag, new ItemTag { ItemId = item!.Id, TagId = tag.Id });
                    break;
                case "collection":
                    var collection = new Collection
                    {
                        Name = row[2]!, NameKey = row[3]!, Kind = Enum.Parse<CollectionKind>(row[4]!), ProviderId = row[5], ProviderKey = row[6],
                    };
                    context.AddRange(collection, new ItemCollection { ItemId = item!.Id, CollectionId = collection.Id });
                    break;
                case "credit":
                    context.Credits.Add(new Credit
                    {
                        ItemId = item!.Id, Order = Number(row[2])!.Value, Kind = Enum.Parse<CreditKind>(row[3]!), Role = row[4], PersonId = people[row[5]!].Id,
                    });
                    break;
                case "person":
                    var person = new Person
                    {
                        Name = row[1]!, NameKey = row[2]!, ProviderId = row[3], ProviderKey = row[4], ProfilePath = row[5], PhotoPath = row[6], PhotoBlurHash = row[7],
                    };
                    context.People.Add(people[row[1]!] = person);
                    if (person.PhotoPath is { } photo)
                        await UpgradeScene.WriteAsync(UpgradeScene.CacheFile(db, photo), UpgradeScene.Picture(Pictures[person.ProfilePath!]));
                    break;
                default:
                    throw new InvalidOperationException($"Unknown row {row[0]}.");
            }
        }
    }

    private static void Fill(Item item, string?[] row)
    {
        (item.Title, item.SortTitle, item.OriginalTitle, item.Year) = (row[2]!, row[3]!, row[4], Number(row[5]));
        item.ReleaseDate = row[6] is { } date ? DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        (item.Summary, item.Rating, item.ContentRating, item.AgeRating, item.EffectiveAgeRating) = (row[7], Number(row[8]), row[9], Number(row[10]), Number(row[11]));
        item.Runtime = row[12] is { } runtime ? TimeSpan.Parse(runtime, CultureInfo.InvariantCulture) : null;
        item.SeriesStatus = row[13] is { } status ? Enum.Parse<SeriesStatus>(status) : null;
        (item.OriginalLanguage, item.MatchKey, item.LockedFields, item.ExtraJson, item.UpdatedAt) = (row[14], row[15], row[16]!, row[17]!, StoredAt);
        (item.AddedAtSource, item.AddedAtProvider) = (Enum.Parse<AddedAtSource>(row[18]!), row[19]);
    }

    private static int? Number(string? value) => value is null ? null : int.Parse(value, CultureInfo.InvariantCulture);

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
