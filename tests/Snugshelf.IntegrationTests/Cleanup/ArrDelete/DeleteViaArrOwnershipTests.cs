using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.DeleteViaManager;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// <c>DeleteViaArr</c> and <c>inArrMonitored</c> by owner (D145) over the shared-folder fixtures: Radarr and Radarr 4K share
/// <c>Dune (2021)</c> (1080p file 511 in Radarr movie 51, monitored; 2160p file 611 in Radarr 4K movie 61, not monitored),
/// Sonarr and Sonarr 4K share <c>One Piece</c> (season 1 files 711/712 in series 71, season 2 files 821/822 in series 81).
/// Every deletion test asserts the requests with their host.
/// </summary>
public sealed class DeleteViaArrOwnershipTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<(Guid MediaFileId, int? ArrFileId, Guid? InstanceId, int? EntryId)> Deleted(CleanupCandidate row) =>
        [.. CleanupFiles.Read(row.FilesDeleted).Select(f => (f.MediaFileId, Num(f.FileKey), f.ServiceId, Num(f.EntryKey))).OrderBy(f => f.Item2)];

    private static int? Num(string? key) => key is null ? null : int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The <paramref name="snapshot"/> first requests, which ask the instances at once, by host and per host in their order; the
    /// rest as it came.
    /// </summary>
    private static List<string> ByInstance(int snapshot, IReadOnlyList<string> requests) =>
        [.. requests.Take(snapshot).OrderBy(r => r.Split(' ', '/')[1], StringComparer.Ordinal), .. requests.Skip(snapshot)];

    private static string? Instance(CleanupAuditEntry audit) => (string?)JsonNode.Parse(audit.Detail)!["arrInstanceId"];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_version_in_a_shared_folder_is_deleted_and_unmonitored_only_through_its_owner(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        var candidate = await h.CandidateAsync("dune", CleanupScope.MediaVersion, h.Files[611].VersionId);

        var result = await h.RunAsync(candidate, CleanupScope.MediaVersion);

        Assert.True(result.Succeeded, result.FailedCode);
        // One snapshot (one bulk call per instance), then only the owning instance: verify, re-check, delete, unmonitor.
        Assert.Equal(
        [
            "GET radarr.test/api/v3/movie", "GET radarr4k.test/api/v3/movie",
            "GET radarr4k.test/api/v3/moviefile?movieId=61", "GET radarr4k.test/api/v3/moviefile?movieId=61",
            "DELETE radarr4k.test/api/v3/moviefile/611",
            "GET radarr4k.test/api/v3/movie/61", "PUT radarr4k.test/api/v3/movie/61?moveFiles=false",
        ], ByInstance(2, h.Requests()));
        Assert.True(File.Exists(h.Files[511].Path));
        Assert.False(File.Exists(h.Files[611].Path));
        Assert.Single(h.Of("radarr.test").MovieFiles);
        Assert.True((bool)h.Of("radarr.test").Movies[0]!["monitored"]!);
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, 31000000061L), (row.State, row.Step, row.Bytes));
        Assert.Equal([(h.Files[611].FileId, (int?)611, (Guid?)h.Radarr4KId, (int?)61)], Deleted(row));
        Assert.Equal(h.Radarr4KId.ToString("D"), Instance(Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored))));
        Assert.Empty(await h.DutiesAsync());
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task InArrMonitored_follows_the_owner_of_each_version(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        async Task<Dictionary<Guid, bool>> MatchedAsync(bool monitored)
        {
            var conditions = And(Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, monitored));
            var rule = new CleanupRule
            {
                Name = "r", NameKey = "R", Scope = CleanupScope.MediaVersion, Action = CleanupAction.NotifyOnly, Conditions = CleanupConditions.Write(conditions),
            };
            var evaluated = await h.Host.Matcher().EvaluateAsync(new CleanupRuleShape(rule, conditions, [h.MovieLibrary], []), null, _ => true, Ct);
            return evaluated.ToDictionary(e => e.Unit.Version!.Id, e => e.Verdict.Matched);
        }

        var notMonitored = await MatchedAsync(false);
        var monitored = await MatchedAsync(true);

        Assert.Equal(new Dictionary<Guid, bool> { [h.Files[511].VersionId] = false, [h.Files[611].VersionId] = true }, notMonitored);
        Assert.Equal(new Dictionary<Guid, bool> { [h.Files[511].VersionId] = true, [h.Files[611].VersionId] = false }, monitored);
        // Per evaluation one bulk call per instance (ownership and monitored state); never a call per movie.
        Assert.Equal(
            [("GET radarr.test/api/v3/movie", 2), ("GET radarr4k.test/api/v3/movie", 2)],
            h.Requests().GroupBy(r => r).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_merged_movie_is_deleted_in_both_instances_and_a_restart_after_one_removal_finishes_only_the_other(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        await h.SetRemoveEntryAsync(h.RadarrId);
        await h.SetRemoveEntryAsync(h.Radarr4KId);
        var candidate = await h.CandidateAsync("dune", CleanupScope.Movie);
        // Only the end of the caller leaves a call into an addon; the guard turns a throw into an outage.
        using var server = new CancellationTokenSource();
        var crash = true;
        h.Of("radarr4k.test").Intercept = r =>
        {
            if (crash && r.Method == HttpMethod.Delete && r.Path == "/api/v3/movie/61")
            {
                server.Cancel();
                throw new OperationCanceledException(server.Token);
            }
            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunAsync(candidate, CleanupScope.Movie, cancellationToken: server.Token));

        Assert.Equal(
        [
            "DELETE radarr.test/api/v3/moviefile/511", "DELETE radarr4k.test/api/v3/moviefile/611",
            "PUT radarr.test/api/v3/movie/51?moveFiles=false", "PUT radarr4k.test/api/v3/movie/61?moveFiles=false",
            "DELETE radarr.test/api/v3/movie/51?deleteFiles=false&addImportExclusion=true",
            "DELETE radarr4k.test/api/v3/movie/61?deleteFiles=false&addImportExclusion=true",
        ], h.WritesWithHost());
        var saved = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.Unmonitored), (saved.State, saved.Step));
        Assert.Equal(
            [(h.Files[511].FileId, (int?)511, (Guid?)h.RadarrId, (int?)51), (h.Files[611].FileId, 611, h.Radarr4KId, 61)],
            Deleted(saved));
        Assert.Empty(await h.DutiesAsync());
        Assert.Equal(new[] { h.RadarrId, h.Radarr4KId }.Select(i => i.ToString("D")).Order(StringComparer.Ordinal),
            (await h.AuditAsync(CleanupAuditAction.Unmonitored)).Select(Instance).Order(StringComparer.Ordinal));
        Assert.Empty(h.Of("radarr.test").Movies);
        Assert.Single(h.Of("radarr4k.test").Movies);

        crash = false;
        h.Arr.Log.Clear();
        var resumed = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.True(resumed.Succeeded, resumed.FailedCode);
        // Radarr's entry is gone (GET 404): no second DELETE there; Radarr 4K checks its files, then removes its entry.
        Assert.Equal(
        [
            "GET radarr.test/api/v3/movie/51", "GET radarr4k.test/api/v3/movie/61", "GET radarr4k.test/api/v3/moviefile?movieId=61",
            "DELETE radarr4k.test/api/v3/movie/61?deleteFiles=false&addImportExclusion=true",
        ], h.Requests());
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done), ((await h.CandidateRowAsync(candidate)).State, (await h.CandidateRowAsync(candidate)).Step));
        Assert.Empty(h.Of("radarr4k.test").Movies);
        Assert.False(File.Exists(h.Files[511].Path));
        Assert.False(File.Exists(h.Files[611].Path));
        Assert.Equal(2, (await h.AuditAsync(CleanupAuditAction.Unmonitored)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_series_in_two_instances_ends_deleted_when_only_one_unmonitor_fails_and_keeps_exactly_that_duty(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        var candidate = await h.CandidateAsync("onepiece", CleanupScope.Show);
        h.Of("sonarr4k.test").Intercept = r =>
            r.Method == HttpMethod.Put && r.Path == "/api/v3/series/81" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;

        var result = await h.RunAsync(candidate, CleanupScope.Show);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Equal(
        [
            "DELETE sonarr.test/api/v3/episodefile/711", "DELETE sonarr.test/api/v3/episodefile/712",
            "DELETE sonarr4k.test/api/v3/episodefile/821", "DELETE sonarr4k.test/api/v3/episodefile/822",
            "PUT sonarr.test/api/v3/series/71?moveFiles=false", "PUT sonarr4k.test/api/v3/series/81?moveFiles=false",
        ], h.WritesWithHost());
        // Snapshot with the tie's episode files once per instance, the plan per instance, then each delete re-checks only its instance.
        Assert.Equal(
        [
            "GET sonarr.test/api/v3/series", "GET sonarr.test/api/v3/episodefile?seriesId=71",
            "GET sonarr4k.test/api/v3/series", "GET sonarr4k.test/api/v3/episodefile?seriesId=81",
            "GET sonarr.test/api/v3/episodefile?seriesId=71", "GET sonarr4k.test/api/v3/episodefile?seriesId=81",
            "GET sonarr.test/api/v3/episodefile?seriesId=71", "DELETE sonarr.test/api/v3/episodefile/711",
            "GET sonarr.test/api/v3/episodefile?seriesId=71", "DELETE sonarr.test/api/v3/episodefile/712",
            "GET sonarr4k.test/api/v3/episodefile?seriesId=81", "DELETE sonarr4k.test/api/v3/episodefile/821",
            "GET sonarr4k.test/api/v3/episodefile?seriesId=81", "DELETE sonarr4k.test/api/v3/episodefile/822",
            "GET sonarr.test/api/v3/series/71", "PUT sonarr.test/api/v3/series/71?moveFiles=false",
            "GET sonarr4k.test/api/v3/series/81", "PUT sonarr4k.test/api/v3/series/81?moveFiles=false",
        ], ByInstance(4, h.Requests()));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, (string?)null), (row.State, row.Step, row.LastError));
        Assert.Equal(
        [
            (h.Files[711].FileId, (int?)711, (Guid?)h.SonarrId, (int?)71), (h.Files[712].FileId, 712, h.SonarrId, 71),
            (h.Files[821].FileId, 821, h.Sonarr4KId, 81), (h.Files[822].FileId, 822, h.Sonarr4KId, 81),
        ], Deleted(row));
        var open = Assert.Single(await h.DutiesAsync());
        Assert.Equal((h.Sonarr4KId, ArrRows.UnmonitorSeries, """{"seriesId":81}"""), (open.ServiceId, open.ActionKind, open.Payload));
        var audit = Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        Assert.Equal((h.SonarrId.ToString("D"), "Series"), (Instance(audit), (string?)JsonNode.Parse(audit.Detail)!["kind"]));
        Assert.False((bool)h.Of("sonarr.test").Series[0]!["monitored"]!);
        Assert.True((bool)h.Of("sonarr4k.test").Series[0]!["monitored"]!);

        // The next run's processor finishes Sonarr 4K.
        h.Of("sonarr4k.test").Intercept = null;
        Assert.Equal(new CleanupUnmonitorOutcome(1, 0, 0), await h.Unmonitors.ProcessPendingAsync(Ct));
        Assert.False((bool)h.Of("sonarr4k.test").Series[0]!["monitored"]!);
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unreachable_instance_of_the_kind_stops_a_deletion_another_instance_owns_without_any_delete(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        var candidate = await h.CandidateAsync("dune", CleanupScope.MediaVersion, h.Files[511].VersionId);
        h.Arr.DownHosts["radarr4k.test"] = true;

        var result = await h.RunAsync(candidate, CleanupScope.MediaVersion);

        // 511 is Radarr's by an exact file match, but the snapshot is incomplete: never act on it (D145).
        Assert.Equal((false, CleanupErrors.ArrUnavailable), (result.Succeeded, result.FailedCode));
        Assert.Equal(["GET radarr.test/api/v3/movie", "GET radarr4k.test/api/v3/movie"], ByInstance(2, h.Requests()));
        Assert.DoesNotContain(h.Arr.Log, r => r.Method == HttpMethod.Delete);
        Assert.True(File.Exists(h.Files[511].Path));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, "[]"), (row.State, row.LastError, row.FilesDeleted));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_file_without_its_instance_fails_the_candidate_as_mismatch_without_any_request(DatabaseKind kind)
    {
        // A FilesDeleted row the upgrade could not rewrite (too long): the owner of the deleted file is unknown, the admin
        // finishes the candidate in *arr by hand.
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        var candidate = await h.CandidateAsync("dune", CleanupScope.Movie);
        await using (var db = await h.Host.ContextAsync())
        {
            var row = await db.CleanupCandidates.SingleAsync(c => c.Id == candidate, Ct);
            row.Step = CleanupStep.FilesDeleted;
            row.FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(h.Files[511].FileId, h.Files[511].Path, 6100000051, "511")]);
            await db.SaveChangesAsync(Ct);
        }

        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Empty(h.Arr.Log);
        var failed = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrMismatch), (failed.State, failed.LastError));
        Assert.Equal(candidate, Assert.Single(await h.AuditAsync(CleanupAuditAction.Failed)).CandidateId);
    }
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_file_with_a_key_name_of_an_older_version_fails_the_candidate_as_mismatch_without_any_request(DatabaseKind kind)
    {
        // The element carries the new keys and an old name in another casing: the old name alone makes its keys unknown.
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres);
        var candidate = await h.CandidateAsync("dune", CleanupScope.Movie);
        var stored = new JsonArray(new JsonObject
        {
            ["mediaFileId"] = h.Files[511].FileId.ToString("D"), ["path"] = h.Files[511].Path, ["size"] = 6100000051L, ["fileKey"] = "511",
            ["serviceId"] = h.RadarrId.ToString("D"), ["entryKey"] = "51", ["ArrFileID"] = 511,
        }).ToJsonString();
        await using (var db = await h.Host.ContextAsync())
        {
            var row = await db.CleanupCandidates.SingleAsync(c => c.Id == candidate, Ct);
            row.Step = CleanupStep.FilesDeleted;
            row.FilesDeleted = stored;
            await db.SaveChangesAsync(Ct);
        }

        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Empty(h.Arr.Log);
        var failed = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrMismatch, stored), (failed.State, failed.LastError, failed.FilesDeleted));
    }
}
