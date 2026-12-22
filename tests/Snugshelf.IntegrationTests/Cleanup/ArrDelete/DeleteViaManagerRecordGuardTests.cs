using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// The guards around <c>FilesDeleted</c> of a deletion through media managers (plan <c>m8-ext-requests-managers</c>, work
/// package acceptance criterion 6, audit finding F1): an element with the *arr keys from before <c>ManagerEntryKeys</c> fails
/// the candidate and is never rewritten, and a record that would grow past
/// <see cref="CleanupCandidate.MaxFilesDeletedLength"/> stops the step before anything is deleted.
/// </summary>
public sealed class DeleteViaManagerRecordGuardTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// File 311 as an older version recorded it; <paramref name="withCurrentKeys"/> adds valid current keys next to the old
    /// names, so only the legacy flag (not a missing service) can tell the element apart.
    /// </summary>
    private static string LegacyRecord(ArrDeleteHost h, bool withCurrentKeys = false)
    {
        var current = withCurrentKeys ? $",\"fileKey\":\"311\",\"serviceId\":\"{h.RadarrId}\",\"entryKey\":\"31\"" : "";
        return $$"""[{"mediaFileId":"{{h.Files[311].FileId}}","path":{{System.Text.Json.JsonSerializer.Serialize(h.Files[311].Path)}},"size":4100000001{{current}},"arrFileId":311,"arrEntryId":31,"instanceId":"{{h.RadarrId}}"}]""";
    }

    private static async Task SetRecordAsync(ArrDeleteHost h, Guid candidate, CleanupStep step, string filesDeleted)
    {
        await using var db = await h.Host.ContextAsync();
        var row = await db.CleanupCandidates.SingleAsync(c => c.Id == candidate, Ct);
        row.Step = step;
        row.FilesDeleted = filesDeleted;
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_recorded_with_the_keys_of_an_older_version_fails_every_later_step_as_a_mismatch(DatabaseKind kind)
    {
        foreach (var withCurrentKeys in new[] { false, true })
            await LegacyFailsAsync(kind, withCurrentKeys);
    }

    private async Task LegacyFailsAsync(DatabaseKind kind, bool withCurrentKeys)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);
        var legacy = LegacyRecord(h, withCurrentKeys);
        Assert.Equal((true, withCurrentKeys ? h.RadarrId : null), (CleanupFiles.Read(legacy)[0].LegacyKeys, CleanupFiles.Read(legacy)[0].ServiceId));
        await SetRecordAsync(h, candidate, CleanupStep.FilesDeleting, legacy);
        File.Delete(h.Files[311].Path);

        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Empty(h.Writes());
        Assert.True(File.Exists(h.Files[312].Path));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupStep.FilesDeleting, CleanupErrors.ArrMismatch, legacy),
            (row.State, row.Step, row.LastError, row.FilesDeleted));
        Assert.Empty(await h.DutiesAsync());

        // The step itself refuses too, also where no plan is compared any more (unmonitor, entry removal).
        var execution = await h.ExecutionAsync(candidate, CleanupScope.Movie);
        foreach (var step in new[] { CleanupStep.FilesDeleting, CleanupStep.FilesDeleted, CleanupStep.Unmonitored })
        {
            var stepResult = await h.Action.ExecuteStepAsync(execution with { Step = step }, new CleanupPlan([], 0), Ct);
            Assert.Equal((CleanupErrors.ArrMismatch, 0), (stepResult.FailedCode, stepResult.Deleted.Count));
        }
        Assert.Empty(h.Writes());
        Assert.True(File.Exists(h.Files[312].Path));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recording_refuses_to_rewrite_a_row_with_a_legacy_element_or_to_add_one(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var removals = h.Host.Host.Services.GetRequiredService<ICleanupFileRemovals>();
        var legacyRow = await h.CandidateAsync("movie", CleanupScope.Movie);
        var legacy = LegacyRecord(h);
        await SetRecordAsync(h, legacyRow, CleanupStep.FilesDeleting, legacy);
        var cleanRow = await h.CandidateAsync("s1e1", CleanupScope.Episode);
        await SetRecordAsync(h, cleanRow, CleanupStep.FilesDeleting, "[]");
        var before = (await h.CandidateRowAsync(legacyRow)).ChangedAt;
        var later = before.AddHours(1);
        var (fileId, _, path) = h.Files[312];
        var current = new CleanupDeletedFile(fileId, path, 18200000002, "312", h.RadarrId, "31");
        var legacyFile = new CleanupDeletedFile(h.Files[411].FileId, h.Files[411].Path, 1500000011) { LegacyKeys = true };

        foreach (var (candidate, file, service) in new[] { (legacyRow, current, h.RadarrId), (cleanRow, legacyFile, h.SonarrId) })
        {
            await using var db = await h.Host.ContextAsync();
            var duty = new ExternalPendingAction { ServiceId = service, ActionKind = "unmonitor-movie", Payload = "{}" };
            await Assert.ThrowsAsync<InvalidOperationException>(() => removals.RecordAsync(db, candidate, [file], [duty], later, Ct));
            await db.SaveChangesAsync(Ct);
        }

        var legacyAfter = await h.CandidateRowAsync(legacyRow);
        Assert.Equal((legacy, before), (legacyAfter.FilesDeleted, legacyAfter.ChangedAt));
        Assert.Equal("[]", (await h.CandidateRowAsync(cleanRow)).FilesDeleted);
        Assert.Empty(await h.DutiesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_record_that_would_exceed_its_length_fails_before_the_first_file_is_deleted(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);
        // A file of an earlier step that left almost no room: the next file would no longer fit the column.
        var earlier = new CleanupDeletedFile(Guid.NewGuid(), Path.Combine(h.Movies, "gone", "old.mkv"), 1, "309", h.RadarrId, "31");
        var stored = CleanupCandidate.MaxFilesDeletedLength - 50;
        earlier = earlier with { Path = earlier.Path + new string('p', stored - CleanupFiles.Write([earlier]).Length) };
        var record = CleanupFiles.Write([earlier]);
        Assert.Equal(stored, record.Length);
        await SetRecordAsync(h, candidate, CleanupStep.FilesDeleting, record);

        var plan = await h.Action.PrepareAsync(await h.ExecutionAsync(candidate, CleanupScope.Movie), Ct);
        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Null(plan.FailedCode);
        Assert.Equal(new[] { h.Files[311].FileId, h.Files[312].FileId }.Order(), plan.Files.Select(f => f.MediaFileId).Order());
        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Empty(h.Writes());
        Assert.Equal(3, h.Scenario.MovieFiles.Count);
        Assert.True(File.Exists(h.Files[311].Path));
        Assert.True(File.Exists(h.Files[312].Path));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupStep.FilesDeleting, CleanupErrors.ArrMismatch, record),
            (row.State, row.Step, row.LastError, row.FilesDeleted));
        Assert.Empty(await h.DutiesAsync());
    }
}
