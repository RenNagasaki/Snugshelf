using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// <see cref="VersionChapters.ForVersionsAsync"/> against the database: chapter rows seeded directly, multi-part offsets,
/// every empty case, and a query count that depends only on the number of 500-id chunks. Both providers.
/// </summary>
public sealed class VersionChaptersDbTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static long Minutes(int value) => TimeSpan.FromMinutes(value).Ticks;

    private sealed class Seeder(SnugshelfDbContext db, Guid itemId)
    {
        private int _files;

        public MediaVersion Version()
        {
            var version = new MediaVersion { ItemId = itemId };
            db.MediaVersions.Add(version);
            return version;
        }

        public MediaFile File(MediaVersion version, int? part, int? runtimeMinutes, bool missing = false, string? audioCodec = "aac")
        {
            var file = new MediaFile
            {
                MediaVersionId = version.Id, Path = $"/media/file-{++_files}.mkv", MTime = T0, PartNumber = part,
                Runtime = runtimeMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null, MissingSince = missing ? T0 : null,
            };
            db.MediaFiles.Add(file);
            db.MediaStreams.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
            if (audioCodec is not null)
                db.MediaStreams.Add(new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = audioCodec });
            return file;
        }

        public void Chapter(MediaFile file, int index, int startMinute, int endMinute, string? title = null) =>
            db.MediaChapters.Add(new MediaChapter
            {
                MediaFileId = file.Id, Index = index, StartTicks = Minutes(startMinute), EndTicks = Minutes(endMinute), Title = title,
            });
    }

    private static async Task<(TestDatabase Database, ScheduleQueryCounter Counter, SnugshelfDbContextFactory Contexts, Guid ItemId)> StartAsync(
        DatabaseKind kind, PostgresFixture postgres)
    {
        var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var counter = new ScheduleQueryCounter();
        var contexts = counter.Contexts(database);
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        var library = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var item = new Item
        {
            LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "Movie", SortTitle = "Movie", AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
        };
        await using var db = contexts.CreateDbContext();
        db.Libraries.Add(library);
        db.Items.Add(item);
        await db.SaveChangesAsync(Ct);
        return (database, counter, contexts, item.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Versions_map_to_the_version_axis_and_every_empty_case_is_empty(DatabaseKind kind)
    {
        var (database, counter, contexts, itemId) = await StartAsync(kind, postgres);
        using var _ = database;
        Guid single, twoParts, missingPart, incompatible, missingRuntime, noChapters;
        await using (var db = contexts.CreateDbContext())
        {
            var seed = new Seeder(db, itemId);
            var a = seed.Version();
            var aFile = seed.File(a, null, 50);
            seed.Chapter(aFile, 0, 0, 20, "Opening");
            seed.Chapter(aFile, 1, 20, 50, "Finale");

            var b = seed.Version();
            var bSecond = seed.File(b, 2, 40);
            var bFirst = seed.File(b, 1, 30);
            seed.Chapter(bFirst, 0, 0, 30);
            seed.Chapter(bSecond, 0, 0, 15);
            seed.Chapter(bSecond, 1, 15, 40);

            var c = seed.Version();
            seed.Chapter(seed.File(c, 1, 30), 0, 0, 30);
            seed.File(c, 2, 40, missing: true);

            var d = seed.Version();
            seed.Chapter(seed.File(d, 1, 30), 0, 0, 30);
            seed.File(d, 2, 40, audioCodec: "opus");

            var e = seed.Version();
            seed.Chapter(seed.File(e, 1, null), 0, 0, 30);
            seed.Chapter(seed.File(e, 2, 40), 0, 0, 40);

            var f = seed.Version();
            seed.File(f, null, 50);

            await db.SaveChangesAsync(Ct);
            (single, twoParts, missingPart, incompatible, missingRuntime, noChapters) = (a.Id, b.Id, c.Id, d.Id, e.Id, f.Id);
        }
        var unknown = Guid.CreateVersion7();
        await using var read = contexts.CreateDbContext();

        IReadOnlyDictionary<Guid, IReadOnlyList<VersionChapter>> result = new Dictionary<Guid, IReadOnlyList<VersionChapter>>();
        var queries = await counter.CountAsync(async () =>
            result = await VersionChapters.ForVersionsAsync(read, [single, twoParts, missingPart, incompatible, missingRuntime, noChapters, unknown], Ct));

        Assert.Equal(3, queries);
        Assert.Equal([new VersionChapter(0, Minutes(20), "Opening"), new VersionChapter(Minutes(20), Minutes(50), "Finale")], result[single]);
        Assert.Equal(
        [
            new VersionChapter(0, Minutes(30), null), new VersionChapter(Minutes(30), Minutes(45), null),
            new VersionChapter(Minutes(45), Minutes(70), null),
        ], result[twoParts]);
        Assert.Empty(result[missingPart]);
        Assert.Empty(result[incompatible]);
        Assert.Empty(result[missingRuntime]);
        Assert.Empty(result[noChapters]);
        Assert.Empty(result[unknown]);
        Assert.Equal(7, result.Count);
        Assert.Equal(result[twoParts], await VersionChapters.ForVersionAsync(read, twoParts, Ct));
        Assert.Empty(await VersionChapters.ForVersionsAsync(read, [], Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Twelve_hundred_versions_take_three_queries_per_chunk_of_500(DatabaseKind kind)
    {
        var (database, counter, contexts, itemId) = await StartAsync(kind, postgres);
        using var _ = database;
        var ids = new List<Guid>();
        await using (var db = contexts.CreateDbContext())
        {
            var seed = new Seeder(db, itemId);
            for (var i = 0; i < 1200; i++)
            {
                var version = seed.Version();
                var first = seed.File(version, 1, 10 + (i % 7));
                var second = seed.File(version, 2, 20);
                seed.Chapter(first, 0, 0, 5);
                seed.Chapter(second, 0, 1, 2);
                ids.Add(version.Id);
            }
            await db.SaveChangesAsync(Ct);
        }
        await using var read = contexts.CreateDbContext();

        IReadOnlyDictionary<Guid, IReadOnlyList<VersionChapter>> result = new Dictionary<Guid, IReadOnlyList<VersionChapter>>();
        var queries = await counter.CountAsync(async () => result = await VersionChapters.ForVersionsAsync(read, ids, Ct));
        var fewer = await counter.CountAsync(() => VersionChapters.ForVersionsAsync(read, ids.Take(501).ToList(), Ct));

        Assert.Equal(9, queries);
        Assert.Equal(6, fewer);
        Assert.Equal(1200, result.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var offset = Minutes(10 + (i % 7));
            Assert.Equal([new VersionChapter(0, Minutes(5), null), new VersionChapter(offset + Minutes(1), offset + Minutes(2), null)], result[ids[i]]);
        }
    }
}
