using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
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
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// <see cref="IAddonServices"/> (decision 1 and 14 of plan <c>m8-ext-requests-managers</c>): rows of the calling addon only,
/// points from the registries, the secret under the *arr purpose, the hashed webhook secret, the change protocol shared
/// with the *arr service (participants by point), target validation through the backend and the delete refusal. Addons
/// are <see cref="RegistryCaseAddon"/> installed in the test: <c>shop</c> both points, <c>feed</c> request backend only,
/// <c>vault</c> media manager only, all for movies; the audited members and the libraries run in the fixture <c>Full</c>, which
/// registers an audit kind. Both providers.
/// </summary>
public sealed class AddonServicesTests(PostgresFixture postgres)
{
    private const string A = "org.example.svc-a";
    private const string B = "org.example.svc-b";
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Full = ServiceFixtureHost.FullId;
    private const string FullAudit = "service-secret";

    private sealed class RecordingParticipant : IExternalServiceChangeParticipant
    {
        public List<ExternalServiceChange> Applied { get; } = [];

        public string? Refuse { get; set; }

        public IReadOnlyList<string> LockKeys(ExternalServiceChange change) => [];

        public Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Applied.Add(change);
            return Task.FromResult(Refuse);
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

    private async Task<ItemHost> StartAsync(DatabaseKind kind, RecordingParticipant? participant = null, string mode = "ok", ServiceWriteRace? race = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["shop", "feed"], ["shop", "vault"]), mode);
        await InstallAsync(db, B, new RegistryCaseSpec(["shop"]));
        return await AddonFixtures.StartAsync(db, s =>
        {
            if (participant is not null)
                s.AddSingleton<IExternalServiceChangeParticipant>(participant);
            race?.Use(s);
        });
    }

    private static IAddonServices ServicesOf(ItemHost host, string addonId) =>
        host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Single(a => a.Id == addonId).Services.GetRequiredService<IAddonServices>();

    private static ServiceInput Input(string kind, string name = "Shop", string baseUrl = "http://shop.example.org", string settings = "{}",
        string? secret = null) => new(kind, name, baseUrl, settings, secret);

    private static async Task<string> RefusedAsync(Func<Task> call) => (await Assert.ThrowsAsync<AddonServiceException>(call)).Code;

    private static async Task<(string Code, string? RefusedCode, int? Pending)> RefusalAsync(Func<Task> call)
    {
        var refused = await Assert.ThrowsAsync<AddonServiceException>(call);
        return (refused.Code, refused.RefusedCode, refused.PendingActions);
    }

    private static ServiceTargetInput Target(string name, bool isDefault = false) =>
        new(ServiceRules.Movie, name, ServiceRules.Standard, isDefault, "{}");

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
        Assert.Equal("s3cret", host.Host.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(ServiceSecretProtection.Purpose).Unprotect(stored.SecretEncrypted));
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
            AddonId = "snugshelf.arr", Kind = "radarr", Name = "Radarr", BaseUrl = "http://radarr.example.org",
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
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_running_cleanup_and_an_executing_deletion_refuse_a_change_with_their_own_codes(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var a = ServicesOf(host, A);
        var vault = await a.CreateAsync(Input("vault"), Ct);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var locks = host.Host.Services.GetRequiredService<IJobLock>();

        await using (await locks.AcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            var running = (AddonServiceCodes.Busy, "cleanup.run_in_progress", (int?)null);
            Assert.Equal(running, await RefusalAsync(() => a.CreateAsync(Input("vault", name: "Second"), Ct)));
            Assert.Equal(running, await RefusalAsync(() => a.UpdateAsync(vault.Id, Input("vault", baseUrl: "http://moved.example.org"), vault.Version, Ct)));
            Assert.Equal(running, await RefusalAsync(() => a.DeleteAsync(vault.Id, Ct)));
        }
        Assert.Equal([("Shop", "http://shop.example.org")], (await a.ListAsync(null, Ct)).Select(s => (s.Name, s.BaseUrl)));

        await using (var db = await host.ContextAsync())
        {
            var item = new Item
            {
                LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "Dune", SortTitle = "Dune", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
                CreatedAt = T0, UpdatedAt = T0,
            };
            db.AddRange(item, new CleanupCandidate
            {
                ItemId = item.Id, LibraryId = library.Id, State = CleanupCandidateState.Executing, Action = CleanupAction.DeleteViaManager,
                Step = CleanupStep.FilesDeleting, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
                FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(host.Folder("movies"), "Dune.mkv"), 5, "f-1", vault.Id, "42")]),
            });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal((AddonServiceCodes.Busy, "arr.instance_busy", null), await RefusalAsync(() => a.DeleteAsync(vault.Id, Ct)));
        Assert.Equal(vault.Version, (await a.GetAsync(vault.Id, Ct))!.Version);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_delete_names_the_number_of_open_actions_also_when_they_appear_during_the_delete(DatabaseKind kind)
    {
        var race = new ServiceWriteRace();
        await using var host = await StartAsync(kind, race: race);
        var a = ServicesOf(host, A);
        var shop = await a.CreateAsync(Input("shop"), Ct);
        async Task AddActionsAsync(int count)
        {
            await using var db = await host.ContextAsync();
            for (var i = 0; i < count; i++)
                db.ExternalPendingActions.Add(new ExternalPendingAction { ServiceId = shop.Id, ActionKind = "unmonitor", Payload = "{}", CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        race.BeforeTransaction(() => AddActionsAsync(2));
        Assert.Equal((AddonServiceCodes.Busy, "service.actions_pending", 2), await RefusalAsync(() => a.DeleteAsync(shop.Id, Ct)));
        await AddActionsAsync(1);
        Assert.Equal((AddonServiceCodes.Busy, "service.actions_pending", 3), await RefusalAsync(() => a.DeleteAsync(shop.Id, Ct)));
        Assert.Equal("Shop", (await a.GetAsync(shop.Id, Ct))!.Name);

        await using (var db = await host.ContextAsync())
            await db.ExternalPendingActions.ExecuteDeleteAsync(Ct);
        race.BeforeTransaction(async () =>
        {
            await using var db = await host.ContextAsync();
            (await db.ExternalServices.SingleAsync(s => s.Id == shop.Id, Ct)).Name = "Renamed";
            await db.SaveChangesAsync(Ct);
        });
        Assert.Equal((AddonServiceCodes.Conflict, null, null), await RefusalAsync(() => a.DeleteAsync(shop.Id, Ct)));
        Assert.Equal("Renamed", (await a.GetAsync(shop.Id, Ct))!.Name);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_taken_target_name_a_parallel_default_and_a_stale_version_are_told_apart(DatabaseKind kind)
    {
        var race = new ServiceWriteRace();
        await using var host = await StartAsync(kind, race: race);
        var a = ServicesOf(host, A);
        var shop = await a.CreateAsync(Input("shop"), Ct);
        var other = await a.CreateAsync(Input("shop", name: "Other"), Ct);
        var main = await a.CreateTargetAsync(shop.Id, Target("Main"), Ct);
        ExternalServiceTarget Rival(Guid serviceId, string name, bool isDefault) => new()
        {
            ServiceId = serviceId, ContentKind = "movie", Name = name, Quality = "standard", IsDefault = isDefault, CreatedAt = T0,
        };
        var taken = (AddonServiceCodes.Invalid, "service.target_name_taken", (int?)null);

        Assert.Equal(taken, await RefusalAsync(() => a.CreateTargetAsync(shop.Id, Target("Main"), Ct)));
        race.BeforeTransaction(async () =>
        {
            await using var db = await host.ContextAsync();
            db.ExternalServiceTargets.Add(Rival(shop.Id, "Second", false));
            await db.SaveChangesAsync(Ct);
        });
        Assert.Equal(taken, await RefusalAsync(() => a.CreateTargetAsync(shop.Id, Target("Second", true), Ct)));

        race.BeforeSave(db =>
        {
            db.Add(Rival(other.Id, "Rival", true));
            return Task.CompletedTask;
        });
        Assert.Equal((AddonServiceCodes.Conflict, "service.target_default_conflict", null),
            await RefusalAsync(() => a.UpdateTargetAsync(shop.Id, main.Id, Target("Main", true), main.Version, Ct)));

        Assert.Equal((AddonServiceCodes.Conflict, null, null),
            await RefusalAsync(() => a.UpdateTargetAsync(shop.Id, main.Id, Target("Main", true), main.Version + 1, Ct)));
        Assert.Equal([("Main", false), ("Second", false)], (await a.ListTargetsAsync(shop.Id, Ct)).Select(t => (t.Name, t.IsDefault)));
        Assert.Empty(await a.ListTargetsAsync(other.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Services_and_targets_carry_the_time_they_were_created(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var services = ServicesOf(host.Host, Full);
        var createdAt = host.Clock.GetUtcNow();
        var shop = await services.CreateAsync(Input("bookshop"), Ct);
        host.Clock.Advance(TimeSpan.FromHours(1));
        var target = await services.CreateTargetAsync(shop.Id, Target("Main") with { SettingsJson = ServiceFixtureHost.Shelf }, Ct);
        host.Clock.Advance(TimeSpan.FromHours(1));
        await services.UpdateAsync(shop.Id, Input("bookshop", name: "Renamed"), shop.Version, Ct);

        Assert.Equal((createdAt, createdAt.AddHours(1)), (shop.CreatedAt, target.CreatedAt));
        Assert.Equal((createdAt, createdAt.AddHours(1)),
            ((await services.GetAsync(shop.Id, Ct))!.CreatedAt, Assert.Single(await services.ListTargetsAsync(shop.Id, Ct)).CreatedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_audited_create_and_renewal_write_one_entry_each_with_actor_and_address(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, ClientAddressFilter.AddHeaderOnlyTo);
        async Task<JsonNode> PostAsync(string path, object? body, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/addons/{Full}/{path}");
            request.Headers.Authorization = TestAuth.Admin(host.Host.AdminId);
            ClientAddressFilter.SetOn(request, IPAddress.Parse("203.0.113.7"));
            request.Content = body is null ? null : System.Net.Http.Json.JsonContent.Create(body);
            using var response = await host.Host.Client.SendAsync(request, Ct);
            return await ServiceFixtureHost.JsonAsync(response, expected);
        }

        var created = await PostAsync("services", new
        {
            kind = "bookshop", name = "Shop", baseUrl = "http://shop.example.org", settings = new { }, secret = "s3cret", withWebhookSecret = true,
        }, HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        var first = (string)created["webhookSecret"]!;
        var firstHash = (await RowAsync(host.Host, id)).WebhookSecretHash;
        var second = (string)(await PostAsync($"services/{id}/webhook-secret?audited=true", null, HttpStatusCode.OK))["secret"]!;

        Assert.Equal((true, "Shop"), ((bool)created["service"]!["hasWebhookSecret"]!, (string)created["service"]!["name"]!));
        Assert.Equal((ServiceWebhookSecrets.Hash(first), ServiceWebhookSecrets.Hash(second)), (firstHash, (await RowAsync(host.Host, id)).WebhookSecretHash));
        await using var db = await host.ContextAsync();
        var kindOf = SecurityAuditKind.From(Full + ":" + FullAudit);
        var entries = await db.SecurityAudits.AsNoTracking().Where(x => x.Kind == kindOf).ToListAsync(Ct);
        Assert.Equal(
            [
                ($$"""{"serviceId":"{{id}}","renewed":false}""", (Guid?)host.Host.AdminId, (Guid?)null, "203.0.113.7"),
                ($$"""{"serviceId":"{{id}}","renewed":true}""", host.Host.AdminId, null, "203.0.113.7"),
            ],
            entries.OrderBy(x => x.Id).Select(x => (x.Detail, x.ActorId, x.UserId, x.Ip)));
        Assert.False(await db.SecurityAudits.AnyAsync(x => x.Kind == SecurityAuditKind.ServiceWebhookSecretIssued, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_audit_write_stores_no_service_and_keeps_the_old_webhook_secret(DatabaseKind kind)
    {
        var participant = new RecordingParticipant();
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, s => s.AddSingleton<IExternalServiceChangeParticipant>(participant));
        var services = ServicesOf(host.Host, Full);
        var unknownActor = new ServiceSecretAudit(FullAudit, Guid.CreateVersion7());
        var unknownKind = new ServiceSecretAudit("not-registered", null);

        await Assert.ThrowsAsync<ArgumentException>(() => services.CreateAsync(Input("vault"), unknownKind, Ct));
        Assert.Empty(participant.Applied);
        await Assert.ThrowsAsync<DbUpdateException>(() => services.CreateAsync(Input("vault"), unknownActor, Ct));
        Assert.Single(participant.Applied);
        Assert.Empty(await services.ListAsync(null, Ct));

        participant.Refuse = "case.busy";
        Assert.Equal((AddonServiceCodes.Busy, "case.busy", null),
            await RefusalAsync(() => services.CreateAsync(Input("vault"), new ServiceSecretAudit(FullAudit, null), Ct)));
        Assert.Empty(await services.ListAsync(null, Ct));
        participant.Refuse = null;

        var created = await services.CreateAsync(Input("vault"), new ServiceSecretAudit(FullAudit, null), Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => services.IssueWebhookSecretAsync(created.Service.Id, unknownKind, Ct));
        await Assert.ThrowsAsync<DbUpdateException>(() => services.IssueWebhookSecretAsync(created.Service.Id, unknownActor, Ct));

        Assert.Equal(ServiceWebhookSecrets.Hash(created.WebhookSecret), (await RowAsync(host.Host, created.Service.Id)).WebhookSecretHash);
        await using var db = await host.ContextAsync();
        var kindOf = SecurityAuditKind.From(Full + ":" + FullAudit);
        Assert.Equal($$"""{"serviceId":"{{created.Service.Id}}","renewed":false}""",
            Assert.Single(await db.SecurityAudits.AsNoTracking().Where(x => x.Kind == kindOf).ToListAsync(Ct)).Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Libraries_come_with_their_content_kind_and_folders_without_the_ones_being_deleted(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        static Library Row(string name, string type, DateTimeOffset? deletingAt, params string[] folders)
        {
            var library = new Library { Name = name, Type = type, CreatedAt = T0, DeletingAt = deletingAt };
            library.Folders.AddRange(folders.Select(f => new LibraryFolder { LibraryId = library.Id, Path = f }));
            return library;
        }
        Library[] rows =
        [
            Row("Movies", VideoTypeNames.Movies, null, "/media/b", "/media/a", "/media/B"),
            Row("Shows", VideoTypeNames.Shows, null, "/media/shows"),
            Row("Clips", VideoTypeNames.Clips, null, "/media/clips"),
            Row("Unknown", "gone", null),
            Row("Leaving", VideoTypeNames.Movies, T0, "/media/leaving"),
        ];
        await using (var db = await host.ContextAsync())
        {
            db.Libraries.AddRange(rows);
            await db.SaveChangesAsync(Ct);
        }

        var libraries = (await ServiceFixtureHost.JsonAsync(await host.FullAsync(HttpMethod.Get, "libraries?folders=true"))).AsArray();

        (Guid, string?, string)[] expected =
        [
            (rows[0].Id, "movie", "/media/B|/media/a|/media/b"), (rows[1].Id, "series", "/media/shows"), (rows[2].Id, null, "/media/clips"),
            (rows[3].Id, null, ""),
        ];
        Assert.Equal(expected.OrderBy(e => e.Item1),
            libraries.Select(l => (l!["id"]!.GetValue<Guid>(), (string?)l["contentKind"], string.Join('|', l["folders"]!.AsArray().Select(f => (string)f!)))));
    }
}
