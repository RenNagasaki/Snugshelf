using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr.Recorded;

/// <summary>
/// The recorded request sequences (<see cref="ArrRecording"/>) of a deletion through the media managers per scope: file
/// deletes, the unmonitor of the scope and the entry removal, on one instance per kind and on two that share a folder.
/// </summary>
public sealed class ArrRecordedDeleteTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RecordAsync(ArrDeleteHost host, string recording, string item, CleanupScope scope, params Guid[] removeEntryOn)
    {
        foreach (var service in removeEntryOn)
            await RemoveEntryAfterDeleteAsync(host, service);
        var candidate = await host.CandidateAsync(item, scope);
        host.Arr.Log.Clear();

        var result = await host.RunAsync(candidate, scope);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Empty(await host.DutiesAsync());
        await ArrRecording.AssertAsync(recording, host.Arr.Log, Ct);
    }

    private static async Task RemoveEntryAfterDeleteAsync(ArrDeleteHost host, Guid serviceId)
    {
        await using var db = await host.Host.ContextAsync();
        var row = await db.ExternalServices.SingleAsync(s => s.Id == serviceId, Ct);
        row.Settings = ArrRows.WithRemoveEntry(row.Settings);
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Files_and_unmonitor_per_scope(DatabaseKind kind)
    {
        await using var host = await ArrDeleteHost.StartAsync(kind, postgres);

        await RecordAsync(host, "delete-movie", "movie", CleanupScope.Movie);
        await RecordAsync(host, "delete-episode", "s1e1", CleanupScope.Episode);
        await RecordAsync(host, "delete-season", "s2", CleanupScope.Season);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_whole_show(DatabaseKind kind)
    {
        await using var host = await ArrDeleteHost.StartAsync(kind, postgres);

        await RecordAsync(host, "delete-show", "show", CleanupScope.Show);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_entry_after_its_last_file(DatabaseKind kind)
    {
        await using var host = await ArrDeleteHost.StartAsync(kind, postgres);

        await RecordAsync(host, "remove-entry-movie", "movie", CleanupScope.Movie, host.RadarrId);
        await RecordAsync(host, "remove-entry-show", "show", CleanupScope.Show, host.SonarrId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_instances_that_share_the_folder(DatabaseKind kind)
    {
        await using var host = await ArrDeleteHost.StartSharedAsync(kind, postgres);

        await RecordAsync(host, "delete-movie-shared-folder", "dune", CleanupScope.Movie, host.RadarrId, host.Radarr4KId);
        await RecordAsync(host, "delete-show-shared-folder", "onepiece", CleanupScope.Show);
    }
}
