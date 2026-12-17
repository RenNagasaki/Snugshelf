using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Zusammenführen beim Match (D67, DATA_MODEL „Entfernte Items“, Plan <c>m1-reactivate</c>): Reaktivierung über eine
/// sichere externe ID, Umzug, Rückweg, Serien, Fälle ohne Zusammenführen, Fix-Match, Teilnehmer und Nachlauf.
/// </summary>
public sealed class ReactivationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Movies = ItemHost.Movies;

    private static string Nfo(string id) => ReactivationHarness.MovieNfo("Film", ("tmdb", id));

    /// <summary>Ein Film mit NFO (tmdb 100), gescannt, dann gelöscht und nach Ablauf der Frist entfernt.</summary>
    private static async Task<(Library Library, string Root, Item Old)> RemovedMovieAsync(ReactivationHarness h)
    {
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var folder = ReactivationHarness.WriteMovie(root, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal("100", (await h.IdsAsync(old.Id))["tmdb"]);

        Directory.Delete(folder, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        h.Time.Advance(TimeSpan.FromDays(8));
        await h.ScanAsync(library.Id);
        Assert.NotNull((await h.ItemAsync(old.Id))!.RemovedAt);
        return (library, root, old);
    }

    private static Guid ScopeItem(AdminNotice notice) => Guid.Parse(notice.Scope["item:".Length..]);

    private static long Counter(Job job, string key) =>
        JsonDocument.Parse(job.Result!).RootElement.TryGetProperty(key, out var value) ? value.GetInt64() : 0;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removed_movie_under_a_new_folder_with_nfo_id_is_merged(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var (library, root, old) = await RemovedMovieAsync(h);

        h.Time.Advance(TimeSpan.FromDays(1));
        var created = h.Time.GetUtcNow();
        h.Identity.Clear();
        var folder = ReactivationHarness.WriteMovie(root, "Film (2010) Remux", Nfo("100"));
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal(old.Id, top.Id);
        Assert.Null(top.RemovedAt);
        Assert.Equal(created, top.ReactivatedAt);
        Assert.Contains(Path.Combine(folder, "Film (2010) Remux.mkv"), await h.FilesAsync(old.Id));

        // Nachlauf: Hinweis am Quell-Item, Zähler, ItemIdentityChanged mit dem Ziel, kein ItemsRemoved für die Quelle.
        var notice = Assert.Single(await h.NoticesAsync(MetadataRefresher.ReactivatedNotice));
        var source = ScopeItem(notice);
        Assert.NotEqual(old.Id, source);
        Assert.Null(await h.ItemAsync(source));
        Assert.Contains(old.Id.ToString(), notice.Message, StringComparison.Ordinal);
        Assert.Equal(1, Counter(await h.LastRefreshAsync(), MetadataRefreshJobHandler.ReactivatedResult));
        Assert.Contains(h.Identity, e => e.ItemIds.Contains(old.Id));
        Assert.DoesNotContain(h.Removed, e => e.ItemIds.Contains(source));

        // Der nächste Scan und ein Teil-Scan des neuen Ordners finden das Ziel, kein drittes Item.
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        await h.ScanAsync(library.Id, folder);
        Assert.Equal([old.Id], (await h.TopsAsync(library.Id)).Select(i => i.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removed_movie_under_a_new_folder_with_path_tag_is_merged(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var (library, root, old) = await RemovedMovieAsync(h);

        h.Time.Advance(TimeSpan.FromDays(1));
        var created = h.Time.GetUtcNow();
        ReactivationHarness.WriteMovie(root, "Film (2010) {tmdb-100}");
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)created), (top.Id, top.RemovedAt, top.ReactivatedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Move_to_another_folder_in_one_scan_keeps_ReactivatedAt(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var folder = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));

        Directory.Move(folder, Path.Combine(second, "Film (2010)"));
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)null), (top.Id, top.RemovedAt, top.ReactivatedAt));
        Assert.Equal(2, (await h.FilesAsync(old.Id)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Move_in_one_scan_without_grace_days_keeps_ReactivatedAt(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, null, ("Library:MissingGraceDays", "0"));
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var folder = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));

        Directory.Move(folder, Path.Combine(second, "Film (2010)"));
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);

        // Das Ziel bekam im selben Scan RemovedAt (gleicher Zeitstempel wie CreatedAt der Quelle): Umzug, kein ReactivatedAt.
        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)null), (top.Id, top.RemovedAt, top.ReactivatedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_folder_one_day_after_the_old_went_missing_is_merged(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var folder = ReactivationHarness.WriteMovie(root, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));
        Directory.Delete(folder, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);

        h.Time.Advance(TimeSpan.FromDays(1));
        ReactivationHarness.WriteMovie(root, "Film (2010) Remux", Nfo("100"));
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)null), (top.Id, top.RemovedAt, top.ReactivatedAt));
    }

    /// <summary>„Erst kopieren, dann löschen“ über zwei Scans: Der Refresh des fehlenden Items führt die Quelle zurück.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Copy_then_delete_over_two_scans_is_merged_back(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var folder = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));
        // Ohne NFO ist die ID des alten Items nicht mehr sicher: Beide Items bleiben, statt als Versionen zusammenzugehen (D75).
        File.Delete(Path.Combine(folder, "Film (2010).nfo"));

        h.Time.Advance(TimeSpan.FromHours(1));
        var copy = ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        Assert.Equal(2, (await h.TopsAsync(library.Id)).Count);

        h.Time.Advance(TimeSpan.FromMinutes(5));
        Directory.Delete(folder, recursive: true);
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((old.Id, (DateTimeOffset?)null, (DateTimeOffset?)null), (top.Id, top.RemovedAt, top.ReactivatedAt));
        Assert.Contains(Path.Combine(copy, "Film (2010).mkv"), await h.FilesAsync(old.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_older_than_the_move_window_is_only_counted_after_a_scan(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        var library = await h.CreateLibraryAsync(Movies, "US", first, second);
        var folder = ReactivationHarness.WriteMovie(first, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id));
        // Ohne NFO ist die ID des alten Items nicht mehr sicher: Beide bestehen nebeneinander, statt als Versionen
        // zusammenzugehen (D75), nur ein Hinweis metadata.versions_unconfirmed.
        File.Delete(Path.Combine(folder, "Film (2010).nfo"));
        ReactivationHarness.WriteMovie(second, "Film (2010)", Nfo("100"));
        await h.ScanAsync(library.Id);
        Assert.Equal(2, (await h.TopsAsync(library.Id)).Count);
        Assert.Single(await h.NoticesAsync(MetadataRefresher.VersionsUnconfirmedNotice));

        h.Time.Advance(TimeSpan.FromHours(25));
        Directory.Delete(folder, recursive: true);
        await h.ScanAsync(library.Id);

        Assert.Equal(2, (await h.TopsAsync(library.Id)).Count);
        Assert.Equal(1, Counter(await h.LastRefreshAsync(), MetadataRefreshJobHandler.AmbiguousResult));
        Assert.Empty(await h.NoticesAsync(MetadataRefresher.AmbiguousNotice));

        // Ein ausdrücklicher Refresh meldet es.
        var job = await h.RefreshAsync(old.Id);
        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.AmbiguousResult));
        Assert.Single(await h.NoticesAsync(MetadataRefresher.AmbiguousNotice));
        Assert.Equal(2, (await h.TopsAsync(library.Id)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_seasons_and_episodes_go_into_the_removed_ones(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TestMergeParticipant>();
            s.AddSingleton<IItemMergeParticipant>(sp => sp.GetRequiredService<TestMergeParticipant>());
        });
        var root = h.Folder("shows");
        var library = await h.CreateLibraryAsync(ItemHost.Shows, "DE", root);
        var oldShow = Path.Combine(root, "Serie (2020)");
        ReactivationHarness.Write(oldShow, "Season 01/Serie - S01E01.mkv");
        ReactivationHarness.Write(oldShow, "Season 01/Serie - S01E02.mkv");
        ReactivationHarness.Write(oldShow, "Season 02/Serie - S02E01.mkv");
        await File.WriteAllTextAsync(Path.Combine(oldShow, "tvshow.nfo"), ReactivationHarness.ShowNfo("Serie", "FSK 12", ("tmdb", "500")), Ct);
        await h.ScanAsync(library.Id);
        var show = Assert.Single(await h.TopsAsync(library.Id));
        var seasons = await h.ChildrenAsync(show.Id);
        var s1 = seasons.Single(s => s.IndexNumber == 1);
        var s2 = seasons.Single(s => s.IndexNumber == 2);
        var s1Episodes = await h.ChildrenAsync(s1.Id);

        Directory.Delete(oldShow, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        h.Time.Advance(TimeSpan.FromDays(8));
        await h.ScanAsync(library.Id);
        Assert.NotNull((await h.ItemAsync(show.Id))!.RemovedAt);

        h.Time.Advance(TimeSpan.FromDays(1));
        var created = h.Time.GetUtcNow();
        var newShow = Path.Combine(root, "Serie (2020) {tmdb-500}");
        ReactivationHarness.Write(newShow, "Season 01/Serie - S01E01-E02.mkv");
        ReactivationHarness.Write(newShow, "Season 01/Serie - S01E03.mkv");
        ReactivationHarness.Write(newShow, "Season 03/Serie - S03E01.mkv");
        await File.WriteAllTextAsync(Path.Combine(newShow, "tvshow.nfo"), ReactivationHarness.ShowNfo("Serie", "FSK 16", ("tmdb", "500")), Ct);
        await h.ScanAsync(library.Id);

        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal((show.Id, (DateTimeOffset?)null, (DateTimeOffset?)created), (top.Id, top.RemovedAt, top.ReactivatedAt));
        var after = await h.ChildrenAsync(show.Id);
        Assert.Equal([1, 2, 3], after.Select(s => s.IndexNumber!.Value));
        Assert.Equal(s1.Id, after[0].Id);
        Assert.Null(after[0].RemovedAt);
        Assert.Equal(s2.Id, after[1].Id);
        Assert.NotNull(after[1].RemovedAt);
        Assert.Null(after[2].RemovedAt);
        Assert.NotEqual(s2.Id, after[2].Id);

        // Die Doppelfolge trifft E01, E02 bleibt entfernt, E03 hängt neu unter der Ziel-Staffel.
        var episodes = await h.ChildrenAsync(s1.Id);
        Assert.Equal([1, 2, 3], episodes.Select(e => e.IndexNumber!.Value));
        Assert.Equal(s1Episodes[0].Id, episodes[0].Id);
        Assert.Null(episodes[0].RemovedAt);
        Assert.Contains(Path.Combine(newShow, "Season 01", "Serie - S01E01-E02.mkv"), await h.FilesAsync(episodes[0].Id));
        Assert.Equal(s1Episodes[1].Id, episodes[1].Id);
        Assert.NotNull(episodes[1].RemovedAt);
        Assert.Null(episodes[2].RemovedAt);
        Assert.NotNull(Assert.Single(await h.ChildrenAsync(s2.Id)).RemovedAt);
        var s3Episode = Assert.Single(await h.ChildrenAsync(after[2].Id));

        // Der Teilnehmer sieht Wurzel, Staffel und Episode als Paare, die neue Staffel und Episode als umgehängt.
        var merge = Assert.Single(h.Host.Services.GetRequiredService<TestMergeParticipant>().Applied);
        Assert.Equal([show.Id, s1.Id, s1Episodes[0].Id], merge.Pairs.Select(p => p.IntoItemId));
        Assert.Equal(new[] { after[2].Id, episodes[2].Id }.Order(), merge.Reparented.Order());
        Assert.Null(await h.ItemAsync(merge.Pairs[0].FromItemId));
        Assert.NotEqual(Guid.Empty, s3Episode.Id);

        // Altersfreigabe aller Nachkommen vom Ziel.
        var target = (await h.ItemAsync(show.Id))!;
        Assert.Equal(16, target.EffectiveAgeRating);
        var descendants = after.Concat(episodes).Concat(await h.ChildrenAsync(s2.Id)).Concat(await h.ChildrenAsync(after[2].Id));
        Assert.All(descendants, d => Assert.Equal(target.EffectiveAgeRating, d.EffectiveAgeRating));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nothing_is_merged_without_a_single_safe_and_consistent_candidate(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var removedAt = h.Time.GetUtcNow() - TimeSpan.FromHours(1);

        // Widersprechende zweite ID → Hinweis.
        var contradictRoot = h.Folder("contradict");
        var contradict = await h.CreateLibraryAsync(Movies, "US", contradictRoot);
        await h.AddItemAsync(contradict.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "100"), ("imdb", "tt0000001")]);
        ReactivationHarness.WriteMovie(contradictRoot, "Film (2010)", ReactivationHarness.MovieNfo("Film", ("tmdb", "100"), ("imdb", "tt0000002")));
        await h.ScanAsync(contradict.Id);
        Assert.Equal(2, (await h.TopsAsync(contradict.Id)).Count);

        // Andere Kind: kein Kandidat, kein Hinweis.
        var kindRoot = h.Folder("kind");
        var otherKind = await h.CreateLibraryAsync(Movies, "US", kindRoot);
        await h.AddItemAsync(otherKind.Id, VideoKinds.Show, "Film", removedAt: removedAt, ids: [("tmdb", "101")]);
        ReactivationHarness.WriteMovie(kindRoot, "Film (2010)", Nfo("101"));
        await h.ScanAsync(otherKind.Id);
        Assert.Equal(2, (await h.TopsAsync(otherKind.Id)).Count);

        // Andere Bibliothek.
        var elsewhere = await h.CreateLibraryAsync(Movies, "US", h.Folder("elsewhere"));
        var foreign = await h.AddItemAsync(elsewhere.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "102")]);
        var hereRoot = h.Folder("here");
        var here = await h.CreateLibraryAsync(Movies, "US", hereRoot);
        ReactivationHarness.WriteMovie(hereRoot, "Film (2010)", Nfo("102"));
        await h.ScanAsync(here.Id);
        Assert.Single(await h.TopsAsync(here.Id));
        Assert.NotNull((await h.ItemAsync(foreign.Id))!.RemovedAt);

        // Zwei Kandidaten → Hinweis.
        var twoRoot = h.Folder("two");
        var two = await h.CreateLibraryAsync(Movies, "US", twoRoot);
        await h.AddItemAsync(two.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "104")]);
        await h.AddItemAsync(two.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "104")]);
        ReactivationHarness.WriteMovie(twoRoot, "Film (2010)", Nfo("104"));
        await h.ScanAsync(two.Id);
        Assert.Equal(3, (await h.TopsAsync(two.Id)).Count);

        var ambiguous = await h.NoticesAsync(MetadataRefresher.AmbiguousNotice);
        Assert.Equal(2, ambiguous.Count);
        Assert.Empty(await h.NoticesAsync(MetadataRefresher.ReactivatedNotice));

        // Quelle älter als das Fehlen des Ziels (über 24 h): beim ausdrücklichen Refresh mit Hinweis.
        var olderRoot = h.Folder("older");
        var older = await h.CreateLibraryAsync(Movies, "US", olderRoot);
        ReactivationHarness.WriteMovie(olderRoot, "Film (2010)", Nfo("103"));
        await h.ScanAsync(older.Id);
        var source = Assert.Single(await h.TopsAsync(older.Id));
        h.Time.Advance(TimeSpan.FromHours(25));
        await h.AddItemAsync(older.Id, VideoKinds.Movie, "Film", removedAt: h.Time.GetUtcNow(), ids: [("tmdb", "103")]);
        await h.RefreshAsync(source.Id);
        Assert.Equal(2, (await h.TopsAsync(older.Id)).Count);
        Assert.Equal(3, (await h.NoticesAsync(MetadataRefresher.AmbiguousNotice)).Count);

        // Zwei neue Ordner mit gleicher ID im selben Lauf: einer reaktiviert das Ziel (D67), der andere geht danach als
        // zweite Version hinein (D75, beide Seiten sicher über ihre NFO).
        var pairRoot = h.Folder("pair");
        var pair = await h.CreateLibraryAsync(Movies, "US", pairRoot);
        var target = await h.AddItemAsync(pair.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(1),
            removedAt: h.Time.GetUtcNow() - TimeSpan.FromHours(1), ids: [("tmdb", "105")]);
        ReactivationHarness.WriteMovie(pairRoot, "Film (2010) A", Nfo("105"));
        ReactivationHarness.WriteMovie(pairRoot, "Film (2010) B", Nfo("105"));
        await h.ScanAsync(pair.Id);
        var top = Assert.Single(await h.TopsAsync(pair.Id));
        Assert.Equal((target.Id, (DateTimeOffset?)null), (top.Id, top.RemovedAt));
        Assert.Equal(2, (await h.FilesAsync(target.Id)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_id_only_from_the_title_search_never_merges(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/search/movie", """{"results":[{"id":777,"title":"Known","release_date":"2000-01-01"}]}""")
            .Json("/3/movie/777", """{"id":777,"title":"Known","release_date":"2000-01-01"}""");
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        await h.AddItemAsync(library.Id, VideoKinds.Movie, "Known", removedAt: h.Time.GetUtcNow() - TimeSpan.FromHours(1), ids: [("tmdb", "777")]);

        ReactivationHarness.WriteMovie(root, "Known (2000)");
        await h.ScanAsync(library.Id);
        var tops = await h.TopsAsync(library.Id);
        Assert.Equal(2, tops.Count);
        var found = tops.Single(t => t.RemovedAt is null);
        Assert.Equal("777", (await h.IdsAsync(found.Id))["tmdb"]);

        // Auch der zweite Refresh hat keine sichere Seite (gespeicherte IDs ohne Sperre).
        await h.RefreshAsync(found.Id);
        Assert.Equal(2, (await h.TopsAsync(library.Id)).Count);
        Assert.Empty(await h.NoticesAsync(MetadataRefresher.ReactivatedNotice));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_merges_in_both_directions(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);

        // Auf das neue Item mit der ID des entfernten: zusammengeführt, das Ziel übernimmt die Sperre.
        var root = h.Folder("forward");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var removed = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", removedAt: h.Time.GetUtcNow() - TimeSpan.FromHours(1), ids: [("tmdb", "200")]);
        ReactivationHarness.WriteMovie(root, "Other (2011)");
        await h.ScanAsync(library.Id);
        var fresh = (await h.TopsAsync(library.Id)).Single(t => t.Id != removed.Id);
        await h.MatchAsync(fresh.Id, "tmdb", "200");
        var top = Assert.Single(await h.TopsAsync(library.Id));
        Assert.Equal(removed.Id, top.Id);
        Assert.Null(top.RemovedAt);
        Assert.Equal(fresh.CreatedAt, top.ReactivatedAt);
        Assert.Contains(LockedFields.ExternalIds, LockedFields.Read(top.LockedFields));

        // Auf ein weggeführtes Item: 404.
        var gone = await h.SendAsync(HttpMethod.Post, $"/items/{fresh.Id}/match", new { provider = "tmdb", value = "200" });
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(gone));
        Assert.Equal(HttpStatusCode.NotFound, (await h.SendAsync(HttpMethod.Post, $"/items/{fresh.Id}/refresh")).StatusCode);

        // Auf das entfernte Item mit der ID des neuen: Rückweg.
        var backRoot = h.Folder("back");
        var back = await h.CreateLibraryAsync(Movies, "US", backRoot);
        var folder = ReactivationHarness.WriteMovie(backRoot, "Film (2010)", Nfo("300"));
        await h.ScanAsync(back.Id);
        var newer = Assert.Single(await h.TopsAsync(back.Id));
        h.Time.Advance(TimeSpan.FromHours(1));
        var old = await h.AddItemAsync(back.Id, VideoKinds.Movie, "Film", createdAt: h.Time.GetUtcNow() - TimeSpan.FromDays(100),
            removedAt: h.Time.GetUtcNow() - TimeSpan.FromMinutes(30));
        await h.MatchAsync(old.Id, "tmdb", "300");
        var merged = Assert.Single(await h.TopsAsync(back.Id));
        Assert.Equal(old.Id, merged.Id);
        Assert.Null(merged.RemovedAt);
        Assert.Null(merged.ReactivatedAt);
        Assert.Null(await h.ItemAsync(newer.Id));
        Assert.Contains(Path.Combine(folder, "Film (2010).mkv"), await h.FilesAsync(old.Id));
    }

    /// <summary>Fix-Match neben einem Zusammenführen (D67 Punkt 8): weggeführt → 404, sonst ein Schreibkonflikt → 409.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_on_an_item_merged_away_meanwhile_answers_404_or_409(DatabaseKind kind)
    {
        var race = new MatchRace();
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, race.Use);
        var library = await h.CreateLibraryAsync(Movies, "US", h.Folder("movies"));
        var item = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film");

        race.BeforeTransaction = () => DeleteAsync(h, item.Id);
        var response = await h.SendAsync(HttpMethod.Post, $"/items/{item.Id}/match", new { provider = "tmdb", value = "1" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(response));

        var other = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film");
        race.Saving = () => throw new DbUpdateException("Simulated write conflict.");
        var conflict = await h.SendAsync(HttpMethod.Post, $"/items/{other.Id}/match", new { provider = "tmdb", value = "1" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("item.conflict", await ItemHost.CodeAsync(conflict));
    }

    /// <summary>Nur Postgres: Das Löschen zwischen Lesen und Speichern lässt das Speichern scheitern (SQLite sperrt ab BEGIN).</summary>
    [Fact]
    public async Task Fix_match_on_an_item_merged_away_while_saving_answers_404()
    {
        var race = new MatchRace();
        await using var h = await ReactivationHarness.StartAsync(DatabaseKind.Postgres, postgres, race.Use);
        var library = await h.CreateLibraryAsync(Movies, "US", h.Folder("movies"));
        var item = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", ids: [("imdb", "tt0000009")]);
        race.Saving = () => DeleteAsync(h, item.Id);
        var response = await h.SendAsync(HttpMethod.Post, $"/items/{item.Id}/match", new { provider = "tmdb", value = "1" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(response));
    }

    private static async Task DeleteAsync(ReactivationHarness h, Guid itemId)
    {
        await using var db = await h.ContextAsync();
        await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Participants_see_the_merge_hold_their_locks_and_can_refuse(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TestMergeParticipant>();
            s.AddSingleton<IItemMergeParticipant>(sp => sp.GetRequiredService<TestMergeParticipant>());
            RecordingVisibilityCache.Use(s);
        });
        var participant = h.Host.Services.GetRequiredService<TestMergeParticipant>();
        var cache = RecordingVisibilityCache.From(h.Host);
        var removedAt = h.Time.GetUtcNow() - TimeSpan.FromHours(1);

        var root = h.Folder("ok");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var target = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "400")]);
        ReactivationHarness.WriteMovie(root, "Film (2010)", Nfo("400"));
        await h.ScanAsync(library.Id);

        Assert.Equal([target.Id], (await h.TopsAsync(library.Id)).Select(t => t.Id));
        var merge = Assert.Single(participant.Applied);
        var pair = Assert.Single(merge.Pairs);
        Assert.Equal(target.Id, pair.IntoItemId);
        Assert.Empty(merge.Reparented);
        Assert.Equal(library.Id, merge.LibraryId);
        Assert.True(participant.LockHeldDuringApply);
        Assert.True(participant.Asked.Count >= 2, "first attempt without the lock, then again with it");
        Assert.Contains(target.Id, cache.Invalidated);
        Assert.Contains(pair.FromItemId, cache.Invalidated);
        Assert.Null(await h.ItemAsync(pair.FromItemId));

        // Ablehnung: kein Zusammenführen, Hinweis mit dem Code des Teilnehmers.
        participant.Refuse = true;
        var refusedRoot = h.Folder("refused");
        var refused = await h.CreateLibraryAsync(Movies, "US", refusedRoot);
        await h.AddItemAsync(refused.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "401")]);
        ReactivationHarness.WriteMovie(refusedRoot, "Film (2010)", Nfo("401"));
        await h.ScanAsync(refused.Id);
        Assert.Equal(2, (await h.TopsAsync(refused.Id)).Count);
        Assert.Single(await h.NoticesAsync(TestMergeParticipant.RefusedCode));

        // Scheitert der Commit: Cache unverändert, kein Event, nichts zusammengeführt (Muster D45).
        participant.Refuse = false;
        participant.Break = true;
        var brokenRoot = h.Folder("broken");
        var broken = await h.CreateLibraryAsync(Movies, "US", brokenRoot);
        var kept = await h.AddItemAsync(broken.Id, VideoKinds.Movie, "Film", removedAt: removedAt, ids: [("tmdb", "402")]);
        ReactivationHarness.WriteMovie(brokenRoot, "Film (2010)", Nfo("402"));
        var invalidatedBefore = cache.Invalidated.Count;
        await h.ScanAsync(broken.Id);
        var tops = await h.TopsAsync(broken.Id);
        Assert.Equal(2, tops.Count);
        Assert.NotNull((await h.ItemAsync(kept.Id))!.RemovedAt);
        Assert.DoesNotContain(h.Identity, e => e.ItemIds.Contains(kept.Id));
        Assert.DoesNotContain(kept.Id, cache.Invalidated.Skip(invalidatedBefore));
        Assert.Equal(JobState.Failed, (await h.LastRefreshAsync()).State);
        Assert.Single(await h.NoticesAsync(MetadataRefresher.ReactivatedNotice));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Waiting_item_purge_of_the_target_ends_with_not_removed(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(Movies, "US", root);
        var target = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", removedAt: h.Time.GetUtcNow() - TimeSpan.FromHours(1), ids: [("tmdb", "500")]);
        var folder = ReactivationHarness.WriteMovie(root, "Film (2010)", Nfo("500"));
        var source = await h.AddItemAsync(library.Id, VideoKinds.Movie, "Film", file: Path.Combine(folder, "Film (2010).mkv"), folderId: library.Folders[0].Id);

        var locks = h.Host.Services.GetRequiredService<IJobLock>();
        Guid purgeJob;
        await using (await locks.AcquireAllAsync([JobLockKeys.Scan(library.Id)], Ct))
        {
            var accepted = await h.SendAsync(HttpMethod.Delete, $"/items/{target.Id}?purge=true");
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            purgeJob = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("jobId").GetGuid();
            await h.WaitForJobAsync(purgeJob, JobState.Running);

            // Der Refresh unter dem schon gehaltenen scan:{lib}, wie im Job.
            var refresher = h.Host.Services.GetRequiredService<MetadataRefresher>();
            await using var db = await h.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var lib = await db.Libraries.AsNoTracking().SingleAsync(l => l.Id == library.Id, Ct);
            var item = await db.Items.SingleAsync(i => i.Id == source.Id, Ct);
            var outcome = await refresher.RefreshAsync(db, lib, item, Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            Assert.Equal(1, outcome.ReactivatedCount);
        }

        var job = await h.WaitForJobAsync(purgeJob, JobState.Failed);
        Assert.Equal(ItemErrors.NotRemoved, job.Error);
        Assert.Null((await h.ItemAsync(target.Id))!.RemovedAt);
        Assert.Null(await h.ItemAsync(source.Id));
    }

    /// <summary>Greift in den Fix-Match ein: vor dem BEGIN oder beim Speichern, je einmal.</summary>
    private sealed class MatchRace : DbTransactionInterceptor, ISaveChangesInterceptor
    {
        private Func<Task>? _before;
        private Func<Task>? _saving;

        public Func<Task>? BeforeTransaction { set => _before = value; }

        public Func<Task>? Saving { set => _saving = value; }

        public void Use(IServiceCollection services) =>
            services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(this)));

        public override async ValueTask<InterceptionResult<System.Data.Common.DbTransaction>> TransactionStartingAsync(
            System.Data.Common.DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<System.Data.Common.DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _before, null) is { } action)
                await action();
            return result;
        }

        public async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _saving, null) is { } action)
                await action();
            return result;
        }
    }
}
