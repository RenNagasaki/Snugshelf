using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Sync;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.PlexUnavailable;

/// <summary>
/// The bundled <c>snugshelf.plex</c> back after each way it was off: the source is available, imports what was played
/// meanwhile, and the candidate held back until then is deleted once the sync succeeded. Both providers.
/// </summary>
public sealed class PlexEnabledAgainTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task The_source_imports_again_and_the_held_back_file_is_deleted_after_a_sync(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        await scene.TurnOffAsync(off);
        Assert.Equal(1L, (long)(await scene.RunRuleAsync())["cleanup.held-back"]!);
        Assert.Empty(scene.Plex.Server.Requests);
        // The owner watches another film on Plex while the addon is off.
        scene.Plex.ExtraHistory.Add(new JsonObject
        {
            ["historyKey"] = "/status/sessions/history/90001", ["ratingKey"] = "885", ["librarySectionID"] = "1", ["type"] = "movie",
            ["viewedAt"] = scene.Clock.GetUtcNow().ToUnixTimeSeconds() - 60, ["accountID"] = 1,
        });

        await scene.TurnOnAsync(off);

        Assert.Equal(scene.BothFiles, scene.FilesOnDisk());
        var source = await scene.Host.ReadAsync<ImportSourceView>(await scene.Host.SendAsync(HttpMethod.Get, $"/import/sources/{scene.Source}"));
        Assert.Equal((true, PlexOffScene.Schedule, true), (source.TypeAvailable, source.Schedule, source.ParallelMode));
        Assert.Equal([new SelfImportTypeView(PlexSeams.Type, PlexSeams.AddonId, "types.plex")],
            await scene.Host.ReadAsync<List<SelfImportTypeView>>(await scene.Host.SendAsync(HttpMethod.Get, "/self-import/types", userId: scene.HomeUser)));
        // Nothing starts the refused run again by itself.
        Assert.Equal(JobState.Failed, (await scene.JobAsync(scene.QueuedRun)).State);

        var report = await scene.RunImportAsync();
        Assert.Equal([("1", 1L), ("1001", 0L)], report.Users.Select(u => (u.SourceAccountKey, u.Plays)).Order());

        var due = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal([scene.Source], await scene.Services.GetRequiredService<ImportScheduleService>().EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
        await scene.Host.WaitForIdleAsync(JobKinds.ImportRun);

        scene.Clock.Advance(TimeSpan.FromHours(7));
        scene.Plex.Server.Requests.Clear();
        var result = await scene.RunRuleAsync();

        Assert.Equal((1L, 0L), ((long)result["cleanup.due"]!, (long)result["cleanup.held-back"]!));
        Assert.Contains(scene.Plex.Server.Requests, r => r.Path == "status/sessions/history/all");
        Assert.Equal((scene.Candidate, CleanupCandidateState.Deleted), ((await scene.CandidateAsync()).Id, (await scene.CandidateAsync()).State));
        Assert.Equal(scene.OnlyOther, scene.FilesOnDisk());
        await using var db = await scene.Host.ContextAsync();
        Assert.Equal(
            [
                (ImportRunTrigger.Manual, ImportRunStatus.Succeeded), (ImportRunTrigger.Schedule, ImportRunStatus.Succeeded),
                (ImportRunTrigger.HistorySync, ImportRunStatus.Succeeded),
            ],
            (await db.ImportRuns.AsNoTracking().ToListAsync(Ct)).OrderBy(r => r.StartedAt).ThenBy(r => r.Id).Skip(3).Select(r => (r.Trigger, r.Status)));
    }
}
