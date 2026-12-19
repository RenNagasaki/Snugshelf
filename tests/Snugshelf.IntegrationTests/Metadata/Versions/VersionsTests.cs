using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Metadata.Versions;

/// <summary>
/// Versionen zusammenführen und Grabsteine (D75, Plan <c>m2-versions</c>): zwei aktive Items derselben Bibliothek mit
/// derselben auf beiden Seiten sicheren ID werden ein Item mit mehreren Versionen, Fälle ohne Zusammenführen, Grabsteine für
/// Versionen mit lange fehlenden Dateien. Aufbau über <see cref="ReactivationHarness"/>, auf beiden Providern.
/// </summary>
public sealed class VersionsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Movies = ItemHost.Movies;

    private static string Nfo(string id) => ReactivationHarness.MovieNfo("Film", ("tmdb", id));

    private static long Counter(Job job, string key) =>
        JsonDocument.Parse(job.Result!).RootElement.TryGetProperty(key, out var value) ? value.GetInt64() : 0;

    private static async Task<List<MediaVersion>> VersionsAsync(ReactivationHarness h, Guid itemId)
    {
        await using var db = await h.ContextAsync();
        return await db.MediaVersions.AsNoTracking().Include(v => v.Files).Where(v => v.ItemId == itemId).OrderBy(v => v.Id).ToListAsync(Ct);
    }

    private static IDisposable Record(ReactivationHarness h, ConcurrentQueue<ItemsMerged> merged) =>
        h.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemsMerged>(merged.Enqueue);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Movie_in_two_folders_becomes_one_item_with_two_versions(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var merged = new ConcurrentQueue<ItemsMerged>();
        using var subscription = Record(h, merged);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var a = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));

        h.Time.Advance(TimeSpan.FromDays(3));
        h.Identity.Clear();
        var b = ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)null, old.AddedAt), (top.Id, top.RemovedAt, top.ReactivatedAt, top.AddedAt));
        Assert.Equal([Path.Combine(a, "Film (2010).mkv"), Path.Combine(b, "Film (2010).mkv")], (await h.FilesAsync(old.Id)).Order());
        Assert.Equal(2, (await VersionsAsync(h, old.Id)).Count(v => v.RemovedAt is null));

        // Nachlauf: Hinweis am Quell-Item mit beiden IDs, Zähler, ItemsMerged (→ item-merged) mit alter und neuer ID.
        var notice = Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsMergedNotice));
        var source = Guid.Parse(notice.Scope["item:".Length..]);
        Assert.Null(await h.ItemAsync(source));
        Assert.Contains(old.Id.ToString(), notice.Message, StringComparison.Ordinal);
        Assert.Contains(source.ToString(), notice.Message, StringComparison.Ordinal);
        var job = await h.LastRefreshAsync();
        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal(0, Counter(job, MetadataRefreshJobHandler.ReactivatedResult));
        Assert.Contains(merged, e => e.Items.Contains(new MergedItem(source, old.Id)));
        Assert.Contains(h.Identity, e => e.ItemIds.Contains(old.Id));
        Assert.Empty(await h.NoticesAsync(MetadataRefresher.ReactivatedNotice));

        // Der nächste Scan und ein Teil-Scan des zweiten Ordners finden das Ziel, kein neues Item.
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        await h.ScanAsync(library.Id, b);
        Assert.Equal([old.Id], (await h.TopsAsync(library.Id)).Select(i => i.Id));
        Assert.Equal(2, (await h.FilesAsync(old.Id)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_state_and_images_of_both_sides_end_up_at_the_target(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var target = Assert.Single(await h.TopsAsync(library.Id));

        // Zweite Kopie erst ohne ID, mit eigenem Poster: kein Kandidat.
        h.Time.Advance(TimeSpan.FromDays(1));
        var b = ReactivationHarness.WriteMovie(second, "Film (2010)");
        await File.WriteAllBytesAsync(Path.Combine(b, "poster.jpg"), FakeWeb.Png(200, 300, SKColors.Green), Ct);
        await h.ScanAsync(library.Id);
        var source = (await h.TopsAsync(library.Id)).Single(t => t.Id != target.Id);
        List<string> sourceImages;
        var user = Guid.CreateVersion7();
        var t0 = h.Time.GetUtcNow();
        await using (var db = await h.ContextAsync())
        {
            sourceImages = await db.ItemImages.AsNoTracking().Where(i => i.ItemId == source.Id).Select(i => i.Path).ToListAsync(Ct);
            db.Users.Add(new User { Id = user, Name = "user", NameKey = "user", Role = UserRole.User, CreatedAt = t0 });
            db.PlayEvents.AddRange(
                new PlayEvent { UserId = user, ItemId = target.Id, PlayedAt = t0.AddDays(-2), Origin = PlayOrigin.Manual },
                new PlayEvent { UserId = user, ItemId = target.Id, PlayedAt = t0.AddDays(-1), Origin = PlayOrigin.Manual },
                new PlayEvent { UserId = user, ItemId = source.Id, PlayedAt = t0, Origin = PlayOrigin.Manual });
            db.UserItemStates.AddRange(
                new UserItemState { UserId = user, ItemId = target.Id, PlayCount = 2, Watched = true, WatchedChangedAt = t0.AddDays(-1) },
                new UserItemState { UserId = user, ItemId = source.Id, PlayCount = 1, Watched = true, WatchedChangedAt = t0, Favorite = true });
            await db.SaveChangesAsync(Ct);
        }
        Assert.NotEmpty(sourceImages);
        var store = h.Host.Services.GetRequiredService<ImageStore>();
        Assert.All(sourceImages, p => Assert.True(store.Exists(p)));

        // NFO dazu, ausdrücklicher Refresh der Kopie: beide Seiten sicher, das ältere Item ist das Ziel.
        await File.WriteAllTextAsync(Path.Combine(b, "Film (2010).nfo"), Nfo("100"), Ct);
        var job = await h.RefreshAsync(source.Id);
        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal([target.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        Assert.Null(await h.ItemAsync(source.Id));

        await using (var db = await h.ContextAsync())
        {
            Assert.Equal(3, await db.PlayEvents.CountAsync(e => e.ItemId == target.Id, Ct));
            var state = await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user, Ct);
            Assert.Equal((target.Id, 3, true, true), (state.ItemId, state.PlayCount, state.Watched, state.Favorite));
            Assert.Equal(t0, state.LastPlayedAt);
            Assert.False(await db.ItemImages.AnyAsync(i => i.ItemId == source.Id, Ct));
        }
        Assert.All(sourceImages, p => Assert.False(store.Exists(p)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_over_two_folders_pairs_seasons_and_episodes(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(ItemHost.Shows, "DE", first, second);
        var showA = Path.Combine(first, "Serie (2020)");
        ReactivationHarness.Write(showA, "Season 00/Serie - S00E01.mkv");
        ReactivationHarness.Write(showA, "Season 01/Serie - S01E01.mkv");
        ReactivationHarness.Write(showA, "Season 01/Serie - S01E02.mkv");
        ReactivationHarness.Write(showA, "Season 02/Serie - S02E01.mkv");
        await File.WriteAllTextAsync(Path.Combine(showA, "tvshow.nfo"), ReactivationHarness.ShowNfo("Serie", "FSK 12", ("tmdb", "500")), Ct);
        await h.ScanAsync(library.Id);
        var show = Assert.Single(await h.TopsAsync(library.Id));
        var seasonsBefore = await h.ChildrenAsync(show.Id);

        h.Time.Advance(TimeSpan.FromDays(2));
        var showB = Path.Combine(second, "Serie (2020)");
        ReactivationHarness.Write(showB, "Season 00/Serie - S00E01.mkv");
        ReactivationHarness.Write(showB, "Season 01/Serie - S01E01-E02.mkv");
        ReactivationHarness.Write(showB, "Season 02/Serie - S02E01.mkv");
        ReactivationHarness.Write(showB, "Season 02/Serie - S02E02.mkv");
        ReactivationHarness.Write(showB, "Season 03/Serie - S03E01.mkv");
        await File.WriteAllTextAsync(Path.Combine(showB, "tvshow.nfo"), ReactivationHarness.ShowNfo("Serie", "FSK 12", ("tmdb", "500")), Ct);
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((show.Id, (DateTimeOffset?)null, (DateTimeOffset?)null), (top.Id, top.RemovedAt, top.ReactivatedAt));
        var seasons = await h.ChildrenAsync(show.Id);
        Assert.Equal([0, 1, 2, 3], seasons.Select(s => s.IndexNumber!.Value));
        Assert.Equal(seasonsBefore.Select(s => s.Id), seasons.Take(3).Select(s => s.Id));
        Assert.All(seasons, s => Assert.Null(s.RemovedAt));

        // Special und überlappende Folge: zwei Versionen. Die Doppelfolge ist eine zweite Version von E01.
        var special = Assert.Single(await h.ChildrenAsync(seasons[0].Id));
        Assert.Equal(2, (await h.FilesAsync(special.Id)).Count);
        var s1 = await h.ChildrenAsync(seasons[1].Id);
        Assert.Equal([1, 2], s1.Select(e => e.IndexNumber!.Value));
        Assert.Equal([Path.Combine(showA, "Season 01", "Serie - S01E01.mkv"), Path.Combine(showB, "Season 01", "Serie - S01E01-E02.mkv")],
            (await h.FilesAsync(s1[0].Id)).Order());
        Assert.Single(await h.FilesAsync(s1[1].Id));
        var s2 = await h.ChildrenAsync(seasons[2].Id);
        Assert.Equal([1, 2], s2.Select(e => e.IndexNumber!.Value));
        Assert.Equal(2, (await h.FilesAsync(s2[0].Id)).Count);
        Assert.Single(await h.FilesAsync(s2[1].Id));
        Assert.Single(await h.ChildrenAsync(seasons[3].Id));
        Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsMergedNotice));

        // Der nächste Scan bleibt bei einem Item.
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        Assert.Equal([show.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nothing_is_merged_without_a_single_candidate_safe_on_both_sides(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);

        // Eine Seite unsicher (gespeicherte ID ohne NFO, Pfad-Tag oder Sperre) → Hinweis, aufgelöst per Fix-Match: Das
        // gesperrte Item wird Ziel (V-2), obwohl es jünger ist.
        var unsafeA = h.Folder("unsafe-a");
        var unsafeB = h.Folder("unsafe-b");
        var unsafeLib = await h.CreateLibraryAsync(Movies, "US", unsafeA, unsafeB);
        ReactivationHarness.WriteMovie(unsafeA, "Film (2010)", Nfo("110"));
        await h.ScanAsync(unsafeLib.Id);
        var safeItem = Assert.Single(await h.TopsAsync(unsafeLib.Id));
        h.Time.Advance(TimeSpan.FromHours(1));
        var copy = ReactivationHarness.WriteMovie(unsafeB, "Film (2010)");
        var stored = await h.AddItemAsync(unsafeLib.Id, VideoKinds.Movie, "Film", file: Path.Combine(copy, "Film (2010).mkv"),
            folderId: unsafeLib.Folders[1].Id, ids: [("tmdb", "110")]);
        var job = await h.RefreshAsync(stored.Id);
        Assert.Equal(0, Counter(job, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal(2, (await h.TopsAsync(unsafeLib.Id)).Count);
        var unconfirmed = Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsUnconfirmedNotice));
        Assert.Equal("item:" + stored.Id.ToString("D"), unconfirmed.Scope);
        await h.MatchAsync(stored.Id, "tmdb", "110");
        Assert.Equal([stored.Id], (await h.TopsAsync(unsafeLib.Id)).Select(t => t.Id));
        Assert.Null(await h.ItemAsync(safeItem.Id));
        Assert.Equal(2, (await h.FilesAsync(stored.Id)).Count);

        // Zwei aktive Kandidaten → Warnung, nichts zusammengeführt.
        var twoRoot = h.Folder("two");
        var two = await h.CreateLibraryAsync(Movies, "US", twoRoot);
        await h.AddItemAsync(two.Id, VideoKinds.Movie, "Film", file: Path.Combine(twoRoot, "x.mkv"), folderId: two.Folders[0].Id, ids: [("tmdb", "120")]);
        await h.AddItemAsync(two.Id, VideoKinds.Movie, "Film", file: Path.Combine(twoRoot, "y.mkv"), folderId: two.Folders[0].Id, ids: [("tmdb", "120")]);
        ReactivationHarness.WriteMovie(twoRoot, "Film (2010)", Nfo("120"));
        await h.ScanAsync(two.Id, Path.Combine(twoRoot, "Film (2010)"));
        Assert.Equal(3, (await h.TopsAsync(two.Id)).Count);
        Assert.Equal(1, Counter(await h.LastRefreshAsync(), MetadataRefreshJobHandler.VersionsAmbiguousResult));

        // Andere ID für einen gemeinsamen Anbieter → Warnung.
        var contradictA = h.Folder("contradict-a");
        var contradictB = h.Folder("contradict-b");
        var contradict = await h.CreateLibraryAsync(Movies, "US", contradictA, contradictB);
        ReactivationHarness.WriteMovie(contradictA, "Film (2010)", ReactivationHarness.MovieNfo("Film", ("tmdb", "130"), ("imdb", "tt0000001")));
        await h.ScanAsync(contradict.Id);
        h.Time.Advance(TimeSpan.FromHours(1));
        ReactivationHarness.WriteMovie(contradictB, "Film (2010)", ReactivationHarness.MovieNfo("Film", ("tmdb", "130"), ("imdb", "tt0000002")));
        await h.ScanAsync(contradict.Id);
        Assert.Equal(2, (await h.TopsAsync(contradict.Id)).Count);
        Assert.Equal(2, (await h.NoticesAsync(MetadataRefresher.VersionsAmbiguousNotice)).Count);

        // Andere Bibliothek (V-4) und andere Kind: kein Kandidat, kein Hinweis.
        var hereRoot = h.Folder("here");
        var thereRoot = h.Folder("there");
        var here = await h.CreateLibraryAsync(Movies, "US", hereRoot);
        var there = await h.CreateLibraryAsync(Movies, "US", thereRoot);
        ReactivationHarness.WriteMovie(hereRoot, "Film (2010)", Nfo("140"));
        ReactivationHarness.WriteMovie(thereRoot, "Film (2010)", Nfo("140"));
        await h.ScanAsync(here.Id);
        await h.ScanAsync(there.Id);
        Assert.Single(await h.TopsAsync(here.Id));
        Assert.Single(await h.TopsAsync(there.Id));
        var kindRoot = h.Folder("kind");
        var otherKind = await h.CreateLibraryAsync(Movies, "US", kindRoot);
        await h.AddItemAsync(otherKind.Id, VideoKinds.Show, "Film", file: Path.Combine(kindRoot, "show.mkv"), folderId: otherKind.Folders[0].Id, ids: [("tmdb", "150")]);
        ReactivationHarness.WriteMovie(kindRoot, "Film (2010)", Nfo("150"));
        await h.ScanAsync(otherKind.Id, Path.Combine(kindRoot, "Film (2010)"));
        Assert.Equal(2, (await h.TopsAsync(otherKind.Id)).Count);
        Assert.Equal(2, (await h.NoticesAsync(MetadataRefresher.VersionsAmbiguousNotice)).Count);
        Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsUnconfirmedNotice));
        Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsMergedNotice));
    }

    /// <summary>Doppel aus der Zeit vor M2: Ein Refresh der ganzen Bibliothek prüft alle obersten Items (Review M-3).</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_refresh_merges_existing_doubles(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var a = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("180"));
        var b = ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("180"));
        var older = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(30),
            file: Path.Combine(a, "Film (2010).mkv"), folderId: library.Folders[0].Id, ids: [("tmdb", "180")]);
        await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(10),
            file: Path.Combine(b, "Film (2010).mkv"), folderId: library.Folders[1].Id, ids: [("tmdb", "180")]);

        var job = await RefreshLibraryAsync(h, library.Id);

        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal([older.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        Assert.Equal(2, (await h.FilesAsync(older.Id)).Count);

        // Unbekannte Bibliothek → 404.
        var missing = await h.SendAsync(HttpMethod.Post, $"/libraries/{Guid.CreateVersion7()}/refresh");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>
    /// D79 (Befund 2 aus <c>m2-versions</c>): Drei schon gespeicherte, gleich sichere Doppel gehen in einem Refresh der
    /// Bibliothek zusammen, Ziel ist das älteste. Widerspricht ein Kandidat einem anderen, bleibt es bei der Warnung.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_refresh_merges_three_equally_safe_doubles(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var disks = new[] { h.Folder("disk-a"), h.Folder("disk-b"), h.Folder("disk-c") };
        var library = await h.CreateLibraryAsync(Movies, "US", disks);
        var ages = new[] { 10, 30, 20 };
        var items = new List<Item>();
        for (var i = 0; i < disks.Length; i++)
        {
            var folder = ReactivationHarness.WriteMovie(disks[i], "Film (2010)", Nfo("190"));
            items.Add(await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(ages[i]),
                file: Path.Combine(folder, "Film (2010).mkv"), folderId: library.Folders[i].Id, ids: [("tmdb", "190")]));
        }

        var job = await RefreshLibraryAsync(h, library.Id);

        Assert.Equal(2, Counter(job, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal(0, Counter(job, MetadataRefreshJobHandler.VersionsAmbiguousResult));
        Assert.Equal([items[1].Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        Assert.Equal(3, (await VersionsAsync(h, items[1].Id)).Count(v => v.RemovedAt is null));
        Assert.Equal(2, (await h.NoticesAsync(MetadataRefresher.VersionsMergedNotice)).Count);

        // Drei Kandidaten, zwei davon mit verschiedener imdb-ID: nichts zusammengeführt.
        var others = new[] { h.Folder("other-a"), h.Folder("other-b"), h.Folder("other-c") };
        var contradict = await h.CreateLibraryAsync(Movies, "US", others);
        string?[] imdb = [null, "tt0000001", "tt0000002"];
        for (var i = 0; i < others.Length; i++)
        {
            var nfo = imdb[i] is { } value ? ReactivationHarness.MovieNfo("Film", ("tmdb", "191"), ("imdb", value)) : Nfo("191");
            var folder = ReactivationHarness.WriteMovie(others[i], "Film (2010)", nfo);
            (string, string)[] ids = imdb[i] is { } stored ? [("tmdb", "191"), ("imdb", stored)] : [("tmdb", "191")];
            await h.AddItemAsync(contradict.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(ages[i]),
                file: Path.Combine(folder, "Film (2010).mkv"), folderId: contradict.Folders[i].Id, ids: ids);
        }
        var refused = await RefreshLibraryAsync(h, contradict.Id);
        Assert.Equal(0, Counter(refused, MetadataRefreshJobHandler.VersionsMergedResult));
        Assert.Equal(3, (await h.TopsAsync(contradict.Id)).Count);
    }

    private static async Task<Job> RefreshLibraryAsync(ReactivationHarness h, Guid libraryId)
    {
        var response = await h.SendAsync(HttpMethod.Post, $"/libraries/{libraryId}/refresh");
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var accepted = await response.Content.ReadFromJsonAsync<JobAccepted>(ItemHost.Json, Ct);
        return await h.WaitForJobAsync(accepted!.JobId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Version_with_files_missing_past_the_grace_period_becomes_a_tombstone(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var folder = Path.Combine(root, "Film (2010) {tmdb-160}");
        var hd = ReactivationHarness.Write(folder, "Film (2010) {tmdb-160} - 1080p.mkv");
        var uhd = ReactivationHarness.Write(folder, "Film (2010) {tmdb-160} - 4K.mkv");
        await h.ScanAsync(library.Id);
        var item = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal(2, (await VersionsAsync(h, item.Id)).Count);

        // Innerhalb der Frist: nichts.
        File.Delete(uhd);
        h.Time.Advance(TimeSpan.FromHours(1));
        var within = await h.ScanAsync(library.Id);
        Assert.Equal(0, within.VersionsRemoved);
        Assert.All(await VersionsAsync(h, item.Id), v => Assert.Null(v.RemovedAt));

        // Über der Frist: Grabstein ohne Dateien, das Item bleibt aktiv.
        h.Time.Advance(TimeSpan.FromDays(8));
        var past = await h.ScanAsync(library.Id);
        Assert.Equal(1, past.VersionsRemoved);
        var versions = await VersionsAsync(h, item.Id);
        // Die nächtliche Kette (Fake-Uhr) kann den Grabstein per housekeeping schon abgeräumt haben.
        Assert.Single(versions, v => v.RemovedAt is null);
        Assert.All(versions.Where(v => v.RemovedAt is not null), v => Assert.Empty(v.Files));
        Assert.Equal([hd], await h.FilesAsync(item.Id));
        Assert.Null((await h.ItemAsync(item.Id))!.RemovedAt);
        await using (var db = await h.ContextAsync())
            Assert.False(await db.MediaStreams.AnyAsync(s => !db.MediaFiles.Any(f => f.Id == s.MediaFileId), Ct));

        // Wiederkehrende Datei im selben Ordner: neue Version am selben Item.
        ReactivationHarness.Write(folder, "Film (2010) {tmdb-160} - 4K.mkv");
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        Assert.Equal([item.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        versions = await VersionsAsync(h, item.Id);
        Assert.Equal(2, versions.Count(v => v.RemovedAt is null));

        // Die letzte Version wird nie Grabstein: Fehlen alle, bekommt das Item RemovedAt wie bisher.
        Directory.Delete(folder, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        h.Time.Advance(TimeSpan.FromDays(8));
        var gone = await h.ScanAsync(library.Id);
        Assert.Equal(0, gone.VersionsRemoved);
        Assert.NotNull((await h.ItemAsync(item.Id))!.RemovedAt);
        Assert.Equal(2, (await VersionsAsync(h, item.Id)).Count(v => v.RemovedAt is null));
    }

    /// <summary>Eine Version aus einem anderen Ordner wird Grabstein, kehrt sie zurück, führt der Refresh sie wieder zusammen.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Returning_version_in_another_folder_is_merged_again(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("170"));
        await h.ScanAsync(library.Id);
        var item = Assert.Single(await h.TopsAsync(library.Id));
        h.Time.Advance(TimeSpan.FromHours(1));
        var b = ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("170"));
        await h.ScanAsync(library.Id);
        Assert.Equal([item.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));

        Directory.Delete(b, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        h.Time.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, (await h.ScanAsync(library.Id)).VersionsRemoved);

        ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("170"));
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);

        Assert.Equal([item.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        var versions = await VersionsAsync(h, item.Id);
        Assert.Equal(2, versions.Count(v => v.RemovedAt is null));
        Assert.Equal(2, (await h.NoticesAsync(MetadataRefresher.VersionsMergedNotice)).Sum(n => n.Count));
    }
}
