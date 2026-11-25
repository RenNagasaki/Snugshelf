using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.DeleteViaArr;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// <c>DeleteViaArr</c> (<c>m4-arr-delete</c>, DELETION_RULES „Zusätzlich für <c>DeleteViaArr</c>“, D20, Re-Review R-B1/R-H3/R-M4) gegen
/// die aufgezeichneten Antworten in <c>tests/fixtures/arr/cleanup</c>, ausgeführt über die echte Schritt-Schleife. Jedes Szenario prüft
/// am Ende das Request-Protokoll auf D20; <see cref="Exit_criterion_no_scenario_ever_deletes_an_entry_with_its_files"/> fasst alle zusammen.
/// </summary>
public sealed class DeleteViaArrTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Season_scope_deletes_only_the_season_files_and_sends_the_full_seasons_array(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await SeasonAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> SeasonAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        // Eintrag entfernen gilt nur für Film/Serie: bei einer Staffel bleibt die Serie trotz Schalter.
        await h.SetRemoveEntryAsync(h.SonarrId);
        var candidate = await h.CandidateAsync("s1", CleanupScope.Season);

        var result = await h.RunAsync(candidate, CleanupScope.Season);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Equal(
        [
            "sonarr DELETE /api/v3/episodefile/411", "sonarr DELETE /api/v3/episodefile/412", "sonarr PUT /api/v3/episode/monitor",
            "sonarr PUT /api/v3/series/41?moveFiles=false",
        ], h.Writes());
        var monitor = JsonNode.Parse(h.Arr.Log.Single(r => r.Path == "/api/v3/episode/monitor").Body!)!;
        Assert.Equal("""{"episodeIds":[4101,4102],"monitored":false}""", monitor.ToJsonString());
        // Vollständiges seasons-Array: Staffel 2 bleibt mit allen Feldern, nur Staffel 1 ändert sich, sonst nichts an der Serie.
        var expected = ArrFixtureSeries();
        expected["seasons"]![0]!["monitored"] = false;
        var put = JsonNode.Parse(h.Arr.Log.Single(r => r.Method == HttpMethod.Put && r.Path == "/api/v3/series/41").Body!)!;
        Assert.True(JsonNode.DeepEquals(expected, put), put.ToJsonString());

        Assert.False(File.Exists(h.Files[411].Path));
        Assert.False(File.Exists(h.Files[412].Path));
        Assert.True(File.Exists(h.Files[421].Path));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, 1500000011L + 1500000012L), (row.State, row.Step, row.Bytes));
        Assert.Equal([(h.Files[411].FileId, (int?)411), (h.Files[412].FileId, 412)],
            CleanupFiles.Read(row.FilesDeleted).Select(f => (f.MediaFileId, f.ArrFileId)).OrderBy(f => f.ArrFileId));
        Assert.Empty(await h.DutiesAsync());
        var audit = Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        Assert.Equal((h.SonarrId.ToString("D"), "Season"), ((string?)JsonNode.Parse(audit.Detail)!["arrInstanceId"], (string?)JsonNode.Parse(audit.Detail)!["kind"]));
        return [.. h.Arr.Log];
    }

    private static JsonObject ArrFixtureSeries() => FakeArrScenario.Fixture("sonarr-series.json").AsArray()[0]!.DeepClone().AsObject();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_size_or_path_mismatch_fails_without_any_delete(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        // Größe weicht ab (z. B. Datei ersetzt, Scan noch nicht gelaufen).
        await using (var db = await h.Host.ContextAsync())
        {
            var file = await db.MediaFiles.FindAsync([h.Files[312].FileId], Ct);
            file!.Size += 1;
            await db.SaveChangesAsync(Ct);
        }
        var movie = await h.CandidateAsync("movie", CleanupScope.Movie);
        // Eine Datei der Episode liegt auf der Platte, die Sonarr nicht kennt (anderer Pfad).
        var extra = Path.Combine(Path.GetDirectoryName(h.Files[421].Path)!, "Tidal Hours (2021) - S02E01 - Spring Tide.proper.mkv");
        await File.WriteAllTextAsync(extra, "x", Ct);
        await using (var db = await h.Host.ContextAsync())
        {
            db.MediaFiles.Add(new MediaFile { MediaVersionId = h.Files[421].VersionId, Path = extra, Size = 5, MTime = DateTimeOffset.UtcNow, PartNumber = 2 });
            await db.SaveChangesAsync(Ct);
        }
        var episode = await h.CandidateAsync("s2e1", CleanupScope.Episode);

        var movieResult = await h.RunAsync(movie, CleanupScope.Movie);
        var episodeResult = await h.RunAsync(episode, CleanupScope.Episode);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (movieResult.Succeeded, movieResult.FailedCode));
        Assert.Equal((false, CleanupErrors.ArrMismatch), (episodeResult.Succeeded, episodeResult.FailedCode));
        Assert.Empty(h.Writes());
        Assert.All(new[] { 311, 312, 421 }, id => Assert.True(File.Exists(h.Files[id].Path)));
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrMismatch), ((await h.CandidateRowAsync(movie)).State, (await h.CandidateRowAsync(movie)).LastError));
        Assert.Empty(await h.DutiesAsync());
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [InlineData(DatabaseKind.Sqlite, "800032")]
    [InlineData(DatabaseKind.Sqlite, "800099")]
    [InlineData(DatabaseKind.Postgres, "800032")]
    public async Task A_wrong_match_never_deletes(DatabaseKind kind, string tmdb)
    {
        // 800032 ist ein anderer Film (Distant Bells) mit eigener Datei, 800099 kennt Radarr gar nicht.
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres, movieTmdb: tmdb);
        var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);

        var plan = await h.Action.PrepareAsync(await h.ExecutionAsync(candidate, CleanupScope.Movie), Ct);
        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Equal(CleanupErrors.ArrMismatch, plan.FailedCode);
        Assert.Equal(CleanupErrors.ArrMismatch, result.FailedCode);
        Assert.Empty(h.Writes());
        Assert.Equal(3, h.Scenario.MovieFiles.Count);
        Assert.True(File.Exists(h.Files[311].Path));
    }

    /// <summary>Wirft an einer Stelle wie ein Absturz; davor oder danach die echte Aktion.</summary>
    private sealed class CrashingAction(ICleanupAction inner, Func<CleanupExecution, CleanupStepResult?, bool> crash) : ICleanupAction
    {
        public CleanupAction Action => inner.Action;

        public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => inner.CheckArmAsync(context, cancellationToken);

        public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => inner.PrepareAsync(execution, cancellationToken);

        public async Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
        {
            if (crash(execution, null))
                throw new IOException("power cut before the step");
            var result = await inner.ExecuteStepAsync(execution, plan, cancellationToken);
            if (crash(execution, result))
                throw new IOException("power cut before the commit");
            return result;
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_abort_after_the_deletes_resumes_at_the_unmonitor_and_the_open_duty_is_processed(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await AbortBeforeUnmonitorAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> AbortBeforeUnmonitorAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("s1e1", CleanupScope.Episode);
        var crashing = new CrashingAction(h.Action, (e, r) => r is null && e.Step == CleanupStep.FilesDeleted);

        await Assert.ThrowsAsync<IOException>(() => h.RunAsync(candidate, CleanupScope.Episode, crashing));

        var saved = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.FilesDeleted), (saved.State, saved.Step));
        var duty = Assert.Single(await h.DutiesAsync());
        Assert.Equal((h.SonarrId, ArrUnmonitorKind.Episode, candidate), (duty.ArrInstanceId, duty.Kind, duty.CandidateId));
        Assert.Equal(new ArrUnmonitorIds(SeriesId: 41, EpisodeIds: [4101]).Write(), duty.ArrIds);

        // Der nächste Lauf arbeitet zuerst die offenen Pflichten ab (ICleanupUnmonitors), dann setzt er den Kandidaten fort.
        var outcome = await h.Unmonitors.ProcessPendingAsync(Ct);
        Assert.Equal(new CleanupUnmonitorOutcome(1, 0, 0), outcome);
        Assert.Empty(await h.DutiesAsync());
        Assert.False((bool)h.Scenario.Episodes.Single(e => (int)e!["id"]! == 4101)!["monitored"]!);
        var audit = Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        Assert.Equal((candidate, (Guid?)h.Items["s1e1"]), (audit.CandidateId!.Value, audit.ItemId));
        Assert.Equal((h.SonarrId.ToString("D"), "Episode"), ((string?)JsonNode.Parse(audit.Detail)!["arrInstanceId"], (string?)JsonNode.Parse(audit.Detail)!["kind"]));

        var resumed = await h.RunAsync(candidate, CleanupScope.Episode);

        Assert.True(resumed.Succeeded, resumed.FailedCode);
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/411", "sonarr PUT /api/v3/episode/monitor"], h.Writes());
        Assert.Equal(CleanupCandidateState.Deleted, (await h.CandidateRowAsync(candidate)).State);
        Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        return [.. h.Arr.Log];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_abort_between_delete_and_commit_resumes_without_mismatch(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await CrashBeforeCommitAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> CrashBeforeCommitAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        // Re-Review R-H3: *arr hat 311 gelöscht, der Prozess stirbt vor dem Commit; FilesDeleted ist leer, keine Pflicht.
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);
        var crashing = new CrashingAction(h.Action, (_, r) => r is { Deleted.Count: > 0 });

        await Assert.ThrowsAsync<IOException>(() => h.RunAsync(candidate, CleanupScope.Movie, crashing));

        var saved = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupStep.FilesDeleting, "[]"), (saved.Step, saved.FilesDeleted));
        Assert.Empty(await h.DutiesAsync());
        Assert.False(File.Exists(h.Files[311].Path));

        var resumed = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.True(resumed.Succeeded, resumed.FailedCode);
        Assert.Equal(["radarr DELETE /api/v3/moviefile/311", "radarr DELETE /api/v3/moviefile/312", "radarr PUT /api/v3/movie/31?moveFiles=false"],
            h.Writes());
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Deleted, 4100000001L + 18200000002L), (row.State, row.Bytes));
        // 311 hat keine *arr-ID mehr (von uns gelöscht, nicht mehr gemeldet), 312 die aus dem Abgleich.
        Assert.Equal([(h.Files[311].FileId, (int?)null), (h.Files[312].FileId, 312)],
            CleanupFiles.Read(row.FilesDeleted).Select(f => (f.MediaFileId, f.ArrFileId)).OrderBy(f => f.ArrFileId ?? 0));
        Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        Assert.False((bool)h.Scenario.Movies.Single(m => (int)m!["id"]! == 31)!["monitored"]!);
        return [.. h.Arr.Log];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_404_on_a_verified_file_compares_again_and_stops_on_an_upgrade(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await UpgradeAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> UpgradeAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("s1e2", CleanupScope.Episode);
        // Zwischen Abgleich und DELETE hat Sonarr ein Upgrade geladen: neue ID, neuer Pfad, neue Größe; die alte ID antwortet 404.
        h.Scenario.Intercept = r =>
        {
            if (r.Method != HttpMethod.Delete || r.Path != "/api/v3/episodefile/412")
                return null;
            h.Scenario.Upgrade(412, FakeArrScenario.Fixture("sonarr-episodefile-upgrade.json").AsObject());
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };

        var result = await h.RunAsync(candidate, CleanupScope.Episode);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/412"], h.Writes());
        // Nach dem 404 wurde neu abgeglichen (Dateien noch einmal gelesen), nicht blind fortgesetzt.
        var delete = h.Arr.Log.ToList().FindIndex(r => r.Method == HttpMethod.Delete);
        Assert.Contains(h.Arr.Log.Skip(delete + 1), r => r.Path == "/api/v3/episodefile" && r.Query == "?seriesId=41");
        Assert.True(File.Exists(h.Scenario.Local((string?)FakeArrScenario.Fixture("sonarr-episodefile-upgrade.json")["path"])));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, "[]"), (row.State, row.FilesDeleted));
        return [.. h.Arr.Log];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_404_with_the_same_file_under_a_new_id_deletes_the_new_id(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("s1e2", CleanupScope.Episode);
        // Neu importiert ohne Änderung an Pfad und Größe: nur die ID ist neu.
        h.Scenario.Intercept = r =>
        {
            if (r.Method != HttpMethod.Delete || r.Path != "/api/v3/episodefile/412")
                return null;
            var same = h.Scenario.EpisodeFiles.Single(f => (int)f!["id"]! == 412)!.DeepClone().AsObject();
            same["id"] = 414;
            h.Scenario.Upgrade(412, same);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };

        var result = await h.RunAsync(candidate, CleanupScope.Episode);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/412", "sonarr DELETE /api/v3/episodefile/414", "sonarr PUT /api/v3/episode/monitor"], h.Writes());
        Assert.Equal([414], CleanupFiles.Read((await h.CandidateRowAsync(candidate)).FilesDeleted).Select(f => f.ArrFileId ?? 0));
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task RemoveEntryAfterDelete_removes_the_movie_only_after_all_files_and_never_with_files(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await RemoveEntryAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> RemoveEntryAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await h.SetRemoveEntryAsync(h.RadarrId);
        await h.SetRemoveEntryAsync(h.SonarrId);
        var movie = await h.CandidateAsync("movie", CleanupScope.Movie);
        var show = await h.CandidateAsync("show", CleanupScope.Show);

        var movieResult = await h.RunAsync(movie, CleanupScope.Movie);
        var showResult = await h.RunAsync(show, CleanupScope.Show);

        Assert.True(movieResult.Succeeded, movieResult.FailedCode);
        Assert.True(showResult.Succeeded, showResult.FailedCode);
        Assert.Equal(
        [
            "radarr DELETE /api/v3/moviefile/311", "radarr DELETE /api/v3/moviefile/312", "radarr PUT /api/v3/movie/31?moveFiles=false",
            "radarr DELETE /api/v3/movie/31?deleteFiles=false&addImportExclusion=true",
            "sonarr DELETE /api/v3/episodefile/411", "sonarr DELETE /api/v3/episodefile/412", "sonarr DELETE /api/v3/episodefile/421",
            "sonarr PUT /api/v3/series/41?moveFiles=false", "sonarr DELETE /api/v3/series/41?deleteFiles=false&addImportListExclusion=true",
        ], h.Writes());
        Assert.Equal(CleanupStep.Done, (await h.CandidateRowAsync(movie)).Step);
        Assert.DoesNotContain(h.Scenario.Movies, m => (int)m!["id"]! == 31);
        return [.. h.Arr.Log];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task RemoveEntryAfterDelete_keeps_the_entry_while_arr_still_reports_a_file(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await h.SetRemoveEntryAsync(h.RadarrId);
        var movie = await h.CandidateAsync("movie", CleanupScope.Movie);
        // Nach dem Unmonitor taucht eine neue Datei auf (z. B. ein laufender Download): kein Entfernen, die Datei bliebe sonst verwaist.
        h.Scenario.Intercept = r =>
        {
            if (r.Method == HttpMethod.Put && r.Path == "/api/v3/movie/31")
                h.Scenario.MovieFiles.Add(new JsonObject { ["id"] = 313, ["movieId"] = 31, ["path"] = "/movies/Paper Lanterns (2020)/new.mkv", ["size"] = 1 });
            return null;
        };

        var result = await h.RunAsync(movie, CleanupScope.Movie);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.DoesNotContain(h.Writes(), w => w.StartsWith("radarr DELETE /api/v3/movie/", StringComparison.Ordinal));
        Assert.Contains(h.Scenario.Movies, m => (int)m!["id"]! == 31);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unreachable_or_rejecting_arr_fails_with_arr_unavailable_and_touches_no_file(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var movie = await h.CandidateAsync("movie", CleanupScope.Movie);
        h.Arr.Down = true;

        var plan = await h.Action.PrepareAsync(await h.ExecutionAsync(movie, CleanupScope.Movie), Ct);
        var result = await h.RunAsync(movie, CleanupScope.Movie);

        Assert.Equal(CleanupErrors.ArrUnavailable, plan.FailedCode);
        Assert.Equal((false, CleanupErrors.ArrUnavailable), (result.Succeeded, result.FailedCode));
        Assert.True(File.Exists(h.Files[311].Path));
        Assert.True(File.Exists(h.Files[312].Path));

        // 401 beim Unmonitor nach dem Löschen: Abbruch mit arr_unavailable, die Pflicht bleibt für den nächsten Lauf.
        h.Arr.Down = false;
        var episode = await h.CandidateAsync("s1e1", CleanupScope.Episode);
        h.Scenario.Intercept = r => r.Path == "/api/v3/episode/monitor" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;

        var unmonitor = await h.RunAsync(episode, CleanupScope.Episode);

        Assert.Equal((false, CleanupErrors.ArrUnavailable), (unmonitor.Succeeded, unmonitor.FailedCode));
        var row = await h.CandidateRowAsync(episode);
        Assert.Equal((CleanupCandidateState.Failed, CleanupStep.FilesDeleted), (row.State, row.Step));
        Assert.Equal(episode, Assert.Single(await h.DutiesAsync()).CandidateId);
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/411", "sonarr PUT /api/v3/episode/monitor"], h.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Version_scope_deletes_only_its_file_and_then_unmonitors_the_movie(DatabaseKind kind) =>
        ArrD20.AssertNeverDeletesEntriesWithFiles(await VersionAsync(kind, postgres));

    private static async Task<IReadOnlyList<ArrRequest>> VersionAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await h.SetRemoveEntryAsync(h.RadarrId);
        var candidate = await h.CandidateAsync("movie", CleanupScope.MediaVersion, h.Files[312].VersionId);

        var plan = await h.Action.PrepareAsync(await h.ExecutionAsync(candidate, CleanupScope.MediaVersion), Ct);
        var result = await h.RunAsync(candidate, CleanupScope.MediaVersion);

        Assert.Equal([(h.Files[312].FileId, (int?)312)], plan.Files.Select(f => (f.MediaFileId, f.ArrFileId)));
        Assert.Equal(18200000002L, plan.Bytes);
        Assert.True(result.Succeeded, result.FailedCode);
        // Kein Entfernen des Eintrags bei einer Version.
        Assert.Equal(["radarr DELETE /api/v3/moviefile/312", "radarr PUT /api/v3/movie/31?moveFiles=false"], h.Writes());
        Assert.True(File.Exists(h.Files[311].Path));
        Assert.False(File.Exists(h.Files[312].Path));
        Assert.Equal(ArrUnmonitorKind.Movie.ToString(), (string?)JsonNode.Parse(Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored)).Detail)!["kind"]);
        return [.. h.Arr.Log];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_duties_count_failures_raise_a_notice_after_three_and_survive_their_candidate(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await using (var db = await h.Host.ContextAsync())
        {
            // Pflicht ohne Kandidat (Kandidat hart gelöscht) und eine mit Film, dessen PUT scheitert.
            db.ArrUnmonitorPending.AddRange(
                new ArrUnmonitorPending { ArrInstanceId = h.SonarrId, Kind = ArrUnmonitorKind.Season, ArrIds = new ArrUnmonitorIds(SeriesId: 41, SeasonNumber: 2, EpisodeIds: [4201, 4202]).Write(), CreatedAt = DateTimeOffset.UtcNow },
                new ArrUnmonitorPending { ArrInstanceId = h.RadarrId, Kind = ArrUnmonitorKind.Movie, ArrIds = new ArrUnmonitorIds(MovieId: 31).Write(), CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1) });
            await db.SaveChangesAsync(Ct);
        }
        h.Scenario.Intercept = r => r.App == "radarr" && r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;

        Assert.Equal(new CleanupUnmonitorOutcome(1, 1, 1), await h.Unmonitors.ProcessPendingAsync(Ct));
        Assert.Equal(new CleanupUnmonitorOutcome(0, 1, 1), await h.Unmonitors.ProcessPendingAsync(Ct));
        await using (var db = await h.Host.ContextAsync())
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.UnmonitorPending, Ct));
        Assert.Equal(new CleanupUnmonitorOutcome(0, 1, 1), await h.Unmonitors.ProcessPendingAsync(Ct));

        var open = Assert.Single(await h.DutiesAsync());
        Assert.Equal((h.RadarrId, 3, "arr.bad_response"), (open.ArrInstanceId, open.Attempts, open.LastError));
        await using (var db = await h.Host.ContextAsync())
        {
            var notice = await db.AdminNotices.SingleAsync(n => n.Code == CleanupErrors.UnmonitorPending, Ct);
            Assert.Equal(h.RadarrId.ToString("D"), notice.Scope);
        }
        var season = h.Scenario.Series[0]!["seasons"]!.AsArray();
        Assert.Equal([true, false], season.Select(s => (bool)s!["monitored"]!));
        Assert.All(h.Scenario.Episodes.Where(e => (int)e!["seasonNumber"]! == 2), e => Assert.False((bool)e!["monitored"]!));
        var audit = Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        Assert.Equal(((Guid?)null, (Guid?)null, "Season"), (audit.CandidateId, audit.ItemId, (string?)JsonNode.Parse(audit.Detail)!["kind"]));
    }

    [Fact]
    public async Task Exit_criterion_no_scenario_ever_deletes_an_entry_with_its_files()
    {
        // Ausstiegskriterium M4: alle Szenarien mit Schreibzugriffen in einem Protokoll.
        var log = new List<ArrRequest>();
        log.AddRange(await SeasonAsync(DatabaseKind.Sqlite, postgres));
        log.AddRange(await AbortBeforeUnmonitorAsync(DatabaseKind.Sqlite, postgres));
        log.AddRange(await CrashBeforeCommitAsync(DatabaseKind.Sqlite, postgres));
        log.AddRange(await UpgradeAsync(DatabaseKind.Sqlite, postgres));
        log.AddRange(await RemoveEntryAsync(DatabaseKind.Sqlite, postgres));
        log.AddRange(await VersionAsync(DatabaseKind.Sqlite, postgres));

        ArrD20.AssertNeverDeletesEntriesWithFiles(log);
        // Nicht leer geprüft: Einträge wurden entfernt, Dateien einzeln gelöscht.
        Assert.Equal(2, log.Count(r => r.Method == HttpMethod.Delete && r.Path is "/api/v3/movie/31" or "/api/v3/series/41"));
        Assert.Contains(log, r => r.Method == HttpMethod.Delete && r.Path.StartsWith("/api/v3/episodefile/", StringComparison.Ordinal));
        Assert.Contains(log, r => r.Method == HttpMethod.Delete && r.Path.StartsWith("/api/v3/moviefile/", StringComparison.Ordinal));
    }

    [Fact]
    public void The_D20_check_catches_a_delete_with_files()
    {
        // Gegenprobe, damit die Prüfung oben nicht stumm durchläuft.
        Assert.ThrowsAny<Exception>(() => ArrD20.AssertNeverDeletesEntriesWithFiles(
            [new ArrRequest("radarr", HttpMethod.Delete, "/api/v3/movie/31", "?deleteFiles=true&addImportExclusion=true", null)]));
        Assert.ThrowsAny<Exception>(() => ArrD20.AssertNeverDeletesEntriesWithFiles(
            [new ArrRequest("sonarr", HttpMethod.Delete, "/api/v3/series/41", "", null)]));
        Assert.ThrowsAny<Exception>(() => ArrD20.AssertNeverDeletesEntriesWithFiles(
            [new ArrRequest("sonarr", HttpMethod.Put, "/api/v3/series/41", "?moveFiles=true", "{}")]));
        ArrD20.AssertNeverDeletesEntriesWithFiles(
            [new ArrRequest("sonarr", HttpMethod.Delete, "/api/v3/series/41", "?deleteFiles=false&addImportListExclusion=true", null)]);
    }
}
