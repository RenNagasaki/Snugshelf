using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Sync;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Addons.PlexUnavailable;

/// <summary>
/// ADDONS.md 9.2 "Import without its source" for the stored type <c>plex</c> while the bundled <c>snugshelf.plex</c> is off:
/// the source, its runs, the self-import and the export. No case sends a request to Plex. Both providers.
/// </summary>
public sealed class PlexSourceOffTests(PostgresFixture postgres)
{
    private static readonly (HttpStatusCode, string?) Unavailable = (HttpStatusCode.Conflict, ImportErrors.SourceTypeUnavailable);
    private static readonly (HttpStatusCode, string?) Unknown = (HttpStatusCode.NotFound, ImportErrors.SourceTypeUnknown);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string Name, string? Schedule, bool ParallelMode, bool Archived, bool HasToken, bool Available)> SourceAsync(PlexOffScene scene)
    {
        var listed = Assert.Single(await scene.Host.ReadAsync<List<ImportSourceView>>(await scene.Host.SendAsync(HttpMethod.Get, "/import/sources")));
        var single = await scene.Host.ReadAsync<ImportSourceView>(await scene.Host.SendAsync(HttpMethod.Get, $"/import/sources/{scene.Source}"));
        Assert.Equal((scene.Source, PlexSeams.Type, listed.TypeAvailable), (listed.Id, single.Type, single.TypeAvailable));
        return (single.Name, single.Schedule, single.ParallelMode, single.ArchivedAt is not null, single.HasToken, single.TypeAvailable);
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task The_source_stays_and_every_call_that_needs_plex_is_refused(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        Assert.Equal(("Plex", PlexOffScene.Schedule, true, false, true, true), await SourceAsync(scene));
        var url = $"/import/sources/{scene.Source}";

        await scene.TurnOffAsync(off);

        Assert.Equal(("Plex", PlexOffScene.Schedule, true, false, true, false), await SourceAsync(scene));
        Assert.Empty(await scene.Host.ReadAsync<JsonArray>(await scene.Host.SendAsync(HttpMethod.Get, "/import/source-types")));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, url + "/test"));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Put, url, new { name = "Renamed" }));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Get, url + "/accounts"));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, url + "/accounts/1002/invite"));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, "/import/runs", new { importSourceId = scene.Source, dryRun = false }));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, "/import/runs", new { importSourceId = scene.Source, dryRun = true }));
        // Until the restart the type is still registered, afterwards nobody knows it.
        Assert.Equal(off == PlexOff.UntilRestart ? Unavailable : (HttpStatusCode.BadRequest, ImportErrors.SourceTypeUnknown),
            await scene.RefusedAsync(HttpMethod.Post, "/import/sources",
                new { type = PlexSeams.Type, name = "Second", url = "http://second.example.org", token = PlexScenario.HomeToken }));

        await using var db = await scene.Host.ContextAsync();
        Assert.Equal("Plex", (await db.ImportSources.AsNoTracking().SingleAsync(Ct)).Name);
        Assert.False(await db.Invitations.AnyAsync(Ct));
        Assert.Empty(scene.Plex.Server.Requests);
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task Mapping_known_accounts_and_archiving_stay_allowed_and_reactivating_is_refused(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        var url = $"/import/sources/{scene.Source}";
        await scene.TurnOffAsync(off);
        var friend = await scene.Host.AddUserAsync();

        var mapped = await scene.Host.ReadAsync<JsonArray>(await scene.Host.SendAsync(HttpMethod.Put, url + "/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1002", userId = (Guid?)friend } } }));
        Assert.Equal([("1", scene.Owner), ("1001", scene.HomeUser), ("1002", friend)],
            mapped.Select(a => ((string)a!["sourceAccountKey"]!, a["userId"]!.GetValue<Guid>())).Order());
        Assert.Equal((HttpStatusCode.BadRequest, ImportSourceService.BadRequestCode), await scene.RefusedAsync(HttpMethod.Put, url + "/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1003", userId = (Guid?)friend } } }));

        using (var archived = await scene.Host.SendAsync(HttpMethod.Delete, url))
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
        Assert.Equal(("Plex", null, false, true, false, false), await SourceAsync(scene));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Put, url, new { pathMappings = Array.Empty<object>() }));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, url + "/reactivate",
            new { url = PlexFakeServer.Url.ToString(), token = PlexScenario.OwnerToken }));
        Assert.Equal(("Plex", null, false, true, false, false), await SourceAsync(scene));
        // The matched events of an archived source stay (D44).
        await using var db = await scene.Host.ContextAsync();
        Assert.Equal(4, await db.PlayEvents.CountAsync(e => e.ImportSourceId == scene.Source && e.ItemId == scene.DueItem && e.UserId == scene.HomeUser, Ct));
        Assert.Empty(scene.Plex.Server.Requests);
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task The_waiting_run_fails_a_queued_one_waits_for_no_backup_and_the_schedule_skips_the_source(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);

        await scene.TurnOffAsync(off);

        Assert.Equal((JobState.Failed, ImportErrors.SourceTypeUnavailable), ((await scene.JobAsync(scene.QueuedRun)).State, (await scene.JobAsync(scene.QueuedRun)).Error));

        await using (await scene.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.Backup, Ct))
        {
            var queued = await scene.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(JobRequest.Create(JobKinds.ImportRun,
                JobTargetTypes.ImportSource, scene.Source, new ImportRunJobParameters(DryRun: false, Trigger: ImportRunTrigger.Schedule)), Ct);
            Assert.Equal(ImportErrors.SourceTypeUnavailable, (await scene.Host.WaitForJobAsync(queued.JobId, JobState.Failed)).Error);
        }

        var schedule = scene.Services.GetRequiredService<ImportScheduleService>();
        var due = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);
        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
        Assert.Empty(schedule.Deferred);
        Assert.Single(scene.Host.Host.Logs.RenderedWithProperties(), l => l.Contains($"Import schedule skips source {scene.Source}", StringComparison.Ordinal));

        await using var db = await scene.Host.ContextAsync();
        Assert.Equal(
            [
                (ImportRunTrigger.Manual, ImportRunStatus.Succeeded), (ImportRunTrigger.Manual, ImportRunStatus.Succeeded),
                (ImportRunTrigger.Manual, ImportRunStatus.Failed), (ImportRunTrigger.Schedule, ImportRunStatus.Failed),
            ],
            (await db.ImportRuns.AsNoTracking().ToListAsync(Ct)).OrderBy(r => r.StartedAt).ThenBy(r => r.Id).Select(r => (r.Trigger, r.Status)));
        Assert.Empty(scene.Plex.Server.Requests);
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task The_self_import_lists_no_type_and_its_sign_in_answers_unknown_type(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        var session = await SignInAsync(scene);
        await scene.TurnOffAsync(off);

        Assert.Empty(await scene.Host.ReadAsync<JsonArray>(await scene.Host.SendAsync(HttpMethod.Get, "/self-import/types", userId: scene.HomeUser)));
        Assert.Equal(Unknown, await scene.RefusedAsync(HttpMethod.Post, "/self-import/plex/pins", null, scene.HomeUser));
        Assert.Equal(Unknown, await scene.RefusedAsync(HttpMethod.Get, "/self-import/plex/pins/4242", null, scene.HomeUser));
        Assert.Equal(Unknown, await scene.RefusedAsync(HttpMethod.Get, $"/self-import/plex/sessions/{session}/servers", null, scene.HomeUser));
        using (var forgotten = await scene.Host.SendAsync(HttpMethod.Delete, $"/self-import/plex/sessions/{session}", userId: scene.HomeUser))
            Assert.Equal(HttpStatusCode.NoContent, forgotten.StatusCode);
        Assert.Empty(scene.Plex.Server.Requests);
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task Starting_a_self_import_answers_type_unavailable(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        var session = await SignInAsync(scene);
        await scene.TurnOffAsync(off);

        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, "/self-import/plex/jobs", new { session, parts = new[] { "watchlist" } }, scene.HomeUser));
        Assert.Empty(scene.Plex.Server.Requests);
    }

    private static async Task<string> SignInAsync(PlexOffScene scene)
    {
        PlexSelfImportTests.SignedInUser(scene.Plex);
        var session = await PlexSelfImportTests.SignInAsync(scene.Host, scene.HomeUser);
        scene.Plex.Server.Requests.Clear();
        return session;
    }

    [Theory]
    [ClassData(typeof(PlexOffStates))]
    public async Task The_export_of_a_user_still_holds_the_imported_history(DatabaseKind kind, PlexOff off)
    {
        await using var scene = await PlexOffScene.StartAsync(kind, postgres);
        var before = await ExportAsync(scene);

        await scene.TurnOffAsync(off);

        var after = await ExportAsync(scene);
        var film = Assert.Single(after["items"]!.AsArray(), i => (string?)i!["title"] == "304")!;
        Assert.True((bool)film["watched"]!);
        Assert.Equal(new long[] { 1_730_724_933, 1_730_754_295, 1_730_844_405, 1_730_929_361 }.Select(s => (DateTimeOffset.FromUnixTimeSeconds(s), "import")),
            film["plays"]!.AsArray().Select(p => (p!["playedAt"]!.GetValue<DateTimeOffset>(), (string)p["origin"]!)));
        Assert.Equal(before.ToJsonString(), after.ToJsonString());
    }

    private static async Task<JsonObject> ExportAsync(PlexOffScene scene)
    {
        var export = await scene.Host.ReadAsync<JsonObject>(await scene.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: scene.HomeUser));
        Assert.True(export.Remove("exportedAt"));
        return export;
    }
}
