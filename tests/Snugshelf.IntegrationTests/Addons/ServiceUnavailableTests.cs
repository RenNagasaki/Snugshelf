using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Cleanup;
using Snugshelf.Integrations.Registries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The fixture services when they do not answer (plan <c>m8-ext-requests-managers</c> decisions 6, 10, 14, 15 and 16,
/// ADDONS.md 9.2): throwing, slow and invalid answers of <c>bookshop</c> and <c>vault</c> count as a service that did not
/// answer with one notice for the addon, and with <c>Fixtures.Full</c> disabled its rows keep their data while requests and
/// deletion rules refuse or wait. Both providers.
/// </summary>
public sealed class ServiceUnavailableTests(PostgresFixture postgres)
{
    private const string HandlerFailed = "addon.handler_failed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Movie(string catalogueId) => new { kind = "movie", catalogueId, is4K = false };

    private static object Show(string key, params int[] seasons) => new { kind = "show", catalogueId = "bookdb:" + key, is4K = false, seasons };

    private static object VaultFile(string path, string entryKey, string fileKey, bool monitored) => new { localPath = path, entryKey, fileKey, monitored };

    private static object Modes(string member, string mode) => new { modes = new Dictionary<string, string> { [member] = mode } };

    private static readonly object NoModes = new { modes = new Dictionary<string, string>() };

    /// <summary>Creates a request as <paramref name="user"/> and approves it as admin; answers the approve response.</summary>
    private static async Task<(Guid Id, HttpResponseMessage Approve)> RequestAndApproveAsync(ServiceFixtureHost host, Guid user, object body,
        Func<Task<HttpResponseMessage>, Task<HttpResponseMessage>>? wait = null)
    {
        var pending = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", body, user));
        var id = pending["id"]!.GetValue<Guid>();
        var approve = host.SendAsync(HttpMethod.Post, $"/requests/{id}/approve", new { version = pending["version"]!.GetValue<long>() });
        return (id, wait is null ? await approve : await wait(approve));
    }

    private static async Task<(string Status, string? Code)> StatusAsync(HttpResponseMessage response)
    {
        var view = await ServiceFixtureHost.JsonAsync(response);
        return (view["status"]!.GetValue<string>(), view["failureCode"]?.GetValue<string>());
    }

    private static async Task<List<ExternalHolding>> HoldingsAsync(ServiceFixtureHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.ExternalHoldings.AsNoTracking().OrderBy(h => h.ExternalEntryKey).ToListAsync(Ct);
    }

    private static async Task<OwnershipResult> ResolveAsync(ServiceFixtureHost host, string path,
        Func<Task<ManagerOwnershipSnapshot>, Task<ManagerOwnershipSnapshot>>? wait = null)
    {
        var services = await host.Services.GetRequiredService<ManagerOwnership>().LoadServicesAsync(Ct);
        var load = ManagerOwnership.LoadSnapshotAsync(services, "movie", Ct);
        var snapshot = wait is null ? await load : await wait(load);
        return Assert.Single(await snapshot.ResolveAsync([new OwnershipQuery(path, new Dictionary<string, string>())], Ct));
    }

    private static async Task<Dictionary<Guid, (bool DryRun, string? Reason)>> RuleStatesAsync(ServiceFixtureHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.CleanupRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => (r.DryRun, r.DryRunReason), Ct);
    }

    private static async Task<Dictionary<string, string>> PointsAsync(ServiceFixtureHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.ExternalServices.AsNoTracking().ToDictionaryAsync(s => s.Name, s => s.Points, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throwing_slow_and_invalid_bookshop_answers_fail_the_send_and_keep_the_holdings_with_one_notice_for_the_addon(DatabaseKind kind)
    {
        var builtIn = new FailingBuiltInBackend();
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, s => s.AddSingleton<IBuiltInRequestBackend>(builtIn));
        var shop = await host.BookshopAsync();
        await using (var db = await host.ContextAsync())
        {
            var service = new ExternalService
            {
                AddonId = FailingBuiltInBackend.Addon, Kind = FailingBuiltInBackend.ServiceKind, Name = "Built-in", BaseUrl = "http://builtin.example.org",
                SecretEncrypted = "", Points = ServiceRules.RequestBackend, CreatedAt = host.Clock.GetUtcNow(),
            };
            db.ExternalServices.Add(service);
            db.ExternalServiceTargets.Add(new ExternalServiceTarget
            {
                ServiceId = service.Id, ContentKind = "movie", Name = "Built-in", Quality = "standard", IsDefault = false, CreatedAt = host.Clock.GetUtcNow(),
            });
            await db.SaveChangesAsync(Ct);
        }
        var jane = await host.UserAsync("jane");
        await host.StateAsync(new
        {
            holdings = new[] { new { entryKey = "b-7", contentKind = "movie", catalogueIds = new Dictionary<string, string> { ["bookdb"] = "elsewhere" }, qualityKey = "standard" } },
        });
        var first = await host.HoldingsSync.RunAsync(Ct);
        Assert.Equal((1, shop), (first.Inserted, Assert.Single(first.InstancesSynced)));
        var synced = Assert.Single(await HoldingsAsync(host));
        // The shop holds another title now, but every failing answer keeps the stored holding.
        await host.StateAsync(new
        {
            holdings = new[] { new { entryKey = "b-8", contentKind = "movie", catalogueIds = new Dictionary<string, string> { ["bookdb"] = "other" }, qualityKey = "standard" } },
        });

        var sends = new List<(string, string?)>();
        await host.StateAsync(Modes("bookshop.send", "throw"));
        sends.Add(await StatusAsync((await RequestAndApproveAsync(host, jane, Movie("bookdb:pocket-guide"))).Approve));
        await host.StateAsync(Modes("bookshop.send", "badKey"));
        sends.Add(await StatusAsync((await RequestAndApproveAsync(host, jane, Show("harbour", 1))).Approve));
        await host.StateAsync(Modes("bookshop.send", "slow"));
        sends.Add(await StatusAsync((await RequestAndApproveAsync(host, jane, Show("long-road", 1), host.AdvanceUntilAsync)).Approve));

        var holdings = new List<Snugshelf.Integrations.Sync.HoldingsSyncResult>();
        await host.StateAsync(Modes("bookshop.holdings", "throw"));
        holdings.Add(await host.HoldingsSync.RunAsync(Ct));
        await host.StateAsync(Modes("bookshop.holdings", "badKey"));
        holdings.Add(await host.HoldingsSync.RunAsync(Ct));
        await host.StateAsync(Modes("bookshop.holdings", "slow"));
        holdings.Add(await host.AdvanceUntilAsync(host.HoldingsSync.RunAsync(Ct)));

        Assert.Equal([("failed", HandlerFailed), ("failed", HandlerFailed), ("failed", HandlerFailed)], sends);
        await using (var db = await host.ContextAsync())
        {
            var rows = await db.MediaRequests.AsNoTracking().ToListAsync(Ct);
            Assert.All(rows, r => Assert.Equal((MediaRequestStatus.Failed, HandlerFailed, (string?)null), (r.Status, r.FailureCode, r.ExternalEntryKey)));
            Assert.Equal(3, rows.Count);
        }
        foreach (var result in holdings)
        {
            Assert.Empty(result.InstancesSynced);
            Assert.Equal(new[] { shop, builtIn.ServiceIdSeen }.Order(), result.InstancesFailed.Order());
            Assert.Equal((0, 0, 0), (result.Inserted, result.Updated, result.Deleted));
        }
        var kept = Assert.Single(await HoldingsAsync(host));
        Assert.Equal((synced.Id, "b-7", synced.SyncedAt), (kept.Id, kept.ExternalEntryKey, kept.SyncedAt));
        // Built-ins run unwrapped and never raise the notice; the addon raises it once.
        var notice = Assert.Single(await host.WaitForNoticesAsync(HandlerFailed));
        Assert.Equal(ServiceFixtureHost.FullId, notice.Scope);

        await host.StateAsync(NoModes);
        var healthy = await host.HoldingsSync.RunAsync(Ct);
        Assert.Equal((1, 1, shop), (healthy.Inserted, healthy.Deleted, Assert.Single(healthy.InstancesSynced)));
        Assert.Equal("b-8", Assert.Single(await HoldingsAsync(host)).ExternalEntryKey);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throwing_slow_and_invalid_vault_answers_leave_ownership_unknown_and_fail_the_step_without_deleting(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var library = (await host.Host.CreateLibraryAsync("Movies", Snugshelf.IntegrationTests.Metadata.ItemHost.Movies, host.Host.Folder("movies"))).Id;
        var folder = await host.LibraryFolderAsync(library);
        await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false });
        var films = new[] { await host.MovieAsync(library, "One (2001)"), await host.MovieAsync(library, "Two (2002)"), await host.MovieAsync(library, "Three (2003)") };
        await host.StateAsync(new { vaultFiles = films.Select((f, i) => VaultFile(f.Path, $"e-{i}", $"f-{i}", monitored: false)).ToArray() });
        var notMonitored = await host.RuleAsync("not-monitored", CleanupAction.NotifyOnly,
            And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false)), library, armed: false);
        var delete = await host.RuleAsync("delete", CleanupAction.DeleteViaManager, And(AddedOver(30)), library, armed: true);

        Assert.Equal(films.Select(f => f.ItemId).Order(), (await host.Host.Matcher().MatchAsync(notMonitored, null, Ct)).Select(m => m.ItemId).Order());
        var owned = await ResolveAsync(host, films[0].Path);
        Assert.Equal((OwnershipStatus.Owned, "e-0", "f-0"), (owned.Status, owned.EntryKey, owned.FileKey));

        await host.StateAsync(Modes("vault.snapshot", "throw"));
        var thrownMatches = await host.Host.Matcher().MatchAsync(notMonitored, null, Ct);
        var thrownOwner = await ResolveAsync(host, films[0].Path);
        await host.StateAsync(Modes("vault.resolve", "badKey"));
        var badKeyOwner = await ResolveAsync(host, films[0].Path);
        await host.StateAsync(Modes("vault.snapshot", "slow"));
        var slowOwner = await ResolveAsync(host, films[0].Path, host.AdvanceUntilAsync);

        Assert.Empty(thrownMatches);
        Assert.All(new[] { thrownOwner, badKeyOwner, slowOwner }, o => Assert.Equal((OwnershipStatus.Unknown, (string?)null), (o.Status, o.EntryKey)));

        var steps = new List<Snugshelf.Cleanup.Runs.CleanupStepLoopResult>();
        await host.StateAsync(Modes("vault.delete", "throw"));
        steps.Add(await host.RunCandidateAsync(await host.ExecutingCandidateAsync(delete, films[0].ItemId, library)));
        await host.StateAsync(Modes("vault.entry-files", "badKey"));
        steps.Add(await host.RunCandidateAsync(await host.ExecutingCandidateAsync(delete, films[1].ItemId, library)));
        await host.StateAsync(Modes("vault.entry-files", "slow"));
        var slowCandidate = await host.ExecutingCandidateAsync(delete, films[2].ItemId, library);
        steps.Add(await host.AdvanceUntilAsync(host.RunCandidateAsync(slowCandidate)));

        Assert.All(steps, s => Assert.Equal((false, CleanupErrors.ArrUnavailable, 0), (s.Succeeded, s.FailedCode, s.FilesDeleted.Count)));
        Assert.All(films, f => Assert.True(File.Exists(f.Path), f.Path));
        Assert.Equal(["f-0", "f-1", "f-2"], (await host.StoreAsync("vault:files"))!.AsArray().Select(f => f!["fileKey"]!.GetValue<string>()));
        var notice = Assert.Single(await host.WaitForNoticesAsync(HandlerFailed));
        Assert.Equal(ServiceFixtureHost.FullId, notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_the_full_fixture_disabled_requests_refuse_and_its_requests_and_holdings_stay_as_they_were(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var shop = await host.BookshopAsync();
        var jane = await host.UserAsync("jane");
        var pending = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Movie("bookdb:pocket-guide"), jane));
        await host.SwitchAsync("shop-down");
        var (failed, failedApprove) = await RequestAndApproveAsync(host, jane, Show("long-road", 1));
        Assert.Equal(("failed", "org.example.full.shop_down"), await StatusAsync(failedApprove));
        await host.SwitchAsync("shop-down", on: false);
        var (sent, sentApprove) = await RequestAndApproveAsync(host, jane, Show("harbour", 1));
        Assert.Equal(("sent", (string?)null), await StatusAsync(sentApprove));
        await host.StateAsync(new
        {
            holdings = new[] { new { entryKey = "b-7", contentKind = "series", catalogueIds = new Dictionary<string, string> { ["bookdb"] = "long-road" }, qualityKey = "standard", heldSeasons = new[] { 1, 2 } } },
        });
        await host.HoldingsSync.RunAsync(Ct);
        var heldBefore = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road", userId: jane));
        Assert.Equal("requested", heldBefore["availability"]!["standard"]!["state"]!.GetValue<string>());
        List<MediaRequest> before;
        await using (var db = await host.ContextAsync())
            before = await db.MediaRequests.AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct);
        var holdingBefore = Assert.Single(await HoldingsAsync(host));

        await host.RestartAsync(fullEnabled: false);

        // No active request backend at all: both catalogues answer feature.unavailable and nothing is requestable.
        foreach (var catalogueId in new[] { "bookdb:pocket-guide", "tmdb:603" })
        {
            var title = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/" + catalogueId, userId: jane));
            Assert.Equal((false, false), (title["requestable"]!.GetValue<bool>(), title["rights"]!["hasDefaultTarget"]!.GetValue<bool>()));
            Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable),
                await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Post, "/requests", Movie(catalogueId), jane)));
        }
        var pendingId = pending["id"]!.GetValue<Guid>();
        Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable), await ServiceFixtureHost.ProblemAsync(
            await host.SendAsync(HttpMethod.Post, $"/requests/{pendingId}/approve", new { version = pending["version"]!.GetValue<long>() })));
        Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable),
            await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Post, $"/requests/{failed}/retry")));

        // The syncs skip the service: the sent request keeps its state and the holding its row, which reads as not held.
        var requestSync = await host.RequestSync.RunAsync(Ct);
        var holdingsSync = await host.HoldingsSync.RunAsync(Ct);
        Assert.Equal((0, 0, 0, 0), (requestSync.Available, requestSync.Failed, requestSync.Checked, requestSync.InstancesFailed.Count));
        Assert.Equal((0, 0, 0, 0), (holdingsSync.InstancesSynced.Count, holdingsSync.InstancesFailed.Count, holdingsSync.Inserted, holdingsSync.Deleted));
        await using (var db = await host.ContextAsync())
        {
            var after = await db.MediaRequests.AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct);
            Assert.Equal(
                before.Select(r => (r.Id, r.Status, r.Version, r.FailureCode, r.ServiceId, r.ExternalEntryKey)),
                after.Select(r => (r.Id, r.Status, r.Version, r.FailureCode, r.ServiceId, r.ExternalEntryKey)));
            Assert.Equal((MediaRequestStatus.Sent, (Guid?)shop, "b-1"), after.Where(r => r.Id == sent).Select(r => (r.Status, r.ServiceId, r.ExternalEntryKey)).Single());
        }
        var holdingAfter = Assert.Single(await HoldingsAsync(host));
        Assert.Equal((holdingBefore.Id, holdingBefore.SyncedAt), (holdingAfter.Id, holdingAfter.SyncedAt));
        var heldAfter = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:long-road", userId: jane));
        Assert.Equal("none", heldAfter["availability"]!["standard"]!["state"]!.GetValue<string>());

        // An active built-in backend with a movie target does not serve bookdb: no_target, while its own catalogue becomes requestable.
        await using (var db = await host.ContextAsync())
        {
            var radarr = new ExternalService
            {
                AddonId = "snugshelf.arr", Kind = "radarr", Name = "Radarr", BaseUrl = "http://radarr.example.org", SecretEncrypted = "",
                Points = "request-backend,media-manager", CreatedAt = host.Clock.GetUtcNow(),
            };
            db.ExternalServices.Add(radarr);
            db.ExternalServiceTargets.Add(new ExternalServiceTarget
            {
                ServiceId = radarr.Id, ContentKind = "movie", Name = "HD", Quality = "standard", IsDefault = false,
                Settings = """{"qualityProfileId":6,"rootFolderPath":"/movies"}""", CreatedAt = host.Clock.GetUtcNow(),
            });
            await db.SaveChangesAsync(Ct);
        }
        var bookdb = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/bookdb:pocket-guide", userId: jane));
        var tmdb = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/tmdb:603", userId: jane));
        Assert.Equal((false, true), (bookdb["requestable"]!.GetValue<bool>(), tmdb["requestable"]!.GetValue<bool>()));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.NoTarget),
            await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Post, "/requests", Movie("bookdb:pocket-guide"), jane)));
        await using (var db = await host.ContextAsync())
            Assert.Equal(before.Count, await db.MediaRequests.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_the_full_fixture_disabled_its_vault_row_holds_deletion_rules_back_until_the_admin_arms_them_again(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var library = (await host.Host.CreateLibraryAsync("Movies", Snugshelf.IntegrationTests.Metadata.ItemHost.Movies, host.Host.Folder("movies"))).Id;
        var folder = await host.LibraryFolderAsync(library);
        var vault = await host.ServiceAsync(ServiceFixtureHost.Vault, new { roots = new[] { folder }, removeEntry = false }, "Vault");
        var secret = await host.WebhookSecretAsync(vault);
        var film = await host.MovieAsync(library, "Film (2020)");
        await host.StateAsync(new { vaultFiles = new[] { VaultFile(film.Path, "e-1", "f-1", monitored: false) } });
        var viaVault = await host.RuleAsync("via-vault", CleanupAction.DeleteViaManager, And(AddedOver(30)), library, armed: false);
        var monitored = await host.RuleAsync("monitored", CleanupAction.NotifyOnly,
            And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false)), library, armed: false);
        var plain = await host.RuleAsync("plain", CleanupAction.NotifyOnly, And(AddedOver(30)), library, armed: true);
        foreach (var rule in new[] { viaVault, monitored })
            Assert.False((await ServiceFixtureHost.JsonAsync(await host.Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm")))["dryRun"]!.GetValue<bool>());
        Assert.Equal([film.ItemId], (await host.Host.Matcher().MatchAsync(monitored, null, Ct)).Select(m => m.ItemId));
        await using (var db = await host.ContextAsync())
        {
            db.ExternalServices.Add(new ExternalService
            {
                AddonId = ServiceFixtureHost.FullId, Kind = "oldshop", Name = "Old", BaseUrl = "http://old.example.org", SecretEncrypted = "",
                Points = "request-backend,media-manager", CreatedAt = host.Clock.GetUtcNow(),
            });
            await db.SaveChangesAsync(Ct);
        }

        await host.RestartAsync(fullEnabled: false);

        // Start step cleanup-manager-unavailable: the armed manager rules go to DryRun with a notice each, the plain rule stays armed.
        var states = await RuleStatesAsync(host);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), states[viaVault.Id]);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), states[monitored.Id]);
        Assert.Equal((false, (string?)null), states[plain.Id]);
        Assert.Equal(new[] { viaVault.Id, monitored.Id }.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal),
            (await host.NoticesAsync(CleanupDryRunReasons.ManagerUnavailable)).Select(n => n.Scope).Order(StringComparer.Ordinal));
        foreach (var rule in new[] { viaVault, monitored })
        {
            Assert.Equal(CleanupErrors.RuleManagerUnavailable,
                await ProblemCodeAsync(await host.Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"), HttpStatusCode.Conflict));
        }
        // Rows of a disabled addon keep their points (D12).
        var kept = await PointsAsync(host);
        Assert.Equal(("media-manager", "request-backend,media-manager"), (kept["Vault"], kept["Old"]));

        // Monitored is unknown, the vault-owned file is never resolved None, an Executing candidate fails retryably, nothing is deleted.
        Assert.Empty(await host.Host.Matcher().MatchAsync(await host.RuleRowAsync(monitored.Id), null, Ct));
        var services = await host.Services.GetRequiredService<ManagerOwnership>().LoadServicesAsync(Ct);
        var snapshot = await ManagerOwnership.LoadSnapshotAsync(services, "movie", Ct);
        Assert.False(snapshot.Complete);
        Assert.Equal(OwnershipStatus.Unknown, Assert.Single(await snapshot.ResolveAsync([new OwnershipQuery(film.Path, new Dictionary<string, string>())], Ct)).Status);
        var executing = await host.RuleAsync("executing", CleanupAction.DeleteViaManager, And(AddedOver(30)), library, armed: true);
        var candidate = await host.ExecutingCandidateAsync(executing, film.ItemId, library);
        var result = await host.RunCandidateAsync(candidate);
        Assert.Equal((false, CleanupErrors.ArrUnavailable), (result.Succeeded, result.FailedCode));
        var row = await host.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable), (row.State, row.LastError));
        Assert.True(File.Exists(film.Path));

        // A pending action of the vault is skipped without counting an attempt.
        Guid duty;
        await using (var db = await host.ContextAsync())
        {
            var action = new ExternalPendingAction { ServiceId = vault, ActionKind = "forget", Payload = """{"entryKey":"e-1"}""", CreatedAt = host.Clock.GetUtcNow() };
            db.ExternalPendingActions.Add(action);
            await db.SaveChangesAsync(Ct);
            duty = action.Id;
        }
        var outcome = await host.Services.GetRequiredService<ICleanupUnmonitors>().ProcessPendingAsync(Ct);
        Assert.Equal((0, 0), (outcome.Done, outcome.Failed));
        await using (var db = await host.ContextAsync())
        {
            var open = await db.ExternalPendingActions.AsNoTracking().SingleAsync(a => a.Id == duty, Ct);
            Assert.Equal((0, (string?)null), (open.Attempts, open.LastError));
        }
        // The webhook of a service of an unavailable addon answers like an unknown service.
        Assert.Equal((HttpStatusCode.Unauthorized, "service.webhook_unauthorized"),
            await ServiceFixtureHost.ProblemAsync(await host.HookAsync(vault, secret, new { folders = new[] { folder } })));

        await host.RestartAsync(fullEnabled: true);

        // Back: the rules stay in DryRun (D145 (4)), the row of a kind no longer registered lost its points, arming works again.
        var back = await RuleStatesAsync(host);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), back[viaVault.Id]);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), back[monitored.Id]);
        var reconciled = await PointsAsync(host);
        Assert.Equal(("media-manager", ""), (reconciled["Vault"], reconciled["Old"]));
        // The start resumes the open duty through the vault, which forgets the entry.
        await host.Host.WaitForIdleAsync(Snugshelf.Core.Jobs.JobKinds.CleanupRun);
        await using (var db = await host.ContextAsync())
            Assert.False(await db.ExternalPendingActions.AnyAsync(a => a.Id == duty, Ct));
        Assert.False((await host.StoreAsync("vault:files"))![0]!["monitored"]!.GetValue<bool>());
        Assert.False((await ServiceFixtureHost.JsonAsync(await host.Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{viaVault.Id}/arm")))["dryRun"]!.GetValue<bool>());
    }
}

/// <summary>
/// A built-in request backend (unwrapped, unlike one of an addon) for movies of the <c>tmdb</c> catalogue whose holdings list always
/// fails with its own code: a built-in failure counts as not answering and raises no addon notice.
/// </summary>
internal sealed class FailingBuiltInBackend : IBuiltInRequestBackend
{
    public const string Addon = "org.example.builtin";

    public const string ServiceKind = "shelf";

    public Guid ServiceIdSeen { get; private set; }

    public string AddonId => Addon;

    public string Kind => ServiceKind;

    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport => [new(ServiceRules.Movie, ["tmdb"], [], [])];

    public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

    public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
        Task.FromResult(RequestSendOutcome.Failed("down", "The built-in shelf is down."));

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable("down"));

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable("down"));

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ServiceIdSeen = service.Id;
        return Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable("down"));
    }

    public string? HoldingQuality(HoldingQualityInput input) => null;
}
