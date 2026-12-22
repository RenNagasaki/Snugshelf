using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>Scan (M1, Plan <c>m1-scan</c>, ARCHITECTURE §5) auf beiden Providern: neu, geändert, fehlend, reaktiviert, Massenverlust, Erst-Scan.</summary>
public sealed class ScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset MTime2019 = new(2019, 3, 14, 21, 7, 0, TimeSpan.Zero);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_scan_adds_movies_with_versions_streams_and_subtitles(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010).mkv");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010) - 4K.mkv");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010).de.srt", "1\n");
        ScanHarness.Write(root, "Inception (2010)/Featurettes/Making of.mkv");
        ScanHarness.Write(root, ".snugshelf-trash/Old (2001)/Old (2001).mkv");
        ScanHarness.Write(root, "Heat (1995).mp4");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);

        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(3, summary.Added);
        await using var db = await h.ContextAsync();
        var movies = await db.Items.Where(i => i.LibraryId == library.Id).OrderBy(i => i.Title).ToListAsync(Ct);
        Assert.Equal([("Heat", 1995), ("Inception", 2010)], movies.Select(m => (m.Title, m.Year!.Value)));
        Assert.All(movies, m => Assert.Equal((VideoKinds.Movie, MTime2019, AddedAtSource.MTime), (m.Kind, m.AddedAt, m.AddedAtSource)));
        // CreatedAt ist die Uhr des Scans, nie MTime oder *arr (D67).
        Assert.All(movies, m => Assert.Equal(h.Time.GetUtcNow(), m.CreatedAt));
        Assert.Equal(TimeSpan.FromMinutes(42), movies[1].Runtime);

        var versions = (await db.MediaVersions.Where(v => v.ItemId == movies[1].Id).ToListAsync(Ct)).OrderBy(v => v.Name ?? string.Empty, StringComparer.Ordinal).ToList();
        Assert.Equal([null, "4K"], versions.Select(v => v.Name));
        Assert.All(versions, v => Assert.Equal(("mkv", 1920, 1080, "SDR"), (v.Container, v.Width, v.Height, v.VideoRange)));
        var plain = await db.MediaFiles.SingleAsync(f => f.MediaVersionId == versions[0].Id, Ct);
        var streams = await db.MediaStreams.Where(s => s.MediaFileId == plain.Id).OrderBy(s => s.Index).ToListAsync(Ct);
        Assert.Equal([(MediaStreamType.Video, (string?)null), (MediaStreamType.Audio, "ger"), (MediaStreamType.Subtitle, "de")],
            streams.Select(s => (s.Type, s.Language)));
        Assert.EndsWith("Inception (2010).de.srt", streams[2].ExternalPath, StringComparison.Ordinal);

        var folder = await db.LibraryFolders.SingleAsync(f => f.LibraryId == library.Id, Ct);
        Assert.Equal(ScanHarness.Start, folder.InitialScanCompletedAt);
        var scanned = h.Scanned.SelectMany(e => e.ItemIds).ToHashSet();
        Assert.True(movies.All(m => scanned.Contains(m.Id)));
        Assert.Equal(3, h.Probe.Probed.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Changed_missing_removed_after_grace_and_reactivated(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("shows");
        var e1 = ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E01 - Secrets.mkv");
        ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E02 - Lies.mkv");
        var e3 = ScanHarness.Write(root, "Dark (2017)/Season 02/Dark - S02E01 - Beginnings and Endings.mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Shows, root);
        await h.ScanAsync(library.Id);

        await using (var db = await h.ContextAsync())
        {
            var show = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Kind == VideoKinds.Show, Ct);
            Assert.Equal(("Dark", 2017), (show.Title, show.Year!.Value));
            var seasons = await db.Items.Where(i => i.ParentId == show.Id).OrderBy(i => i.IndexNumber).ToListAsync(Ct);
            Assert.Equal([1, 2], seasons.Select(s => s.IndexNumber!.Value));
            var episodes = await db.Items.Where(i => i.ParentId == seasons[0].Id).OrderBy(i => i.IndexNumber).ToListAsync(Ct);
            Assert.Equal([("Secrets", 1, 1), ("Lies", 2, 1)], episodes.Select(e => (e.Title, e.IndexNumber!.Value, e.ParentIndexNumber!.Value)));
        }

        // Geändert: neue Größe → neu analysiert.
        File.WriteAllText(e1, "a bigger video file");
        var probesBefore = h.Probe.Probed.Count;
        var changed = await h.ScanAsync(library.Id);
        Assert.Equal((0, 1, 0), (changed.Added, changed.Changed, changed.Missing));
        Assert.Equal(probesBefore + 1, h.Probe.Probed.Count);

        // Fehlend: MissingSince, aber noch nicht entfernt.
        File.Delete(e3);
        h.Time.Advance(TimeSpan.FromHours(1));
        var missingAt = h.Time.GetUtcNow();
        Assert.Equal(1, (await h.ScanAsync(library.Id)).Missing);
        await using (var db = await h.ContextAsync())
        {
            var file = await db.MediaFiles.SingleAsync(f => f.Path == e3, Ct);
            Assert.Equal(missingAt, file.MissingSince);
            Assert.Equal(0, await db.Items.CountAsync(i => i.LibraryId == library.Id && i.RemovedAt != null, Ct));
        }

        // Nach der Frist (7 Tage): Episode und ihre leere Staffel entfernt, die Serie nicht.
        h.Time.Advance(TimeSpan.FromDays(8));
        var removedAt = h.Time.GetUtcNow();
        Assert.Equal(2, (await h.ScanAsync(library.Id)).ItemsRemoved);
        await using (var db = await h.ContextAsync())
        {
            var removed = await db.Items.Where(i => i.LibraryId == library.Id && i.RemovedAt != null).ToListAsync(Ct);
            Assert.Equal(new HashSet<(ItemKind, DateTimeOffset)> { (VideoKinds.Season, removedAt), (VideoKinds.Episode, removedAt) }, removed.Select(i => (i.Kind, i.RemovedAt!.Value)).ToHashSet());
            // Nach dem Commit gemeldet (Sichtbarkeits-Cache).
            Assert.Equal(removed.Select(i => i.Id).Order(), h.Removed.SelectMany(e => e.ItemIds).Order());
        }

        // Wieder da: Episode und Staffel reaktiviert, Event nennt sie.
        ScanHarness.Write(root, "Dark (2017)/Season 02/Dark - S02E01 - Beginnings and Endings.mkv");
        h.Time.Advance(TimeSpan.FromHours(1));
        h.Scanned.Clear();
        var back = await h.ScanAsync(library.Id);
        Assert.Equal((1, 2), (back.Reappeared, back.ItemsReactivated));
        await using (var db = await h.ContextAsync())
        {
            var items = await db.Items.Where(i => i.LibraryId == library.Id).ToListAsync(Ct);
            Assert.All(items, i => Assert.Null(i.RemovedAt));
            var reactivated = items.Where(i => i.ReactivatedAt is not null).ToList();
            Assert.Equal(new HashSet<ItemKind> { VideoKinds.Season, VideoKinds.Episode }, reactivated.Select(i => i.Kind).ToHashSet());
            Assert.True(reactivated.All(i => h.Scanned.SelectMany(e => e.ItemIds).Contains(i.Id)));
            Assert.Null((await db.MediaFiles.SingleAsync(f => f.Path == e3, Ct)).MissingSince);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Mass_loss_aborts_the_scan_without_any_change(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        for (var i = 0; i < 60; i++)
            ScanHarness.Write(root, $"Movie {i} ({1990 + (i % 30)})/Movie {i} ({1990 + (i % 30)}).mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);

        // Ein neuer Ordner mit eigenem Erst-Scan, dann verschwindet der alte Bestand (z. B. Platte ausgehängt, Ordner leer).
        var second = h.Folder("movies-new");
        ScanHarness.Write(second, "Dune (2021)/Dune (2021).mkv");
        await using (var db = await h.ContextAsync())
        {
            db.LibraryFolders.Add(new LibraryFolder { LibraryId = library.Id, Path = second });
            await db.SaveChangesAsync(Ct);
        }
        foreach (var directory in Directory.GetDirectories(root))
            Directory.Delete(directory, recursive: true);

        var failure = await Assert.ThrowsAsync<JobFailedException>(() => h.ScanAsync(library.Id));
        Assert.Equal(ScanErrors.MassLoss, failure.Code);

        await using (var db = await h.ContextAsync())
        {
            Assert.Equal(0, await db.MediaFiles.CountAsync(f => f.MissingSince != null, Ct));
            Assert.Equal(60, await db.Items.CountAsync(i => i.LibraryId == library.Id, Ct));
            Assert.Null((await db.LibraryFolders.SingleAsync(f => f.Path == second, Ct)).InitialScanCompletedAt);
            var notice = await db.AdminNotices.SingleAsync(n => n.Code == ScanErrors.MassLoss, Ct);
            Assert.Equal("library:" + library.Id.ToString("D"), notice.Scope);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Initial_scan_only_after_a_complete_full_scan_and_later_files_count_from_discovery(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("shows");
        ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E01.mkv");
        ScanHarness.Write(root, "Andor (2022)/Season 01/Andor - S01E01.mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Shows, root);

        // Teil-Scan: liest nur seinen Ordner, setzt InitialScanCompletedAt nie, zählt aber als Erst-Scan (MTime).
        var partial = await h.ScanAsync(library.Id, Path.Combine(root, "Dark (2017)"));
        Assert.Equal(1, partial.Added);
        await using (var db = await h.ContextAsync())
        {
            Assert.Null((await db.LibraryFolders.SingleAsync(f => f.LibraryId == library.Id, Ct)).InitialScanCompletedAt);
            var episode = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Kind == VideoKinds.Episode, Ct);
            Assert.Equal((MTime2019, AddedAtSource.MTime), (episode.AddedAt, episode.AddedAtSource));
        }

        h.Time.Advance(TimeSpan.FromMinutes(5));
        await h.ScanAsync(library.Id);
        var completedAt = h.Time.GetUtcNow();
        await using (var db = await h.ContextAsync())
            Assert.Equal(completedAt, (await db.LibraryFolders.SingleAsync(f => f.LibraryId == library.Id, Ct)).InitialScanCompletedAt);

        // Später gefundene Datei mit MTime 2019 → Fundzeitpunkt.
        h.Time.Advance(TimeSpan.FromDays(2));
        var found = ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E02.mkv");
        await h.ScanAsync(library.Id, found);
        await using (var db = await h.ContextAsync())
        {
            var episode = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Kind == VideoKinds.Episode && i.IndexNumber == 2, Ct);
            Assert.Equal((h.Time.GetUtcNow(), AddedAtSource.Scan), (episode.AddedAt, episode.AddedAtSource));
            Assert.Equal(1, await db.Items.CountAsync(i => i.LibraryId == library.Id && i.Kind == VideoKinds.Show && i.Title == "Dark", Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arr_date_added_beats_the_mtime_with_one_bulk_call_per_scan(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var withArr = ScanHarness.Write(root, "Dune (2021)/Dune (2021).mkv");
        ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        var today = ScanHarness.Start.AddHours(-2);
        h.Arr.Dates[withArr] = today;
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await AddInstancesAsync(h, ArrKind.Radarr);

        await h.ScanAsync(library.Id);

        Assert.Equal([(ContentKind.Movie, new[] { root })], h.Arr.Calls.Select(c => (c.Content, c.Folders)));
        await using (var db = await h.ContextAsync())
        {
            var items = await db.Items.Where(i => i.LibraryId == library.Id).ToDictionaryAsync(i => i.Title, Ct);
            Assert.Equal((today, AddedAtSource.Provider, ArrAddon.AddonId), (items["Dune"].AddedAt, items["Dune"].AddedAtSource, items["Dune"].AddedAtProvider));
            Assert.Equal((MTime2019, AddedAtSource.MTime, (string?)null), (items["Heat"].AddedAt, items["Heat"].AddedAtSource, items["Heat"].AddedAtProvider));
            using var client = h.Host.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/items/{items["Dune"].Id}");
            request.Headers.Authorization = TestAuth.Admin(Guid.CreateVersion7());
            var view = System.Text.Json.JsonDocument.Parse(await (await client.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct)).RootElement;
            Assert.Equal(("provider", "snugshelf.arr"), (view.GetProperty("addedAtSource").GetString(), view.GetProperty("addedAtProvider").GetString()));
        }

        // *arr kennt die Datei später: der nächste Voll-Scan ersetzt die MTime (Rangfolge neu angewandt).
        h.Arr.Dates[Path.Combine(root, "Heat (1995)", "Heat (1995).mkv")] = today;
        await h.ScanAsync(library.Id);
        await using (var db = await h.ContextAsync())
        {
            var heat = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Title == "Heat", Ct);
            Assert.Equal((today, AddedAtSource.Provider, ArrAddon.AddonId), (heat.AddedAt, heat.AddedAtSource, heat.AddedAtProvider));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task No_date_added_without_an_instance_of_the_kind_and_no_lookup_for_clips(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var movies = h.Folder("movies");
        var clips = h.Folder("clips");
        var movie = ScanHarness.Write(movies, "Dune (2021)/Dune (2021).mkv");
        var clip = ScanHarness.Write(clips, "idents/logo.mkv");
        h.Arr.Dates[movie] = ScanHarness.Start.AddHours(-2);
        h.Arr.Dates[clip] = ScanHarness.Start.AddHours(-2);
        var moviesLibrary = await h.CreateLibraryAsync(LibraryTypeNames.Movies, movies);
        var clipsLibrary = await h.CreateLibraryAsync(LibraryTypeNames.Clips, clips);
        await AddInstancesAsync(h, ArrKind.Sonarr);

        await h.ScanAsync(moviesLibrary.Id);
        Assert.Empty(h.Arr.Calls);

        await AddInstancesAsync(h, ArrKind.Radarr);
        await h.ScanAsync(clipsLibrary.Id);

        Assert.Empty(h.Arr.Calls);
        await using var db = await h.ContextAsync();
        var added = await db.Items.Where(i => i.LibraryId == moviesLibrary.Id || i.LibraryId == clipsLibrary.Id)
            .Select(i => new { i.Title, i.AddedAtSource }).ToListAsync(Ct);
        Assert.Equal([("Dune", AddedAtSource.MTime), ("logo", AddedAtSource.MTime)],
            added.Select(i => (i.Title, i.AddedAtSource)).OrderBy(i => i.Title, StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Date_added_is_the_earliest_plausible_date_across_media_managers_with_the_reporting_addon_id(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartWithDateAddonAsync(kind, postgres);
        var root = h.Folder("movies");
        var dune = ScanHarness.Write(root, "Dune (2021)/Dune (2021).mkv");
        var heat = ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        var alien = ScanHarness.Write(root, "Alien (1979)/Alien (1979).mkv");
        var brazil = ScanHarness.Write(root, "Brazil (1985)/Brazil (1985).mkv");
        var start = ScanHarness.Start;
        h.Arr.Dates[dune] = start.AddHours(-2);
        h.Arr.Dates[heat] = start.AddHours(-5);
        h.Arr.Dates[brazil] = start.AddHours(-6);
        DateCaseAddon.WriteDates(h.Db, new Dictionary<string, DateTimeOffset>
        {
            [dune] = start.AddHours(-3),
            [heat] = start.AddHours(-1),
            [alien] = start.AddHours(-4),
            [brazil] = new(1985, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await AddInstancesAsync(h, ArrKind.Radarr);
        await AddDateServicesAsync(h);

        await h.ScanAsync(library.Id);

        Assert.Equal(["movie:dates-a"], DateCaseAddon.Calls(h.Db));
        Assert.Equal([ContentKind.Movie], h.Arr.Calls.Select(c => c.Content));
        await using (var db = await h.ContextAsync())
        {
            var items = await db.Items.Where(i => i.LibraryId == library.Id).ToDictionaryAsync(i => i.Title, Ct);
            Assert.Equal(
                [
                    ("Alien", start.AddHours(-4), AddedAtSource.Provider, DateCaseAddon.Id),
                    ("Brazil", start.AddHours(-6), AddedAtSource.Provider, ArrAddon.AddonId),
                    ("Dune", start.AddHours(-3), AddedAtSource.Provider, DateCaseAddon.Id),
                    ("Heat", start.AddHours(-5), AddedAtSource.Provider, ArrAddon.AddonId),
                ],
                items.Values.OrderBy(i => i.Title, StringComparer.Ordinal).Select(i => (i.Title, i.AddedAt, i.AddedAtSource, i.AddedAtProvider)));
        }

        // A disabled addon is no longer available: its manager is not asked, a new file gets no date from it.
        await using (var db = await h.ContextAsync())
        {
            var state = await db.AddonStates.SingleAsync(a => a.AddonId == DateCaseAddon.Id, Ct);
            state.Enabled = false;
            await db.SaveChangesAsync(Ct);
        }
        var ran = ScanHarness.Write(root, "Ran (1985)/Ran (1985).mkv");
        DateCaseAddon.WriteDates(h.Db, new Dictionary<string, DateTimeOffset> { [ran] = start.AddHours(-4) });
        h.Time.Advance(TimeSpan.FromMinutes(1));

        await h.ScanAsync(library.Id);

        Assert.Equal(["movie:dates-a"], DateCaseAddon.Calls(h.Db));
        await using (var db = await h.ContextAsync())
        {
            var added = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Title == "Ran", Ct);
            Assert.Equal((h.Time.GetUtcNow(), AddedAtSource.Scan, (string?)null), (added.AddedAt, added.AddedAtSource, added.AddedAtProvider));
        }
    }

    /// <summary>Two rows of <see cref="DateCaseAddon"/>: only <c>dates-a</c> serves the media manager point.</summary>
    private static async Task AddDateServicesAsync(ScanHarness h)
    {
        await using var db = await h.ContextAsync();
        foreach (var (name, points) in new[] { ("dates-a", "media-manager"), ("dates-b", "request-backend") })
        {
            db.ExternalServices.Add(new ExternalService
            {
                AddonId = DateCaseAddon.Id, Kind = DateCaseAddon.Kind, Name = name, BaseUrl = "http://" + name + ".example.org",
                SecretEncrypted = string.Empty, CreatedAt = ScanHarness.Start, Points = points,
            });
        }
        await db.SaveChangesAsync(Ct);
    }

    private static async Task AddInstancesAsync(ScanHarness h, params ArrKind[] kinds)
    {
        await using var db = await h.ContextAsync();
        foreach (var arrKind in kinds)
        {
            db.ExternalServices.Add(new ExternalService
            {
                AddonId = ArrAddon.AddonId, Kind = ArrKinds.ToKey(arrKind), Name = arrKind.ToString().ToLowerInvariant(),
                BaseUrl = "http://" + arrKind.ToString().ToLowerInvariant() + ":7878", SecretEncrypted = "x", CreatedAt = ScanHarness.Start,
                Points = "request-backend,media-manager",
            });
            h.Arr.Served[ArrKinds.ContentOf(arrKind)] = true;
        }
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unmounted_folder_marks_nothing_missing_and_notifies_the_admin(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Dune (2021)/Dune (2021).mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);

        Directory.Delete(root, recursive: true);
        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(0, summary.Missing);
        await using var db = await h.ContextAsync();
        Assert.Equal(0, await db.MediaFiles.CountAsync(f => f.MissingSince != null, Ct));
        Assert.Equal(1, await db.AdminNotices.CountAsync(n => n.Code == ScanErrors.FolderUnavailable, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_endpoint_queues_the_job_and_checks_the_library(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Dune (2021)/Dune (2021).mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        using var client = h.Host.CreateClient();
        var admin = Guid.CreateVersion7();

        async Task<HttpResponseMessage> PostAsync(Guid id, object? body = null, bool asAdmin = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/libraries/{id}/scan") { Content = body is null ? null : JsonContent.Create(body) };
            request.Headers.Authorization = asAdmin ? TestAuth.Admin(admin) : TestAuth.User(Guid.CreateVersion7());
            return await client.SendAsync(request, Ct);
        }

        var accepted = await PostAsync(library.Id);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var jobId = (await accepted.Content.ReadFromJsonAsync<JobAccepted>(Ct))!.JobId;
        var job = await WaitForJobAsync(h, jobId);
        Assert.Equal((JobState.Succeeded, JobKinds.Scan, library.Id), (job.State, job.Kind, job.TargetId));
        await using (var db = await h.ContextAsync())
            Assert.Equal(1, await db.Items.CountAsync(i => i.LibraryId == library.Id, Ct));

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(library.Id, new { folders = new[] { Path.Combine(root, "Dune (2021)") } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(library.Id, new { folders = new[] { Path.GetTempPath() } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Guid.CreateVersion7())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(library.Id, asAdmin: false)).StatusCode);

        await using (var db = await h.ContextAsync())
            await db.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, ScanHarness.Start), Ct);
        var deleting = await PostAsync(library.Id);
        Assert.Equal(HttpStatusCode.Conflict, deleting.StatusCode);
        Assert.Contains("library.deleting", await deleting.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_job_of_a_library_deleted_while_waiting_fails_cleanly(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await using (var db = await h.ContextAsync())
            await db.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, ScanHarness.Start), Ct);

        var failure = await Assert.ThrowsAsync<JobFailedException>(() => h.ScanAsync(library.Id));
        Assert.Equal(ScanErrors.LibraryDeleting, failure.Code);
        Assert.Equal(ScanErrors.LibraryNotFound, (await Assert.ThrowsAsync<JobFailedException>(() => h.ScanAsync(Guid.CreateVersion7()))).Code);
    }

    /// <summary>
    /// Ausstiegskriterium M1 „2.000 Dateien in &lt; 5 min“ (ohne ffprobe-Laufzeit, die je Datei hinzukommt, siehe
    /// ARCHITECTURE §5 „Umsetzung (M1 m1-scan)“). Gemessen werden Discover, Parse, Hierarchie und Schreiben.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_thousand_files_are_scanned_in_under_five_minutes(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("shows");
        for (var show = 0; show < 40; show++)
        {
            for (var season = 1; season <= 5; season++)
            {
                for (var episode = 1; episode <= 10; episode++)
                    ScanHarness.Write(root, $"Show {show} (2000)/Season {season:00}/Show {show} - S{season:00}E{episode:00} - Title.mkv");
            }
        }
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Shows, root);

        var watch = Stopwatch.StartNew();
        var summary = await h.ScanAsync(library.Id);
        watch.Stop();
        var rescan = Stopwatch.StartNew();
        await h.ScanAsync(library.Id);
        rescan.Stop();

        Assert.Equal(2000, summary.Added);
        TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: 2000 files first scan {watch.Elapsed.TotalSeconds:F1} s, rescan {rescan.Elapsed.TotalSeconds:F1} s");
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(5), $"First scan took {watch.Elapsed}.");
        await using var db = await h.ContextAsync();
        Assert.Equal(2000 + 200 + 40, await db.Items.CountAsync(i => i.LibraryId == library.Id, Ct));
    }

    private static async Task<Job> WaitForJobAsync(ScanHarness h, Guid id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await h.ContextAsync();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Job {id} stayed {job.State}.");
            await Task.Delay(20, Ct);
        }
    }
}
