using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Sync;
using Snugshelf.Import.Testing;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// ADDONS.md 9.2 "Import without its source" (decision 16 of plan <c>m8-ext-import-feeds</c>) with the Full fixture's
/// <c>fullimport</c>: a source whose type is not available, after a restart with the addon disabled or right after disabling
/// it, is listed with <c>typeAvailable: false</c>; test, change, reactivate, accounts, invite and a manual run answer 409
/// <c>import.source_type_unavailable</c>; mapping and archiving stay allowed; the schedule skips it, a queued run fails,
/// <see cref="IHistorySync"/> reports it unreachable and the stored data stays. <c>listImportSourceTypes</c> for admins.
/// Both providers.
/// </summary>
public sealed class SourceTypeUnavailableTests(PostgresFixture postgres)
{
    private const string FullType = "org.example.full:fullimport";
    private const string Unavailable = "import.source_type_unavailable";
    private const string PocketGuide = "Pocket Guide (2010)";

    private static readonly DateTimeOffset PlayedAt = new(2024, 5, 1, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Stored(int SourceItems, int Matched, int Records, int PlayEvents, int AccountMaps, int Libraries, int Runs);

    private sealed record Scene(Guid SourceId, Guid ItemId, Stored Before);

    /// <summary>
    /// Full enabled: a movies library (scanned) with "Pocket Guide", a <c>fullimport</c> source with schedule and parallel
    /// mode mapping library 1 onto it, owner mapped to the admin, guest skipped, one play of the owner and one executed run.
    /// </summary>
    private static async Task<(ItemHost Host, Scene Scene)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var host = await AddonFixtures.StartAsync(db, null, ("Library:FileWatcher", "false"));
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await using (var context = await host.ContextAsync())
            await context.LibraryFolders.ExecuteUpdateAsync(u => u.SetProperty(f => f.InitialScanCompletedAt, DateTimeOffset.UtcNow), Ct);
        var item = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Pocket Guide", file: Path.Combine(folder, PocketGuide, PocketGuide + ".mkv"));

        var created = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = FullType,
            name = "Full",
            url = "http://full.example.org",
            token = "secret",
            pathMappings = new[] { new { from = "/fullimport/movies", to = folder } },
            libraries = new[] { new { sourceLibraryKey = "1", libraryId = library.Id } },
            schedule = "0 3 * * *",
            parallelMode = true,
        }), HttpStatusCode.Created);
        var sourceId = created["id"]!.GetValue<Guid>();
        Assert.True(created["typeAvailable"]!.GetValue<bool>());
        await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts", new
        {
            accounts = new object[] { new { sourceAccountKey = "owner", userId = host.AdminId }, new { sourceAccountKey = "guest", userId = (Guid?)null } },
        }));
        var states = await host.FullAsync(HttpMethod.Put, "import/states", new
        {
            accounts = new Dictionary<string, object[]>
            {
                ["owner"] =
                [
                    new
                    {
                        sourceItemKey = "1:pocket-guide", watched = true, watchedAt = PlayedAt, playCount = 1, lastPlayedAt = PlayedAt,
                        positionTicks = 0, rating = (int?)null, plays = new[] { new { sourceKey = "play-1", playedAt = PlayedAt } },
                    },
                ],
            },
        });
        Assert.True(states.IsSuccessStatusCode, await states.Content.ReadAsStringAsync(Ct));
        var run = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = sourceId, dryRun = false, watchlist = false }), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(run["jobId"]!.GetValue<Guid>());

        var before = await StoredAsync(host, sourceId);
        Assert.Equal(new Stored(SourceItems: 1, Matched: 1, Records: 1, PlayEvents: 1, AccountMaps: 2, Libraries: 1, Runs: 1), before);
        return (host, new Scene(sourceId, item.Id, before));
    }

    private static async Task<Stored> StoredAsync(ItemHost host, Guid sourceId)
    {
        await using var db = await host.ContextAsync();
        return new Stored(
            await db.ImportSourceItems.CountAsync(s => s.ImportSourceId == sourceId, Ct),
            await db.ImportSourceItems.CountAsync(s => s.ImportSourceId == sourceId && s.Status == ImportMatchStatus.Matched, Ct),
            await db.ImportRecords.CountAsync(Ct),
            await db.PlayEvents.CountAsync(e => e.ImportSourceId == sourceId, Ct),
            await db.ImportAccountMaps.CountAsync(m => m.ImportSourceId == sourceId, Ct),
            await db.ImportSourceLibraries.CountAsync(l => l.ImportSourceId == sourceId, Ct),
            await db.ImportRuns.CountAsync(r => r.ImportSourceId == sourceId, Ct));
    }

    private static async Task DisableFullAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        await db.AddonStates.Where(s => s.AddonId == AddonFixture.Full.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.Enabled, false), Ct);
    }

    private static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(Task<HttpResponseMessage> call)
    {
        var response = await call;
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    private static async Task<Job> EnqueueRunAsync(ItemHost host, Guid sourceId)
    {
        var scheduler = host.Host.Services.GetRequiredService<IJobScheduler>();
        var accepted = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, JobTargetTypes.ImportSource, sourceId,
            new ImportRunJobParameters(DryRun: false, Trigger: ImportRunTrigger.Manual, Watchlist: false)), Ct);
        return await host.WaitForJobAsync(accepted.JobId, JobState.Failed);
    }

    private static async Task<bool> TypeAvailableAsync(ItemHost host, Guid sourceId)
    {
        var listed = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, "/import/sources"));
        var single = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/import/sources/{sourceId}"));
        var fromList = Assert.Single(listed, s => s!["id"]!.GetValue<Guid>() == sourceId)!["typeAvailable"]!.GetValue<bool>();
        Assert.Equal(fromList, single["typeAvailable"]!.GetValue<bool>());
        return fromList;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_its_addon_after_a_restart_a_source_refuses_every_source_call_and_keeps_its_data(DatabaseKind kind)
    {
        var (first, scene) = await StartAsync(kind, postgres);
        await DisableFullAsync(first);
        await first.StopAsync();
        await using var host = await AddonFixtures.StartAsync(first.Db, null, ("Library:FileWatcher", "false"));
        var id = scene.SourceId;

        Assert.False(await TypeAvailableAsync(host, id));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/test")));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Put, $"/import/sources/{id}", new { name = "Renamed" })));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/import/sources/{id}/accounts")));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/accounts/guest/invite")));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = id, dryRun = false })));
        await using (var db = await host.ContextAsync())
        {
            var source = await db.ImportSources.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
            Assert.Equal(("Full", "0 3 * * *", (DateTimeOffset?)null), (source.Name, source.Schedule, source.ArchivedAt));
            Assert.False(await db.Invitations.AnyAsync(Ct));
        }

        // Mapping needs no source call: only accounts with a stored mapping, the key stands in for the name.
        var reader = await host.AddUserAsync();
        var mapped = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Put, $"/import/sources/{id}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "guest", userId = (Guid?)reader } } }));
        Assert.Equal(
            new[] { ("guest", "guest", "unavailable", true, (Guid?)reader, (Guid?)null), ("owner", "owner", "unavailable", true, (Guid?)first.AdminId, (Guid?)null) },
            mapped.Select(a => (a!["sourceAccountKey"]!.GetValue<string>(), a["name"]!.GetValue<string>(), a["access"]!.GetValue<string>(),
                a["mapped"]!.GetValue<bool>(), a["userId"]?.GetValue<Guid>(), a["suggestedUserId"]?.GetValue<Guid>())).ToList());
        Assert.Equal((HttpStatusCode.BadRequest, ImportSourceService.BadRequestCode), await ProblemAsync(host.SendAsync(HttpMethod.Put,
            $"/import/sources/{id}/accounts", new { accounts = new[] { new { sourceAccountKey = "stranger", userId = (Guid?)reader } } })));

        var schedule = host.Host.Services.GetRequiredService<ImportScheduleService>();
        var due = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);
        Assert.Empty(await schedule.EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
        Assert.Empty(schedule.Deferred);

        var queued = await EnqueueRunAsync(host, id);
        Assert.Equal(Unavailable, queued.Error);

        var synced = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([scene.ItemId], Ct));
        Assert.Equal((id, HistorySyncOutcome.Unreachable, 0), (synced.ImportSourceId, synced.Outcome, synced.Active.Count));

        // The queued run wrote its failed ImportRun row; nothing else changed. Archiving stays allowed and sticks.
        Assert.Equal(scene.Before with { Runs = scene.Before.Runs + 1 }, await StoredAsync(host, id));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(new[] { ImportRunStatus.Succeeded, ImportRunStatus.Failed },
                await db.ImportRuns.Where(r => r.ImportSourceId == id).OrderBy(r => r.StartedAt).Select(r => r.Status).ToListAsync(Ct));
            Assert.Equal((Guid?)scene.ItemId, await db.ImportSourceItems.Where(s => s.ImportSourceId == id && s.Status == ImportMatchStatus.Matched)
                .Select(s => s.ItemId).SingleAsync(Ct));
        }
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/import/sources/{id}")).StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/reactivate",
            new { url = "http://full.example.org", token = "secret" })));
        await using (var db = await host.ContextAsync())
            Assert.NotNull((await db.ImportSources.AsNoTracking().SingleAsync(s => s.Id == id, Ct)).ArchivedAt);
        Assert.False(await TypeAvailableAsync(host, id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_disabled_while_the_server_runs_makes_its_sources_unavailable_at_once(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var running = host;
        var id = scene.SourceId;
        Assert.True(await TypeAvailableAsync(host, id));

        await DisableFullAsync(host);

        Assert.False(await TypeAvailableAsync(host, id));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/test")));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = id, dryRun = true })));
        Assert.Equal((HttpStatusCode.Conflict, Unavailable), await ProblemAsync(host.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = FullType, name = "Second", url = "http://second.example.org", token = "secret",
        })));
        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.SourceTypeUnknown), await ProblemAsync(host.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = "org.example.full:nothing", name = "Third", url = "http://third.example.org", token = "secret",
        })));
        Assert.Equal(Unavailable, (await EnqueueRunAsync(host, id)).Error);
        var synced = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([scene.ItemId], Ct));
        Assert.Equal((id, HistorySyncOutcome.Unreachable), (synced.ImportSourceId, synced.Outcome));
        Assert.Equal(scene.Before with { Runs = scene.Before.Runs + 1 }, await StoredAsync(host, id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_types_list_the_available_types_with_addon_label_key_and_capabilities_for_admins_only(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await AddonFixtures.StartAsync(db, null, ("Import:TestSource", "true"));
        string[] all = ["watchlists", "accountProfiles", "selfImport"];

        Assert.Equal(
            new[]
            {
                (PlexSource.Type, PlexImportSource.AddonId, "types.plex", string.Join(',', all)),
                (TestImportSource.Type, TestImportSourceRegistration.AddonId, "types.test", string.Empty),
                (FullType, AddonFixture.Full.Id, "importSources.fullimport", string.Join(',', all)),
            },
            await TypesAsync(host));

        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, "/import/source-types", userId: user)).StatusCode);

        await DisableFullAsync(host);
        Assert.Equal(new[] { PlexSource.Type, TestImportSource.Type }, (await TypesAsync(host)).Select(t => t.Type));
    }

    private static async Task<List<(string Type, string AddonId, string LabelKey, string Capabilities)>> TypesAsync(ItemHost host) =>
        [
            .. (await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, "/import/source-types"))).Select(t => (
                t!["type"]!.GetValue<string>(), t["addonId"]!.GetValue<string>(), t["labelKey"]!.GetValue<string>(),
                string.Join(',', t["capabilities"]!.AsArray().Select(c => c!.GetValue<string>())))),
        ];
}
