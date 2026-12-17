using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// The scan step of clips libraries (plan m6-clips T2): one <c>Clip</c> per video file, folder tags and the effective
/// rating in the batch, manual tags kept, <c>ClipTagsChanged</c> only for changed tag sets. Both providers.
/// </summary>
public sealed class ClipScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_creates_one_clip_per_video_file_with_folder_tags_and_the_library_default_rating(DatabaseKind kind)
    {
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        WriteFourFiles(root);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Clips, """{"DefaultAgeRating":16}""", root);

        await h.ScanAsync(library.Id);

        await using var db = await h.ContextAsync();
        var items = await db.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).ToListAsync(Ct);
        Assert.Equal(["logo", "root", "spot"], items.Select(i => i.Title).Order(StringComparer.Ordinal));
        Assert.All(items, i => Assert.Equal((VideoKinds.Clip, (Guid?)null, (int?)16), (i.Kind, i.ParentId, i.EffectiveAgeRating)));
        foreach (var item in items)
        {
            var version = await db.MediaVersions.AsNoTracking().SingleAsync(v => v.ItemId == item.Id, Ct);
            var file = await db.MediaFiles.AsNoTracking().SingleAsync(f => f.MediaVersionId == version.Id, Ct);
            var streams = await db.MediaStreams.AsNoTracking().Where(s => s.MediaFileId == file.Id).OrderBy(s => s.Index).Select(s => s.Type).ToListAsync(Ct);
            Assert.Equal([MediaStreamType.Video, MediaStreamType.Audio], streams);
        }
        var ids = items.Select(i => i.Id).ToList();
        Assert.False(await db.ExternalIds.AnyAsync(e => ids.Contains(e.ItemId), Ct));
        Assert.False(await db.ItemImages.AnyAsync(e => ids.Contains(e.ItemId), Ct));

        var byTitle = items.ToDictionary(i => i.Title);
        Assert.Equal([("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)], await TagsAsync(db, byTitle["spot"].Id));
        Assert.Equal([("idents", ClipTagSource.Folder)], await TagsAsync(db, byTitle["logo"].Id));
        Assert.Empty(await TagsAsync(db, byTitle["root"].Id));
        Assert.Equal(new[] { byTitle["logo"].Id, byTitle["spot"].Id }.Order(), h.ClipTagsChanged.SelectMany(e => e.ItemIds).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_leaves_clips_unrated_without_a_library_default(DatabaseKind kind)
    {
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        WriteFourFiles(root);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Clips, "{}", root);

        await h.ScanAsync(library.Id);

        await using var db = await h.ContextAsync();
        var ratings = await db.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).Select(i => i.EffectiveAgeRating).ToListAsync(Ct);
        Assert.Equal([null, null, null], ratings);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rescan_of_a_touched_clip_keeps_manual_tags_replaces_folder_tags_and_reports_the_clip_once(DatabaseKind kind)
    {
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        WriteFourFiles(root);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Clips, "{}", root);
        await h.ScanAsync(library.Id);
        Guid spot;
        await using (var db = await h.ContextAsync())
        {
            spot = await db.Items.Where(i => i.LibraryId == library.Id && i.Title == "spot").Select(i => i.Id).SingleAsync(Ct);
            var ads = await db.ClipTags.SingleAsync(t => t.ItemId == spot && t.Tag == "ads", Ct);
            ads.Source = ClipTagSource.Manual;
            db.ClipTags.AddRange(
                new ClipTag { ItemId = spot, Tag = "night", Source = ClipTagSource.Manual },
                new ClipTag { ItemId = spot, Tag = "old", Source = ClipTagSource.Folder });
            await db.SaveChangesAsync(Ct);
        }
        h.ClipTagsChanged.Clear();
        ScanHarness.Write(root, "ads/xmas/spot.mkv", "a longer video");

        await h.ScanAsync(library.Id);

        await using (var db = await h.ContextAsync())
        {
            Assert.Equal([("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("xmas", ClipTagSource.Folder)], await TagsAsync(db, spot));
        }
        Assert.Equal([spot], Assert.Single(h.ClipTagsChanged).ItemIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_manual_tag_the_path_derives_becomes_folder_without_a_second_row_and_without_an_event(DatabaseKind kind)
    {
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        WriteFourFiles(root);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Clips, "{}", root);
        await h.ScanAsync(library.Id);
        Guid spot;
        await using (var db = await h.ContextAsync())
        {
            spot = await db.Items.Where(i => i.LibraryId == library.Id && i.Title == "spot").Select(i => i.Id).SingleAsync(Ct);
            (await db.ClipTags.SingleAsync(t => t.ItemId == spot && t.Tag == "ads", Ct)).Source = ClipTagSource.Manual;
            await db.SaveChangesAsync(Ct);
        }
        h.ClipTagsChanged.Clear();
        ScanHarness.Write(root, "ads/xmas/spot.mkv", "a longer video");

        await h.ScanAsync(library.Id);

        await using var read = await h.ContextAsync();
        Assert.Equal([("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)], await TagsAsync(read, spot));
        Assert.Empty(h.ClipTagsChanged);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unchanged_rescan_and_a_movies_scan_publish_no_clip_tag_change(DatabaseKind kind)
    {
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        WriteFourFiles(root);
        var clips = await h.CreateLibraryAsync(LibraryTypeNames.Clips, "{}", root);
        await h.ScanAsync(clips.Id);
        h.ClipTagsChanged.Clear();

        await h.ScanAsync(clips.Id);
        Assert.Empty(h.ClipTagsChanged);

        var moviesRoot = h.Folder("movies");
        ScanHarness.Write(moviesRoot, "Heat (1995)/Heat (1995).mkv");
        var movies = await h.CreateLibraryAsync(LibraryTypeNames.Movies, "{}", moviesRoot);
        await h.ScanAsync(movies.Id);

        Assert.Empty(h.ClipTagsChanged);
        await using var db = await h.ContextAsync();
        var movieIds = db.Items.Where(i => i.LibraryId == movies.Id).Select(i => i.Id);
        Assert.Equal(1, await movieIds.CountAsync(Ct));
        Assert.False(await db.ClipTags.AnyAsync(t => movieIds.Contains(t.ItemId), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reactivating_1200_clips_in_one_commit_keeps_their_folder_tags(DatabaseKind kind)
    {
        const int count = 1200;
        await using var h = await ClipScanHost.StartAsync(kind, postgres);
        var root = h.Folder("clips");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Clips, """{"DefaultAgeRating":6}""", root);
        await using (var db = await h.ContextAsync())
        {
            var folder = await db.LibraryFolders.SingleAsync(f => f.LibraryId == library.Id, Ct);
            var removedAt = h.Time.GetUtcNow() - TimeSpan.FromDays(60);
            for (var n = 0; n < count; n++)
            {
                var title = "clip-" + n.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                var path = ScanHarness.Write(root, $"bulk/{title}.mkv");
                var item = new Item
                {
                    LibraryId = library.Id, Kind = VideoKinds.Clip, Title = title, SortTitle = title, AddedAt = removedAt,
                    CreatedAt = removedAt, UpdatedAt = removedAt, RemovedAt = removedAt,
                };
                var version = new MediaVersion { ItemId = item.Id };
                var file = new MediaFile
                {
                    MediaVersionId = version.Id, LibraryFolderId = folder.Id, Path = path, Size = new FileInfo(path).Length,
                    MTime = SnugshelfDbContext.TruncateToMicroseconds(new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)),
                };
                db.AddRange(item, version, file, new ClipTag { ItemId = item.Id, Tag = "bulk", Source = ClipTagSource.Folder });
            }
            await db.SaveChangesAsync(Ct);
        }

        var summary = await h.ScanAsync(library.Id);

        Assert.Equal((0, 0, count), (summary.Added, summary.Changed, summary.ItemsReactivated));
        Assert.Empty(h.ClipTagsChanged);
        await using var read = await h.ContextAsync();
        var items = await read.Items.AsNoTracking().Where(i => i.LibraryId == library.Id)
            .Select(i => new { i.RemovedAt, i.EffectiveAgeRating }).ToListAsync(Ct);
        Assert.Equal(count, items.Count(i => i.RemovedAt == null && i.EffectiveAgeRating == 6));
        Assert.Equal(count, await read.ClipTags.CountAsync(t => t.Tag == "bulk" && t.Source == ClipTagSource.Folder, Ct));
        Assert.Equal(count, await read.ClipTags.CountAsync(Ct));
    }

    private static void WriteFourFiles(string root)
    {
        ScanHarness.Write(root, "ads/xmas/spot.mkv");
        ScanHarness.Write(root, "idents/logo.mp4");
        ScanHarness.Write(root, "root.mkv");
        ScanHarness.Write(root, "ads/readme.txt", "not a video");
    }

    private static async Task<List<(string Tag, ClipTagSource Source)>> TagsAsync(SnugshelfDbContext db, Guid itemId) =>
        [.. (await db.ClipTags.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct))
            .OrderBy(t => t.Tag, StringComparer.Ordinal).Select(t => (t.Tag, t.Source))];

    /// <summary>
    /// Like <see cref="ScanHarness"/>, but <c>metadata-refresh</c> does nothing: the tests see what the scan wrote, not what a
    /// refresh started by <c>ItemsScanned</c> writes afterwards (that is covered by the metadata tests).
    /// </summary>
    private sealed class ClipScanHost : IAsyncDisposable
    {
        private readonly TestDatabase _db;
        private readonly IDisposable _subscription;

        private ClipScanHost(TestDatabase db, TestHost host, FakeTimeProvider time)
        {
            _db = db;
            Host = host;
            Time = time;
            _subscription = host.Services.GetRequiredService<IEventBus>().Subscribe<ClipTagsChanged>(ClipTagsChanged.Enqueue);
        }

        public TestHost Host { get; }

        public FakeTimeProvider Time { get; }

        public ConcurrentQueue<ClipTagsChanged> ClipTagsChanged { get; } = new();

        public static async Task<ClipScanHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
        {
            var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
            var time = new FakeTimeProvider(ScanHarness.Start);
            var host = await db.StartHostAsync(s =>
            {
                s.AddTestAuth();
                s.AddSingleton<TimeProvider>(time);
                s.AddSingleton<IMediaProbe>(new FakeProbe());
                s.AddSingleton<IJobHandler>(new NoJob(JobKinds.MetadataRefresh));
            }, Ct, ("Library:FileWatcher", "false"));
            Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
            return new ClipScanHost(db, host, time);
        }

        public string Folder(string name)
        {
            var path = Path.Combine(_db.Root, "media", name);
            Directory.CreateDirectory(path);
            return path;
        }

        public async Task<SnugshelfDbContext> ContextAsync() =>
            await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

        public async Task<Library> CreateLibraryAsync(string type, string settings, string folder)
        {
            await using var db = await ContextAsync();
            var library = new Library { Name = "lib-" + Guid.NewGuid().ToString("N")[..6], Type = type, Settings = settings, CreatedAt = Time.GetUtcNow() };
            library.Folders.Add(new LibraryFolder { Path = folder });
            db.Libraries.Add(library);
            await db.SaveChangesAsync(Ct);
            return library;
        }

        public Task<ScanSummary> ScanAsync(Guid libraryId) =>
            Host.Services.GetRequiredService<LibraryScanner>().RunAsync(libraryId, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);

        public async ValueTask DisposeAsync()
        {
            _subscription.Dispose();
            await Host.DisposeAsync();
            _db.Dispose();
        }
    }
}
