using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Import.Sources;

/// <summary>Jobs <c>cleanup-import-orphans</c> und <c>rebuild-playcounts</c> samt CLI (Plan <c>m35-sources</c>), beide Provider.</summary>
public sealed class ImportMaintenanceJobTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cleanup_removes_orphans_but_keeps_manual_source_items(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        var movie = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Movie");
        await h.AddImportedAsync(userId, movie.Id, "kept", events: 1, offset: 0);
        await h.AddUnmatchedAsync(userId, "parked", parked: 2, firstEvent: 10);
        await using (var db = await h.Host.ContextAsync())
        {
            // Geparkte Events ohne Quell-Item, ein verwaistes Quell-Item (Auto) und ein manuelles ohne Record und Event.
            db.PlayEvents.Add(h.ImportEvent(userId, null, "gone", 20));
            db.PlayEvents.Add(h.ImportEvent(userId, null, "gone", 21));
            db.ImportSourceItems.Add(h.SourceItem("orphan", null));
            var manual = h.SourceItem("manual", null);
            manual.MatchedBy = ImportMatchedBy.Manual;
            db.ImportSourceItems.Add(manual);
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await h.Host.ReadAsync<JobAccepted>(await h.Host.SendAsync(HttpMethod.Post, "/jobs", new { kind = JobKinds.CleanupImportOrphans }), HttpStatusCode.Accepted);
        var job = await h.Host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(new Dictionary<string, long> { ["parked-events"] = 2, ["source-items"] = 1 }, JobResults.Read(job.Result));
        await using var check = await h.Host.ContextAsync();
        Assert.Equal(["kept", "manual", "parked"], (await check.ImportSourceItems.Select(s => s.SourceItemKey).ToListAsync(Ct)).Order());
        Assert.Equal(0, await check.PlayEvents.CountAsync(e => e.SourceItemKey == "gone", Ct));
        Assert.Equal(2, await check.PlayEvents.CountAsync(e => e.SourceItemKey == "parked", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rebuild_job_restores_play_counts_with_offsets(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        var movie = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Movie");
        var other = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Other");
        await h.AddImportedAsync(userId, movie.Id, "m1", events: 2, offset: 3);
        await using (var db = await h.Host.ContextAsync())
        {
            db.UserItemStates.Add(new UserItemState { UserId = userId, ItemId = movie.Id, PlayCount = 99 });
            db.UserItemStates.Add(new UserItemState { UserId = userId, ItemId = other.Id, PlayCount = 7 });
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await h.Host.ReadAsync<JobAccepted>(await h.Host.SendAsync(HttpMethod.Post, "/jobs", new { kind = JobKinds.RebuildPlayCounts }), HttpStatusCode.Accepted);
        var job = await h.Host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(2, JobResults.Read(job.Result)!["items-rebuilt"]);
        await using var check = await h.Host.ContextAsync();
        Assert.Equal(5, (await check.UserItemStates.SingleAsync(s => s.ItemId == movie.Id, Ct)).PlayCount);
        Assert.Equal(0, (await check.UserItemStates.SingleAsync(s => s.ItemId == other.Id, Ct)).PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_rebuild_is_refused_while_the_server_runs(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(h.Host.Db.Settings(
            ("Paths:Config", Path.Combine(h.Host.Db.Root, "config")),
            ("Paths:Cache", Path.Combine(h.Host.Db.Root, "cache")),
            ("Paths:Transcode", Path.Combine(h.Host.Db.Root, "transcode")))).Build();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await DbCommand.RunAsync(["rebuild-playcounts"], configuration, output, error, Ct);

        Assert.Equal(ExitCodes.InstanceLocked, code);
        Assert.Contains("stopped server", error.ToString(), StringComparison.Ordinal);
    }
}
