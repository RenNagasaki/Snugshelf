using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Registries;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// <see cref="IAddonServices"/> (decision 1 and 14 of plan <c>m8-ext-requests-managers</c>): rows of the calling addon only,
/// points from the registries, the secret under the *arr purpose, the hashed webhook secret, the change protocol shared
/// with the *arr service (participants by point), target validation through the backend and the delete refusal. Addons
/// are <see cref="RegistryCaseAddon"/> installed in the test: <c>shop</c> both points, <c>feed</c> request backend only,
/// <c>vault</c> media manager only, all for movies. Both providers.
/// </summary>
public sealed class AddonServicesTests(PostgresFixture postgres)
{
    private const string A = "org.example.svc-a";
    private const string B = "org.example.svc-b";
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingParticipant : IExternalServiceChangeParticipant
    {
        public List<ExternalServiceChange> Applied { get; } = [];

        public IReadOnlyList<string> LockKeys(ExternalServiceChange change) => [];

        public Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Applied.Add(change);
            return Task.FromResult<string?>(null);
        }
    }

    private static async Task InstallAsync(TestDatabase db, string addonId, RegistryCaseSpec spec, string mode = "ok")
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(AddonServicesTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        var labels = new JsonObject();
        foreach (var kind in spec.Backends ?? [])
            labels["requestBackends." + kind] = kind;
        foreach (var kind in spec.Managers ?? [])
            labels["mediaManagers." + kind] = kind;
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), labels.ToJsonString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, RegistryCaseSpec.FileName), JsonSerializer.Serialize(spec, RegistryCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, RegistryCaseSpec.ModeFile), mode, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.5 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(RegistryCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Service case" },
            ["contributes"] = new JsonObject
            {
                ["requestBackends"] = new JsonArray([.. (spec.Backends ?? []).Select(k => (JsonNode)k)]),
                ["mediaManagers"] = new JsonArray([.. (spec.Managers ?? []).Select(k => (JsonNode)k)]),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private async Task<ItemHost> StartAsync(DatabaseKind kind, RecordingParticipant? participant = null, string mode = "ok")
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["shop", "feed"], ["shop", "vault"]), mode);
        await InstallAsync(db, B, new RegistryCaseSpec(["shop"]));
        return await AddonFixtures.StartAsync(db, s =>
        {
            if (participant is not null)
                s.AddSingleton<IExternalServiceChangeParticipant>(participant);
        });
    }

    private static IAddonServices ServicesOf(ItemHost host, string addonId) =>
        host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Single(a => a.Id == addonId).Services.GetRequiredService<IAddonServices>();

    private static ServiceInput Input(string kind, string name = "Shop", string baseUrl = "http://shop.example.org", string settings = "{}",
        string? secret = null) => new(kind, name, baseUrl, settings, secret);

    private static async Task<string> RefusedAsync(Func<Task> call) => (await Assert.ThrowsAsync<AddonServiceException>(call)).Code;

    private static async Task<ExternalService> RowAsync(ItemHost host, Guid id)
    {
        await using var db = await host.ContextAsync();
        return await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
    }

    private static CleanupRule ArmedRule(string name) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = T0, GraceDays = 7, Action = CleanupAction.DeleteViaManager,
        Scope = CleanupScope.Movie, Conditions = CleanupConditions.Write(And(AddedOver(30))), CreatedAt = T0, ChangedAt = T0,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_member_sees_only_rows_of_the_calling_addon(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var b = ServicesOf(host, B);
        var mine = await a.CreateAsync(Input("shop", secret: "s3cret"), Ct);
        var target = await a.CreateTargetAsync(mine.Id, new ServiceTargetInput(ServiceRules.Movie, "Main", ServiceRules.Standard, false, "{}"), Ct);
        var theirs = await b.CreateAsync(Input("shop", name: "Other shop"), Ct);
        var targetInput = new ServiceTargetInput(ServiceRules.Movie, "Changed", ServiceRules.Standard, false, "{}");

        Assert.Null(await b.GetAsync(mine.Id, Ct));
        Assert.Equal([theirs.Id], (await b.ListAsync(null, Ct)).Select(s => s.Id));
        Assert.Equal([mine.Id], (await a.ListAsync("shop", Ct)).Select(s => s.Id));
        Assert.Empty(await a.ListAsync("feed", Ct));
        const string NotFound = AddonServiceCodes.NotFound;
        Assert.Equal(NotFound, await RefusedAsync(() => b.UpdateAsync(mine.Id, Input("shop", name: "Taken"), mine.Version, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.DeleteAsync(mine.Id, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.ReadSecretAsync(mine.Id, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.IssueWebhookSecretAsync(mine.Id, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.ListTargetsAsync(mine.Id, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.CreateTargetAsync(mine.Id, targetInput, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.UpdateTargetAsync(mine.Id, target.Id, targetInput, target.Version, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => b.DeleteTargetAsync(mine.Id, target.Id, Ct)));
        Assert.Equal(NotFound, await RefusedAsync(() => a.UpdateTargetAsync(mine.Id, Guid.NewGuid(), targetInput, 0, Ct)));
        Assert.Equal(AddonServiceCodes.KindUnknown, await RefusedAsync(() => b.CreateAsync(Input("vault"), Ct)));
        Assert.Equal(AddonServiceCodes.KindUnknown, await RefusedAsync(() => a.CreateAsync(Input("nope"), Ct)));

        // The *arr routes do not reach addon rows either.
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/integrations/arr/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{target.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{target.Id}",
            new { name = "Hijacked", qualityProfileId = 1, rootFolderPath = "/movies", version = target.Version })).StatusCode);

        Assert.Equal(("Shop", "s3cret", "Main"), ((await a.GetAsync(mine.Id, Ct))!.Name, await a.ReadSecretAsync(mine.Id, Ct),
            Assert.Single(await a.ListTargetsAsync(mine.Id, Ct)).Name));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_stores_the_registered_points_and_the_secret_and_an_update_without_secret_keeps_it(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);

        var shop = await a.CreateAsync(Input("shop", baseUrl: "http://shop.example.org:8080/api/", settings: """{"folders":["/movies"]}""",
            secret: "s3cret"), Ct);
        var feed = await a.CreateAsync(Input("feed", name: "Feed"), Ct);
        var vault = await a.CreateAsync(Input("vault", name: "Vault"), Ct);

        Assert.Equal(("shop", "Shop", "http://shop.example.org:8080/api", """{"folders":["/movies"]}""", true, false),
            (shop.Kind, shop.Name, shop.BaseUrl, shop.SettingsJson, shop.HasSecret, shop.HasWebhookSecret));
        Assert.Equal([ServiceRules.RequestBackend, ServiceRules.MediaManager], shop.Points);
        Assert.Equal([ServiceRules.RequestBackend], feed.Points);
        Assert.Equal([ServiceRules.MediaManager], vault.Points);
        Assert.Equal(("request-backend,media-manager", "request-backend", "media-manager"),
            ((await RowAsync(host, shop.Id)).Points, (await RowAsync(host, feed.Id)).Points, (await RowAsync(host, vault.Id)).Points));
        var stored = await RowAsync(host, shop.Id);
        Assert.NotEqual("s3cret", stored.SecretEncrypted);
        Assert.Equal("s3cret", host.Host.Services.GetRequiredService<ArrSecrets>().UnprotectApiKey(stored.SecretEncrypted));
        Assert.Equal((false, null), (feed.HasSecret, await a.ReadSecretAsync(feed.Id, Ct)));
        Assert.Equal(["Feed", "Shop", "Vault"], (await a.ListAsync(null, Ct)).Select(s => s.Name));

        var renamed = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", baseUrl: shop.BaseUrl, settings: shop.SettingsJson), shop.Version, Ct);
        Assert.Equal(("Renamed", true, "s3cret", shop.Version + 1), (renamed.Name, renamed.HasSecret, await a.ReadSecretAsync(shop.Id, Ct), renamed.Version));
        var rekeyed = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", baseUrl: shop.BaseUrl, secret: "n3w"), renamed.Version, Ct);
        Assert.Equal(("n3w", "{}"), (await a.ReadSecretAsync(shop.Id, Ct), rekeyed.SettingsJson));

        Assert.Equal(AddonServiceCodes.Conflict, await RefusedAsync(() => a.UpdateAsync(shop.Id, Input("shop"), renamed.Version, Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.UpdateAsync(shop.Id, Input("feed"), rekeyed.Version, Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", name: " "), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", name: new string('n', 201)), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", baseUrl: "ftp://shop.example.org"), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", baseUrl: "http://shop.example.org/?a=1"), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", settings: "[1]"), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", settings: "{"), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateAsync(Input("shop", secret: " "), Ct)));
        Assert.Equal(3, (await a.ListAsync(null, Ct)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_webhook_secret_is_returned_plain_once_and_stored_hashed(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var shop = await a.CreateAsync(Input("shop"), Ct);

        var first = await a.IssueWebhookSecretAsync(shop.Id, Ct);
        var firstHash = (await RowAsync(host, shop.Id)).WebhookSecretHash;
        var second = await a.IssueWebhookSecretAsync(shop.Id, Ct);
        var secondHash = (await RowAsync(host, shop.Id)).WebhookSecretHash;

        Assert.Equal((43, 43), (first.Length, second.Length));
        Assert.True(first.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), first);
        Assert.NotEqual(first, second);
        Assert.Equal((ServiceWebhookSecrets.Hash(first), ServiceWebhookSecrets.Hash(second)), (firstHash, secondHash));
        Assert.Equal((false, true, true), (ServiceWebhookSecrets.Matches(secondHash, first), ServiceWebhookSecrets.Matches(secondHash, second),
            ServiceWebhookSecrets.Matches(secondHash, second)));
        Assert.Equal((false, false), (ServiceWebhookSecrets.Matches(null, second), ServiceWebhookSecrets.Matches(secondHash, second + "x")));
        Assert.True((await a.GetAsync(shop.Id, Ct))!.HasWebhookSecret);

        await using var db = await host.ContextAsync();
        var audits = await db.SecurityAudits.AsNoTracking().Where(x => x.Kind == SecurityAuditKind.ServiceWebhookSecretIssued).ToListAsync(Ct);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, x =>
        {
            var detail = JsonNode.Parse(x.Detail)!.AsObject();
            Assert.Equal((A, shop.Id.ToString(), 2, (Guid?)null, (Guid?)null, (string?)null),
                ((string?)detail["addonId"], (string?)detail["serviceId"], detail.Count, x.ActorId, x.UserId, x.Ip));
            Assert.DoesNotContain(first, x.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(second, x.Detail, StringComparison.Ordinal);
        });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Participants_run_on_base_url_and_ownership_settings_changes_and_not_on_a_rename(DatabaseKind kind)
    {
        var participant = new RecordingParticipant();
        await using var host = await StartAsync(kind, participant);
        var a = ServicesOf(host, A);

        var shop = await a.CreateAsync(Input("shop", settings: """{"a":1,"b":2}"""), Ct);
        var renamed = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", settings: """{"a":1,"b":2}""", secret: "s"), shop.Version, Ct);
        var reordered = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", settings: """{"b":2,"a":1}"""), renamed.Version, Ct);
        await a.IssueWebhookSecretAsync(shop.Id, Ct);
        reordered = (await a.GetAsync(shop.Id, Ct))!;
        var moved = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", baseUrl: "http://other.example.org", settings: """{"b":2,"a":1}"""),
            reordered.Version, Ct);
        var resettled = await a.UpdateAsync(shop.Id, Input("shop", name: "Renamed", baseUrl: "http://other.example.org", settings: """{"a":3}"""),
            moved.Version, Ct);
        var feed = await a.CreateAsync(Input("feed", name: "Feed", settings: """{"a":1}"""), Ct);
        await a.UpdateAsync(feed.Id, Input("feed", name: "Feed", settings: """{"a":2}"""), feed.Version, Ct);
        await a.DeleteAsync(shop.Id, Ct);

        const string Both = "request-backend,media-manager";
        Assert.Equal(
            [
                (ExternalServiceChangeKind.Created, shop.Id, A, "shop", Both, "Movie", false, false),
                (ExternalServiceChangeKind.Updated, shop.Id, A, "shop", Both, "Movie", true, false),
                (ExternalServiceChangeKind.Updated, shop.Id, A, "shop", Both, "Movie", false, true),
                (ExternalServiceChangeKind.Created, feed.Id, A, "feed", "request-backend", "Movie", false, false),
                (ExternalServiceChangeKind.Deleted, shop.Id, A, "shop", Both, "Movie", false, false),
            ],
            participant.Applied.Select(c => (c.Change, c.ServiceId, c.AddonId, c.Kind, string.Join(',', c.Points), string.Join(',', c.ContentKinds),
                c.BaseUrlChanged, c.SettingsChanged)));
        Assert.Equal("{\"a\":3}", resettled.SettingsJson);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_request_backend_only_service_moves_no_rule_and_a_manager_only_service_drops_no_holdings(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var rule = ArmedRule("Delete through the manager");
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRules.Add(rule);
            db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = library.Id });
            await db.SaveChangesAsync(Ct);
        }
        async Task<(bool DryRun, string? Reason)> RuleAsync()
        {
            await using var db = await host.ContextAsync();
            var row = await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == rule.Id, Ct);
            return (row.DryRun, row.DryRunReason);
        }
        async Task<List<Guid>> HoldersAsync()
        {
            await using var db = await host.ContextAsync();
            return await db.ExternalHoldings.AsNoTracking().OrderBy(h => h.ExternalEntryKey).Select(h => h.ServiceId).ToListAsync(Ct);
        }

        var feed = await a.CreateAsync(Input("feed", name: "Feed"), Ct);
        Assert.Equal((false, null), await RuleAsync());

        var vault = await a.CreateAsync(Input("vault", name: "Vault"), Ct);
        Assert.Equal((true, CleanupDryRunReasons.ArrChanged), await RuleAsync());
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal([CleanupRuleTransitions.NoticeScope(rule.Id)],
                await db.AdminNotices.Where(n => n.Code == CleanupDryRunReasons.ArrChanged).Select(n => n.Scope).ToListAsync(Ct));
            db.ExternalHoldings.Add(new ExternalHolding { ServiceId = feed.Id, ExternalEntryKey = "1", ContentKind = "movie", QualityKey = "7", SyncedAt = T0 });
            db.ExternalHoldings.Add(new ExternalHolding { ServiceId = vault.Id, ExternalEntryKey = "2", ContentKind = "movie", QualityKey = "7", SyncedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        await a.UpdateAsync(vault.Id, Input("vault", name: "Vault", baseUrl: "http://vault.example.org"), vault.Version, Ct);
        Assert.Equal([feed.Id, vault.Id], await HoldersAsync());

        await a.UpdateAsync(feed.Id, Input("feed", name: "Feed", baseUrl: "http://feed.example.org"), feed.Version, Ct);
        Assert.Equal([vault.Id], await HoldersAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Targets_are_validated_by_the_backend_and_a_new_default_clears_every_other_one(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var b = ServicesOf(host, B);
        var shop = await a.CreateAsync(Input("shop"), Ct);
        var vault = await a.CreateAsync(Input("vault", name: "Vault"), Ct);
        var other = await b.CreateAsync(Input("shop", name: "Other shop"), Ct);
        static ServiceTargetInput Target(string name, bool isDefault, string quality = ServiceRules.Standard, string content = ServiceRules.Movie,
            string settings = """{"profile":1}""") => new(content, name, quality, isDefault, settings);
        var arr = new ExternalService
        {
            AddonId = ArrAddon.AddonId, Kind = ArrAddon.Radarr, Name = "Radarr", BaseUrl = "http://radarr.example.org",
            SecretEncrypted = string.Empty, Points = "request-backend,media-manager", CreatedAt = T0,
        };
        var arrTarget = new ExternalServiceTarget
        {
            ServiceId = arr.Id, ContentKind = "movie", Name = "Radarr default", Quality = "standard", IsDefault = true, CreatedAt = T0,
        };
        await using (var db = await host.ContextAsync())
        {
            db.ExternalServices.Add(arr);
            db.ExternalServiceTargets.Add(arrTarget);
            await db.SaveChangesAsync(Ct);
        }
        var otherUhd = await b.CreateTargetAsync(other.Id, Target("Other uhd", true, ServiceRules.Uhd), Ct);
        async Task<List<(string Name, bool IsDefault, long Version)>> AllTargetsAsync()
        {
            await using var db = await host.ContextAsync();
            var rows = await db.ExternalServiceTargets.AsNoTracking().ToListAsync(Ct);
            return [.. rows.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => (t.Name, t.IsDefault, t.Version))];
        }

        var main = await a.CreateTargetAsync(shop.Id, Target(" Main ", true), Ct);
        Assert.Equal((shop.Id, "movie", "Main", "standard", true, """{"profile":1}"""),
            (main.ServiceId, main.ContentKind, main.Name, main.Quality, main.IsDefault, main.SettingsJson));
        Assert.Equal([("Main", true, main.Version), ("Other uhd", true, otherUhd.Version), ("Radarr default", false, arrTarget.Version + 1)],
            await AllTargetsAsync());

        var second = await a.CreateTargetAsync(shop.Id, Target("Second", true), Ct);
        var uhd = await a.CreateTargetAsync(shop.Id, Target("Uhd", true, ServiceRules.Uhd), Ct);
        Assert.Equal([("Main", false, main.Version + 1), ("Other uhd", false, otherUhd.Version + 1), ("Radarr default", false, arrTarget.Version + 1),
            ("Second", true, second.Version), ("Uhd", true, uhd.Version)], await AllTargetsAsync());

        Assert.Equal(AddonServiceCodes.Conflict, await RefusedAsync(() => a.UpdateTargetAsync(shop.Id, main.Id, Target("Main", true), main.Version, Ct)));
        var promoted = await a.UpdateTargetAsync(shop.Id, main.Id, Target("Main", true), main.Version + 1, Ct);
        Assert.Equal((true, main.Version + 2), (promoted.IsDefault, promoted.Version));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateTargetAsync(shop.Id, Target("Main", false), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateTargetAsync(shop.Id, Target("Series", false, content: ServiceRules.Series), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateTargetAsync(shop.Id, Target("Hd", false, quality: "hd"), Ct)));
        Assert.Equal(AddonServiceCodes.Invalid, await RefusedAsync(() => a.CreateTargetAsync(vault.Id, Target("Vault", false), Ct)));

        await a.DeleteTargetAsync(shop.Id, uhd.Id, Ct);
        Assert.Equal(AddonServiceCodes.NotFound, await RefusedAsync(() => a.DeleteTargetAsync(shop.Id, uhd.Id, Ct)));
        Assert.Equal([("Main", true), ("Second", false)], (await a.ListTargetsAsync(shop.Id, Ct)).Select(t => (t.Name, t.IsDefault)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Target_settings_the_backend_refuses_are_invalid_and_nothing_is_stored(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, mode: "badcode");
        var a = ServicesOf(host, A);
        var shop = await a.CreateAsync(Input("shop"), Ct);

        var refused = await Assert.ThrowsAsync<AddonServiceException>(() =>
            a.CreateTargetAsync(shop.Id, new ServiceTargetInput(ServiceRules.Movie, "Main", ServiceRules.Standard, false, "{}"), Ct));

        Assert.Equal(AddonServiceCodes.Invalid, refused.Code);
        Assert.Contains("addon.handler_failed", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await a.ListTargetsAsync(shop.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_is_refused_while_a_pending_action_references_the_service(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var shop = await a.CreateAsync(Input("shop"), Ct);
        await a.CreateTargetAsync(shop.Id, new ServiceTargetInput(ServiceRules.Movie, "Main", ServiceRules.Standard, true, "{}"), Ct);
        var pending = new ExternalPendingAction { ServiceId = shop.Id, ActionKind = "unmonitor", Payload = "{}", CreatedAt = T0 };
        await using (var db = await host.ContextAsync())
        {
            db.ExternalPendingActions.Add(pending);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(AddonServiceCodes.Busy, await RefusedAsync(() => a.DeleteAsync(shop.Id, Ct)));
        Assert.Equal("Shop", (await a.GetAsync(shop.Id, Ct))!.Name);

        await using (var db = await host.ContextAsync())
            await db.ExternalPendingActions.Where(p => p.Id == pending.Id).ExecuteDeleteAsync(Ct);
        await a.DeleteAsync(shop.Id, Ct);

        Assert.Null(await a.GetAsync(shop.Id, Ct));
        await using (var db = await host.ContextAsync())
            Assert.False(await db.ExternalServiceTargets.AnyAsync(t => t.ServiceId == shop.Id, Ct));
    }
}
