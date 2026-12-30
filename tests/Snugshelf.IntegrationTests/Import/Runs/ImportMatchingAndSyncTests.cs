using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Runs;

/// <summary>Episoden nach D93/D97, Zeitplan, Aufbewahrung (D95) und <c>IHistorySync</c> (D21), beide Provider.</summary>
public sealed class ImportMatchingAndSyncTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = RunHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string FireflyTvdb = "78874";

    private sealed record Shows(Guid LibraryId, Guid Show, Dictionary<(int, int), Guid> Episodes, string Folder);

    /// <summary>Serien-Bibliothek (Episodenordnung TMDB aired, Dateinummern tvdb.aired) mit Firefly S01E01 bis S01E11.</summary>
    private static async Task<Shows> AddShowsAsync(ImportHarness h, string? doubleEpisodeFile = null)
    {
        var folder = h.Host.Folder("shows");
        var library = await h.Host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        await using var db = await h.Host.ContextAsync();
        var now = DateTimeOffset.UtcNow;
        Item New(ItemKind kind, string title, Guid? parent, int? index, int? season) => new()
        {
            LibraryId = library.Id, Kind = kind, Title = title, SortTitle = title, ParentId = parent, IndexNumber = index,
            ParentIndexNumber = season, AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var show = New(VideoKinds.Show, "Firefly", null, null, null);
        var seasonItem = New(VideoKinds.Season, "Season 1", show.Id, 1, null);
        db.Items.AddRange(show, seasonItem);
        db.ExternalIds.AddRange(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = FireflyTvdb }, new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = "1437" });
        var episodes = new Dictionary<(int, int), Guid>();
        foreach (var number in new[] { 1, 11, 23 })
        {
            var episode = New(VideoKinds.Episode, $"E{number}", seasonItem.Id, number, 1);
            db.Items.Add(episode);
            episodes[(1, number)] = episode.Id;
            var file = number == 23 && doubleEpisodeFile is not null ? doubleEpisodeFile : $"Firefly/Season 01/S01E{number:00}.mkv";
            var version = new MediaVersion { ItemId = episode.Id };
            db.AddRange(version, new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, file), MTime = now, Size = 1 });
        }
        // S01E11 trägt die TVDB-ID aus einer NFO, die zur Datei gehört (in Plex unter tvdbDvd die ID von „Serenity“ = Datei S01E01).
        db.ExternalIds.Add(new ExternalId { ItemId = episodes[(1, 11)], Provider = "tvdb", Value = "297999" });
        db.ExternalIds.Add(new ExternalId { ItemId = episodes[(1, 23)], Provider = "tmdb", Value = "e23" });
        await db.SaveChangesAsync(Ct);
        return new Shows(library.Id, show.Id, episodes, folder);
    }

    private static SourceSnapshot Episode(int number, string? numbering, string? ordering, Dictionary<string, string>? ids = null, string? path = null) =>
        new("2", ImportItemKind.Episode, ids ?? [], new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = FireflyTvdb }, 1, number, numbering, ordering), path);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episodes_follow_D93(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var shows = await AddShowsAsync(h);
        var scope = new MatchScope(shows.LibraryId, EpisodeOrderingRules.DefaultFileNumbering, [], SourcePlatform.Posix);
        var matcher = h.Host.Host.Services.GetRequiredService<IImportMatcher>();
        await using var db = await h.Host.ContextAsync();
        async Task<MatchOutcome> Match(SourceSnapshot s) => await matcher.MatchAsync(db, s, scope, Ct);

        // Firefly: eigene ID unter tvdbDvd zeigt auf S01E11, übersprungen, Treffer S01E01 über die Nummern.
        var firefly = await Match(Episode(1, EpisodeOrderingRules.File, "tvdb.dvd", new() { ["tvdb"] = "297999" }));
        Assert.Equal((ImportMatchStatus.Matched, shows.Episodes[(1, 1)], ImportMatcher.ByShowEpisode), (firefly.Status, firefly.ItemId, firefly.By));

        // Nummern als tvdb.aired (= FileNumbering) zählen, tvdb.dvd nicht: weiter mit dem Pfad, ohne Pfad ungematcht.
        Assert.Equal(shows.Episodes[(1, 11)], (await Match(Episode(11, "tvdb.aired", null))).ItemId);
        Assert.Equal(ImportMatchStatus.Unmatched, (await Match(Episode(11, "tvdb.dvd", null))).Status);
        var byPath = await Match(Episode(11, "tvdb.dvd", null, path: Path.Combine(shows.Folder, "Firefly/Season 01/S01E11.mkv")));
        Assert.Equal((shows.Episodes[(1, 11)], ImportMatcher.ByPath), (byPath.ItemId, byPath.By));

        // Eigene ID mit passender Ordnung und passendem Anbieter trifft; übersprungene IDs ohne weiteren Treffer → Konflikt.
        var own = await Match(Episode(99, null, ReservedProviders.TmdbAiredOrdering, new() { ["tmdb"] = "e23" }));
        Assert.Equal((shows.Episodes[(1, 23)], ImportMatcher.ByExternalId), (own.ItemId, own.By));
        var skipped = await Match(Episode(5, EpisodeOrderingRules.File, "tvdb.dvd", new() { ["tvdb"] = "297999" }));
        Assert.Equal(ImportMatchStatus.Conflict, skipped.Status);
        Assert.Empty(skipped.Candidates);

        // Kein Kreuz-Treffer Film/Serie.
        var movie = await matcher.MatchAsync(db, new SourceSnapshot("2", ImportItemKind.Movie, new Dictionary<string, string> { ["tmdb"] = "1437" }, null, null), scope, Ct);
        Assert.Equal(ImportMatchStatus.Unmatched, movie.Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Double_episode_counts_once_and_parks_the_second_part(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var shows = await AddShowsAsync(h, doubleEpisodeFile: "Firefly/Season 01/S01E23-E24.mkv");
        await h.MarkScannedAsync();
        await using (var db = await h.Host.ContextAsync())
        {
            db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = h.SourceId, SourceLibraryKey = "2", LibraryId = shows.LibraryId });
            await db.SaveChangesAsync(Ct);
        }
        h.Fake.Libraries.Add(new SourceLibrary("2", "Shows", ImportItemKind.Show, T0.AddYears(-1)));
        var path = Path.Combine(shows.Folder, "Firefly/Season 01/S01E23-E24.mkv");
        SourceItem Part(int number) => new($"2:e{number}", "2", ImportItemKind.Episode, new Dictionary<string, string>(),
            new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = FireflyTvdb }, 1, number, EpisodeOrderingRules.File, null), path, $"E{number}", null, null, false);
        h.Fake.Items.AddRange([Part(24), Part(23)]);
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("2:e23", 1, [1]), RunHarness.State("2:e24", 1, [2]));

        var (_, run) = await h.RunAsync();

        var item = shows.Episodes[(1, 23)];
        Assert.Equal(1, (await h.StateAsync(user, item))!.PlayCount);
        var events = await h.EventsAsync(user);
        Assert.Equal(item, events.Single(e => e.SourceItemKey == "2:e23").ItemId);
        Assert.Null(events.Single(e => e.SourceItemKey == "2:e24").ItemId);
        Assert.Empty(run!.Report!.UnmatchedItems);
        await using var check = await h.Host.ContextAsync();
        Assert.All(await check.ImportSourceItems.Where(s => s.SourceLibraryKey == "2").ToListAsync(Ct), s => Assert.Equal(ImportMatchStatus.Matched, s.Status));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Schedule_is_due_across_the_clock_change_and_skips_archived_and_busy_sources(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var busy = await h.AddFakeSourceAsync("busy");
        var archived = await h.AddFakeSourceAsync("archived");
        await using (var db = await h.Host.ContextAsync())
        {
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.Schedule, "30 2 * * *"), Ct);
            await db.ImportSources.Where(s => s.Id == archived).ExecuteUpdateAsync(u => u.SetProperty(s => s.ArchivedAt, T0), Ct);
            db.Jobs.Add(new Job { Kind = JobKinds.ImportRun, State = JobState.Running, TargetType = JobTargetTypes.ImportSource, TargetId = busy, CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }
        var schedule = h.Host.Host.Services.GetRequiredService<ImportScheduleService>();
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

        // 29.03.2026: 02:30 gibt es in Berlin nicht, fällig direkt nach der Umstellung (01:00 UTC).
        Assert.Empty(await schedule.EnqueueDueAsync(berlin, new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 29, 0, 59, 0, TimeSpan.Zero), Ct));
        var due = await schedule.EnqueueDueAsync(berlin, new DateTimeOffset(2026, 3, 29, 0, 59, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 29, 1, 1, 0, TimeSpan.Zero), Ct);

        Assert.Equal([h.SourceId], due);
        await using var check = await h.Host.ContextAsync();
        var job = await check.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.ImportRun && j.TargetId == h.SourceId, Ct);
        Assert.Equal(ImportRunTrigger.Schedule, ImportRunJobParametersOf(job).Trigger);
        Assert.False(ImportRunJobParametersOf(job).DryRun);
        await h.Host.WaitForJobAsync(job.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Schedule_defers_a_due_run_until_the_scans_are_done_instead_of_taking_a_job_slot(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.Schedule, "0 3 * * *"), Ct);
        var schedule = h.Host.Host.Services.GetRequiredService<ImportScheduleService>();
        var due = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);

        // Fällig, aber die Bibliothek ist noch nie ganz gescannt: kein Job, zurückgestellt.
        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
        Assert.Equal([h.SourceId], schedule.Deferred);
        await using (var check = await h.Host.ContextAsync())
            Assert.False(await check.Jobs.AnyAsync(j => j.Kind == JobKinds.ImportRun, Ct));

        // Nach dem Scan in der nächsten Runde (nicht mehr fällig) eingestellt.
        await h.MarkScannedAsync();
        Assert.Equal([h.SourceId], await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due, due.AddMinutes(1), Ct));
        Assert.Empty(schedule.Deferred);
        await using var after = await h.Host.ContextAsync();
        var job = await after.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.ImportRun, Ct);
        await h.Host.WaitForJobAsync(job.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Schedule_queues_a_deferred_run_after_the_scan_wait_so_the_job_reports_it(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.Schedule, "0 3 * * *"), Ct);
        var schedule = h.Host.Host.Services.GetRequiredService<ImportScheduleService>();
        var due = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);
        var waitHours = h.Host.Host.Services.GetRequiredService<Snugshelf.Core.Configuration.SnugshelfSettings>().Import.ScanWaitHours;

        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
        Assert.Equal([h.SourceId], await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due, due.AddHours(waitHours), Ct));
        Assert.Empty(schedule.Deferred);
        // Der Job wartet jetzt selbst (Frist ab Jobstart); fertig scannen, damit er endet.
        await h.MarkScannedAsync();
        await using var after = await h.Host.ContextAsync();
        await h.Host.WaitForJobAsync((await after.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.ImportRun, Ct)).Id);
    }

    private static ImportRunJobParameters ImportRunJobParametersOf(Job job) =>
        System.Text.Json.JsonSerializer.Deserialize<ImportRunJobParameters>(job.Parameters, JobJson.Options)!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_keeps_the_newest_and_the_newest_executed_run(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var old = T0.AddYears(-1);
        ImportRun Run(int day, bool dryRun) => new()
        {
            ImportSourceId = h.SourceId, DryRun = dryRun, Status = ImportRunStatus.Succeeded, StartedAt = old.AddDays(day), FinishedAt = old.AddDays(day),
        };
        var oldest = Run(0, false);
        var executed = Run(1, false);
        var newestDry = Run(2, true);
        var olderDry = Run(1, true);
        await using (var db = await h.Host.ContextAsync())
        {
            db.ImportRuns.AddRange(oldest, executed, newestDry, olderDry);
            await db.SaveChangesAsync(Ct);
        }
        var step = h.Host.Host.Services.GetServices<IHousekeepingStep>().Single(s => s.Name == "import-runs");

        await using (var db = await h.Host.ContextAsync())
        {
            var result = await step.RunAsync(db, new HousekeepingContext(DateTimeOffset.UtcNow), Ct);
            Assert.Equal(2, result.Deleted);
        }

        await using var check = await h.Host.ContextAsync();
        Assert.Equal(new[] { executed.Id, newestDry.Id }.Order(), (await check.ImportRuns.Select(r => r.Id).ToListAsync(Ct)).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_sync_reads_new_plays_and_reports_unreachable_accounts(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 1, [1]));
        var sync = h.Host.Host.Services.GetRequiredService<IHistorySync>();

        // Ohne ParallelMode keine Quelle.
        Assert.Empty(await sync.SyncItemsAsync([movie.Id], Ct));
        await h.RunAsync();
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.ParallelMode, true), Ct);
        Assert.Equal(HistorySyncOutcome.Current, Assert.Single(await sync.SyncItemsAsync([movie.Id], Ct)).Outcome);

        // Lauf zu alt: inkrementell nur für dieses Quell-Item, neue Plays kommen an, laufende Wiedergabe abgebildet.
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSuccessAt, T0.AddYears(-1)), Ct);
        h.SetStates("a", RunHarness.State("m1", 2, [1, 2]));
        h.Fake.Active = [new SourceActivity("a", "m1", 100)];
        var result = Assert.Single(await sync.SyncItemsAsync([movie.Id], Ct));
        Assert.Equal(HistorySyncOutcome.Current, result.Outcome);
        Assert.Equal(new SourceActivityOnItem(movie.Id, user), Assert.Single(result.Active));
        Assert.Equal(2, (await h.StateAsync(user, movie.Id))!.PlayCount);
        await using (var db = await h.Host.ContextAsync())
            Assert.True(await db.ImportRuns.AnyAsync(r => r.Trigger == ImportRunTrigger.HistorySync && r.Status == ImportRunStatus.Succeeded, Ct));

        // Ein zugeordneter Account vorübergehend nicht lesbar → Unreachable (D21), ebenso die Quelle selbst.
        h.Fake.Accounts[0] = new SourceAccount("a", "a", null, SourceAccountAccess.Unavailable);
        Assert.Equal(HistorySyncOutcome.Unreachable, Assert.Single(await sync.SyncItemsAsync([movie.Id], Ct)).Outcome);
        h.Fake.Accounts[0] = new SourceAccount("a", "a", null, SourceAccountAccess.Full);
        h.Fake.Reachable = false;
        Assert.Equal(HistorySyncOutcome.Unreachable, Assert.Single(await sync.SyncItemsAsync([movie.Id], Ct)).Outcome);
    }
}
