using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Integrations.Managers;
using Snugshelf.Integrations.Registries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The fixture media manager <c>vault</c> end to end (plan <c>m8-ext-requests-managers</c>, acceptance criteria "Webhook
/// route" and "Fixture media manager", decisions 8, 9 and 16): a <c>DeleteViaArr</c> rule deletes through the manager, the
/// monitored condition reads its flags, the scanner takes its date added with the fixture's addon id, and its webhook
/// reaches the addon and queues one debounced partial scan. Both providers.
/// </summary>
public sealed class MediaManagerTests(PostgresFixture postgres)
{
    private const string HandlerFailed = "addon.handler_failed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object File(string path, string entryKey, string fileKey, bool monitored = true, DateTimeOffset? dateAdded = null, long? size = null) =>
        new { localPath = path, entryKey, fileKey, monitored, dateAdded, size };

    private static async Task<(Guid Library, string Folder)> MoviesAsync(ServiceFixtureHost host)
    {
        var library = await host.Host.CreateLibraryAsync("Movies", Snugshelf.IntegrationTests.Metadata.ItemHost.Movies, host.Host.Folder("movies"));
        return (library.Id, await host.LibraryFolderAsync(library.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleteViaArr_rule_deletes_the_owned_file_through_vault_records_its_keys_and_runs_the_pending_action(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (library, folder) = await MoviesAsync(host);
        var vault = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = true });
        var film = await host.MovieAsync(library, "Film (2020)", "media");
        var other = await host.MovieAsync(library, "Other (2021)", "other media");
        await host.StateAsync(new { vaultFiles = new[] { File(film.Path, "e-1", "f-1"), File(other.Path, "e-2", "f-2", size: 999) } });
        var rule = await host.RuleAsync("via-vault", CleanupAction.DeleteViaManager, And(AddedOver(30)), library, armed: false);

        // The vault covers the library, so the rule arms.
        var armed = await ServiceFixtureHost.JsonAsync(await host.Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        Assert.False(armed["dryRun"]!.GetValue<bool>());
        var candidate = await host.ExecutingCandidateAsync(await host.RuleRowAsync(rule.Id), film.ItemId, library);

        var result = await host.RunCandidateAsync(candidate);

        Assert.Equal((true, (string?)null), (result.Succeeded, result.FailedCode));
        Assert.False(System.IO.File.Exists(film.Path));
        Assert.True(System.IO.File.Exists(other.Path));
        var deleted = Assert.Single(CleanupFiles.Read((await host.CandidateRowAsync(candidate)).FilesDeleted));
        Assert.Equal((film.FileId, film.Path, 5L, "f-1", (Guid?)vault, "e-1", false),
            (deleted.MediaFileId, deleted.Path, deleted.Size, deleted.FileKey, deleted.ServiceId, deleted.EntryKey, deleted.LegacyKeys));
        // The vault removed the file from its own list and, as its settings ask, the entry after the delete.
        var files = (await host.StoreAsync("vault:files"))!.AsArray();
        Assert.Equal(["f-2"], files.Select(f => f!["fileKey"]!.GetValue<string>()));
        Assert.Equal("""["e-1"]""", (await host.StoreAsync("vault:removed"))!.ToJsonString());
        await using var db = await host.ContextAsync();
        Assert.Empty(await db.ExternalPendingActions.AsNoTracking().ToListAsync(Ct));
        var audits = await db.CleanupAuditEntries.AsNoTracking().Where(a => a.CandidateId == candidate).ToListAsync(Ct);
        var unmonitored = JsonNode.Parse(Assert.Single(audits, a => a.Action == CleanupAuditAction.Unmonitored).Detail)!;
        Assert.Equal((vault.ToString("D"), "Entry"), (unmonitored["arrInstanceId"]!.GetValue<string>(), unmonitored["kind"]!.GetValue<string>()));
        Assert.Equal(5L, Assert.Single(audits, a => a.Action == CleanupAuditAction.DeletedViaArr).Bytes);

        // The vault reports another size for the second film: the comparison refuses before anything is deleted.
        var mismatch = await host.RunCandidateAsync(await host.ExecutingCandidateAsync(await host.RuleRowAsync(rule.Id), other.ItemId, library));
        Assert.Equal((false, CleanupErrors.ArrMismatch, 0), (mismatch.Succeeded, mismatch.FailedCode, mismatch.FilesDeleted.Count));
        Assert.True(System.IO.File.Exists(other.Path));
        Assert.Equal(["f-2"], (await host.StoreAsync("vault:files"))!.AsArray().Select(f => f!["fileKey"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task ManagerMonitored_matches_by_the_flags_the_vault_reports(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (library, folder) = await MoviesAsync(host);
        await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false });
        var watched = await host.MovieAsync(library, "Watched (2001)");
        var kept = await host.MovieAsync(library, "Kept (2002)");
        var unknown = await host.MovieAsync(library, "Unowned (2003)");
        await host.StateAsync(new { vaultFiles = new[] { File(watched.Path, "e-1", "f-1", monitored: false), File(kept.Path, "e-2", "f-2", monitored: true) } });
        var notMonitored = await host.RuleAsync("not-monitored", CleanupAction.NotifyOnly,
            And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false)), library, armed: false);
        var monitored = await host.RuleAsync("monitored", CleanupAction.NotifyOnly,
            And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, true)), library, armed: false);

        var notMonitoredMatches = await host.Host.Matcher().MatchAsync(notMonitored, null, Ct);
        var monitoredMatches = await host.Host.Matcher().MatchAsync(monitored, null, Ct);

        // A file no manager owns is not monitored by any (D145).
        Assert.Equal(new[] { watched.ItemId, unknown.ItemId }.Order(), notMonitoredMatches.Select(m => m.ItemId).Order());
        Assert.Equal([kept.ItemId], monitoredMatches.Select(m => m.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_scanner_takes_the_date_added_from_the_vault_with_the_fixture_addon_id(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (library, folder) = await MoviesAsync(host);
        await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false });
        var dune = ScanHarness.Write(folder, "Dune (2021)/Dune (2021).mkv");
        var heat = ScanHarness.Write(folder, "Heat (1995)/Heat (1995).mkv");
        var added = host.Clock.GetUtcNow().AddHours(-3);
        await host.StateAsync(new { vaultFiles = new[] { File(dune, "e-1", "f-1", dateAdded: added), File(heat, "e-2", "f-2") } });

        await host.Services.GetRequiredService<LibraryScanner>().RunAsync(library, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);

        await using var db = await host.ContextAsync();
        var items = await db.Items.AsNoTracking().Where(i => i.LibraryId == library).ToDictionaryAsync(i => i.Title, Ct);
        Assert.Equal((added, AddedAtSource.Provider, ServiceFixtureHost.FullId), (items["Dune"].AddedAt, items["Dune"].AddedAtSource, items["Dune"].AddedAtProvider));
        Assert.Equal((AddedAtSource.MTime, (string?)null), (items["Heat"].AddedAtSource, items["Heat"].AddedAtProvider));
        var view = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, $"/items/{items["Dune"].Id}"));
        Assert.Equal(("provider", ServiceFixtureHost.FullId), (view["addedAtSource"]!.GetValue<string>(), view["addedAtProvider"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_vault_member_answers_below_its_time_limit_and_counts_as_not_answering_at_it(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (library, folder) = await MoviesAsync(host);
        var vault = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = true });
        var film = await host.MovieAsync(library, "Film (2020)");
        var gone = await host.MovieAsync(library, "Gone (2021)");
        var added = host.Clock.GetUtcNow().AddDays(-3);
        await host.StateAsync(new { vaultFiles = new[] { File(film.Path, "e-1", "f-1", dateAdded: added), File(gone.Path, "e-2", "f-2") } });
        ServiceRecord service;
        await using (var db = await host.ContextAsync())
            service = ServiceRecords.Of(await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == vault, Ct));
        var manager = host.Services.GetRequiredService<IMediaManagers>().For(ServiceFixtureHost.FullId, ServiceFixtureHost.Vault)!;
        var snapshot = await manager.LoadSnapshotAsync([service], "movie", Ct);
        var query = new OwnershipQuery(film.Path, new Dictionary<string, string>());
        static string? Of<T>(ManagerCallResult<T> result, Func<T, string> value) => result.IsOk ? value(result.Value!) : result.Code ?? result.Status.ToString();
        (string Member, int Seconds, string? Late, string? AtLimit, Func<CancellationToken, Task<string?>> Call)[] members =
        [
            ("vault.snapshot", 120, "True", "False", async ct => (await manager.LoadSnapshotAsync([service], "movie", ct)).Complete.ToString()),
            ("vault.resolve", 120, "Owned", "Unknown", async ct => Assert.Single(await snapshot.ResolveAsync([query], ct)).Status.ToString()),
            ("vault.monitored-refs", 120, "True", HandlerFailed, async ct =>
                Of(await snapshot.GetMonitoredAsync(vault, [new ManagerMonitorRef("e-1", 1)], ct), states => Assert.Single(states).Monitored.ToString()!)),
            ("vault.entry-files", 120, "f-1", HandlerFailed, async ct =>
                Of(await manager.GetEntryFilesAsync(service, "e-1", ManagerScope.Entry, ct), files => Assert.Single(files.Files).FileKey)),
            ("vault.delete", 120, "True", HandlerFailed, async ct => Of(await manager.DeleteFileAsync(service, "e-2", "f-2", ct), deleted => deleted.ToString())),
            ("vault.action", 120, "True", HandlerFailed, async ct =>
                Of(await manager.RunActionAsync(service, "forget", """{"entryKey":"e-1"}""", ct), done => done.ToString())),
            ("vault.remove-entry", 120, "Removed", HandlerFailed, async ct =>
                Of(await manager.RemoveEntryAfterDeleteAsync(service, "e-2", ct), removal => removal.ToString())),
            ("vault.date-added", 900, added.ToString("O"), null, async ct =>
                (await manager.GetDateAddedAsync([service], "movie", [folder], ct))?[film.Path].ToUniversalTime().ToString("O")),
            ("vault.coverage", 15, "True", "False", async ct =>
                Assert.Single(await manager.GetCoverageAsync([service], "movie", [new ManagerLibrary(library, [folder])], ct)).Complete.ToString()),
        ];

        foreach (var (member, seconds, late, atLimit, call) in members)
        {
            var limit = await host.LimitAsync(member, seconds, call);
            Assert.Equal((member, late, atLimit, true), (member, limit.Late, limit.AtLimit, limit.Cancelled));
        }

        var webhook = await host.LimitAsync("vault.webhook", 10, async ct =>
        {
            await manager.HandleWebhookAsync(service, new ServiceWebhook("{}"u8.ToArray(), "application/json"), ct);
            return (await host.CountersAsync()).GetValueOrDefault("vault-webhook");
        });
        Assert.Equal((1, 1, true), webhook);
        Assert.Equal(1, (await host.CountersAsync())["vault-webhook"]);
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await host.WaitForNoticesAsync(HandlerFailed)).Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_vault_webhook_hands_the_body_to_the_addon_and_queues_one_debounced_partial_scan(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (library, folder) = await MoviesAsync(host);
        var vault = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false });
        var secret = await host.WebhookSecretAsync(vault);
        string[] folders = [folder + "/Film (2020)", folder + "/Film (2020)/extras", "/elsewhere/Film"];

        var first = await host.HookAsync(vault, secret, new { folders });
        var second = await host.HookAsync(vault, secret, new { folders });

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (first.StatusCode, second.StatusCode));
        Assert.Equal(2, (await host.CountersAsync())["vault-webhook"]);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(folders), (await host.StoreAsync("last:vault-webhook"))!.ToJsonString());
        Assert.Equal(1, host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);
        var job = Assert.Single(await host.FlushScansAsync(), j => j.Folders is not null);
        Assert.Equal(((Guid?)library, folder + "/Film (2020)"), (job.Library, Assert.Single(job.Folders!)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Webhook_refusals_of_the_vault_answer_their_codes_and_a_throwing_handler_answers_204_with_one_notice(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var (_, folder) = await MoviesAsync(host);
        var vault = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false });
        var bare = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = Array.Empty<string>(), removeEntry = false }, "bare");
        var secret = await host.WebhookSecretAsync(vault);

        var tooLarge = await host.HookAsync(vault, secret, new byte[AddonWebhookLimit + 1], "application/octet-stream");
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "service.webhook_payload_too_large"), await ServiceFixtureHost.ProblemAsync(tooLarge));

        await host.StateAsync(new { modes = new Dictionary<string, string> { ["vault.webhook"] = "throw" } });
        Assert.Equal(HttpStatusCode.NoContent, (await host.HookAsync(vault, secret, new { folders = new[] { folder } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.HookAsync(vault, secret, new { folders = new[] { folder } })).StatusCode);
        var notice = Assert.Single(await host.WaitForNoticesAsync("addon.handler_failed"));
        Assert.Equal(ServiceFixtureHost.FullId, notice.Scope);
        Assert.False((await host.CountersAsync()).ContainsKey("vault-webhook"));
        Assert.Equal(0, host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);

        // Unknown service, a service without webhook secret, a wrong and a missing secret look the same; then the caller is throttled.
        var refusals = new List<(HttpStatusCode, string?)>
        {
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(Guid.CreateVersion7(), secret, new { })),
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(bare, secret, new { })),
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(vault, "wrong", new { })),
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(vault, null, new { })),
        };
        Assert.All(refusals, r => Assert.Equal((HttpStatusCode.Unauthorized, "service.webhook_unauthorized"), r));
        Assert.Equal((HttpStatusCode.TooManyRequests, "auth.too_many_attempts"),
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(vault, secret, new { folders = new[] { folder } })));
        Assert.Equal(0, host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);
    }

    private const int AddonWebhookLimit = 1024 * 1024;
}
