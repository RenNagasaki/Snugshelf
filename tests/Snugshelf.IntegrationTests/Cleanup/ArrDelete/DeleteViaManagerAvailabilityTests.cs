using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// The deletion through media managers when a manager is missing or a stored action is foreign (plan
/// <c>m8-ext-requests-managers</c> decisions 10 and 11), over the *arr fixtures: a manager row of an addon that is not
/// loaded holds every deletion back retryably and its duties are skipped without an attempt; an action kind the manager
/// does not declare fails with <c>cleanup.arr_mismatch</c>.
/// </summary>
public sealed class DeleteViaManagerAvailabilityTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> UnavailableManagerRowAsync(ArrDeleteHost h)
    {
        var row = new ExternalService
        {
            AddonId = "org.example.gone", Kind = "vault", Name = "Vault", BaseUrl = "http://vault.test", SecretEncrypted = "",
            Points = "media-manager", CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = await h.Host.ContextAsync();
        db.ExternalServices.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Duties_of_an_unavailable_manager_are_skipped_and_an_undeclared_action_kind_counts_as_a_mismatch(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var gone = await UnavailableManagerRowAsync(h);
        await using (var db = await h.Host.ContextAsync())
        {
            db.ExternalPendingActions.AddRange(
                new ExternalPendingAction { ServiceId = h.RadarrId, ActionKind = "unmonitor-trailer", Payload = """{"movieId":31}""", CreatedAt = DateTimeOffset.UtcNow },
                new ExternalPendingAction { ServiceId = gone, ActionKind = "forget", Payload = "{}", CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1) });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(new CleanupUnmonitorOutcome(0, 1, 2), await h.Unmonitors.ProcessPendingAsync(Ct));

        var duties = (await h.DutiesAsync()).ToDictionary(d => d.ServiceId);
        Assert.Equal((1, CleanupErrors.ArrMismatch), (duties[h.RadarrId].Attempts, duties[h.RadarrId].LastError));
        Assert.Equal((0, (string?)null), (duties[gone].Attempts, duties[gone].LastError));
        Assert.Empty(h.Writes());
        Assert.Empty(await h.AuditAsync(CleanupAuditAction.Unmonitored));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_manager_row_without_its_manager_fails_the_step_retryably_before_anything_is_deleted(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await UnavailableManagerRowAsync(h);
        var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);

        var result = await h.RunAsync(candidate, CleanupScope.Movie);

        Assert.Equal((false, CleanupErrors.ArrUnavailable), (result.Succeeded, result.FailedCode));
        Assert.Empty(h.Writes());
        Assert.True(File.Exists(h.Files[311].Path));
        Assert.True(File.Exists(h.Files[312].Path));
        Assert.Equal(CleanupCandidateState.Failed, (await h.CandidateRowAsync(candidate)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_recorded_without_its_entry_key_fails_the_entry_removal_as_a_mismatch_whatever_the_settings(DatabaseKind kind)
    {
        foreach (var removeEntry in new[] { true, false })
        {
            await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
            if (removeEntry)
                await h.SetRemoveEntryAsync(h.RadarrId);
            var candidate = await h.CandidateAsync("movie", CleanupScope.Movie);
            var (fileId, _, path) = h.Files[311];
            await using (var db = await h.Host.ContextAsync())
            {
                var row = await db.CleanupCandidates.SingleAsync(c => c.Id == candidate, Ct);
                row.Step = CleanupStep.Unmonitored;
                row.FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(fileId, path, 1, "311", h.RadarrId)]);
                await db.SaveChangesAsync(Ct);
            }
            h.Scenario.MovieFiles.Clear();

            var result = await h.RunAsync(candidate, CleanupScope.Movie);

            // The contract has no lookup by external ids and the core cannot read the service's settings: the admin checks by hand.
            Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
            Assert.Empty(h.Writes());
            var failed = await h.CandidateRowAsync(candidate);
            Assert.Equal((CleanupCandidateState.Failed, CleanupStep.Unmonitored, CleanupErrors.ArrMismatch), (failed.State, failed.Step, failed.LastError));
        }
    }
}
