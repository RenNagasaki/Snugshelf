using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Data;
using Snugshelf.Integrations.Registries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The service registries after start step 8a (contract 1.5.0, decisions 6, 13, 14): registry order and points, the
/// availability snapshot, the guarded calls of addon backends and managers, unwrapped built-ins and the points
/// reconciliation. Addons are <see cref="RegistryCaseAddon"/> installed under two ids; built-ins are test fakes. Both providers.
/// </summary>
public sealed class ServiceRegistryTests(PostgresFixture postgres)
{
    private const string A = "org.example.svc-a";
    private const string B = "org.example.svc-b";

    private static readonly TestFirstPartyBundle WithoutArr = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.ArrId));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ServiceRecord Service = new(new Guid("00000000-0000-7000-8000-0000000000a1"), "shop", "Shop", "http://shop.example.org",
        "{}", [ServiceRules.RequestBackend, ServiceRules.MediaManager], true, false, 1);

    private static RequestSendContext Send(string key = "603") => new()
    {
        RequestId = Guid.NewGuid(), ContentKind = ServiceRules.Movie, CatalogueProviderId = "tmdb", CatalogueKey = key, Quality = ServiceRules.Standard,
        Service = Service, TargetSettingsJson = "{}", UserId = Guid.NewGuid(), UserName = "anna",
    };

    private static async Task InstallAsync(TestDatabase db, string addonId, RegistryCaseSpec spec, string mode = "ok")
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(ServiceRegistryTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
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

    private static async Task SetModeAsync(ItemHost host, string addonId, string mode) =>
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(host.Db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0")),
            RegistryCaseSpec.ModeFile), mode, Ct);

    private static async Task<List<AdminNotice>> WaitForNoticesAsync(ItemHost host, string code)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var notices = await host.NoticesAsync(code);
            if (notices.Count > 0 || DateTime.UtcNow > deadline)
                return notices;
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public void The_core_point_names_content_kinds_and_qualities_equal_the_contract_values()
    {
        Assert.Equal(
            (ServiceRules.RequestBackend, ServiceRules.MediaManager, ServiceRules.Movie, ServiceRules.Series, ServiceRules.Standard, ServiceRules.Uhd),
            (ServicePoints.RequestBackend, ServicePoints.MediaManager, ExternalContentKinds.Movie, ExternalContentKinds.Series,
                ExternalQuality.Standard, ExternalQuality.Uhd));
    }

    [Fact]
    public void An_addon_holding_needs_held_seasons_for_a_series_and_none_for_a_movie()
    {
        static string? Check(string kind, IReadOnlyList<int>? seasons) => ServiceValueChecks.Holdings(
            RequestCallResult<IReadOnlyList<RequestHolding>>.Ok([new RequestHolding("e1", kind, new Dictionary<string, string>(), "std", seasons)]));

        Assert.Null(Check(ExternalContentKinds.Movie, null));
        Assert.Null(Check(ExternalContentKinds.Series, [0, 2]));
        Assert.Equal("the held seasons of 'e1' do not fit its content kind (a series needs non-negative season numbers, a movie none).", Check(ExternalContentKinds.Movie, [1]));
        Assert.Equal("the held seasons of 'e1' do not fit its content kind (a series needs non-negative season numbers, a movie none).", Check(ExternalContentKinds.Series, null));
        Assert.Equal("the held seasons of 'e1' do not fit its content kind (a series needs non-negative season numbers, a movie none).", Check(ExternalContentKinds.Series, []));
        Assert.Equal("the held seasons of 'e1' do not fit its content kind (a series needs non-negative season numbers, a movie none).", Check(ExternalContentKinds.Series, [1, -1]));
    }

    [Fact]
    public void The_instances_are_read_only_after_the_freeze()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();
        var guard = new AddonFailureGuard(empty, TimeProvider.System, NullLogger<AddonFailureGuard>.Instance);
        var services = new ContractServices([], [], new AddonRegistry(), new RequestBackendRegistry(), new MediaManagerRegistry(),
            new AddonServiceCalls(guard, TimeProvider.System));

        Assert.Equal("The request backends are read before start step 8a froze them.",
            Assert.Throws<InvalidOperationException>(() => services.For(A, "shop")).Message);
        Assert.Equal("The media managers are read before start step 8a froze them.",
            Assert.Throws<InvalidOperationException>(() => ((IMediaManagers)services).For(A, "shop")).Message);

        services.Freeze();

        Assert.Null(services.For(A, "shop"));
        Assert.Null(((IMediaManagers)services).For(A, "shop"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Built_ins_come_first_then_addons_by_id_and_registration_order_and_a_disabled_addon_is_absent(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, B, new RegistryCaseSpec(["zeta", "alpha"]));
        await InstallAsync(db, A, new RegistryCaseSpec(["zeta", "alpha"], ["alpha"]));
        var builtIn = new FakeBuiltInBackend("snugshelf.arr", "radarr", throws: true);
        await using var host = await AddonFixtures.StartAsync(db, s => OnlyBuiltIn(s, builtIn));
        var services = host.Host.Services;
        var backends = services.GetRequiredService<IRequestBackendRegistry>();
        var managers = services.GetRequiredService<IMediaManagerRegistry>();
        var snapshots = services.GetRequiredService<IServiceSnapshots>();

        const string Both = "request-backend,media-manager";
        Assert.Equal(
            [("snugshelf.arr", "radarr", "request-backend", true), (A, "zeta", "request-backend", false), (A, "alpha", Both, false),
                (B, "zeta", "request-backend", false), (B, "alpha", "request-backend", false)],
            backends.All.Select(i => (i.AddonId, i.Kind, ServicePoints.Format(i.Points), i.BuiltIn)));
        Assert.Equal([(A, "alpha", Both)], managers.All.Select(i => (i.AddonId, i.Kind, ServicePoints.Format(i.Points))));
        var radarr = backends.All[0];
        var support = radarr.CatalogueSupport.Single();
        Assert.Equal(["movie", "series"], radarr.ContentKinds);
        Assert.Equal(("series", "tmdb", "tvdb", "tvdb"),
            (support.ContentKind, support.ProviderIds.Single(), support.AlternateProviderIds.Single(), support.RequiredAlternateProviderIds.Single()));
        Assert.Equal(["bookdb"], backends.Find(A, "alpha")!.CatalogueSupport.Single().ProviderIds);

        var first = await snapshots.TakeAsync(Ct);
        Assert.Equal(5, backends.Available(first).Count);
        Assert.Equal([(A, "alpha")], managers.Available(first).Select(i => (i.AddonId, i.Kind)));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{A}/enabled", new { enabled = false })).StatusCode);
        var disabled = await snapshots.TakeAsync(Ct);
        Assert.Equal([("snugshelf.arr", "radarr"), (B, "zeta"), (B, "alpha")], backends.Available(disabled).Select(i => (i.AddonId, i.Kind)));
        Assert.Empty(managers.Available(disabled));
        Assert.Equal(5, backends.All.Count);

        var instances = services.GetRequiredService<IRequestBackends>();
        Assert.Same(builtIn, instances.For("snugshelf.arr", "radarr"));
        Assert.Equal("built-in send broke.", (await Assert.ThrowsAsync<InvalidOperationException>(() => builtIn.SendAsync(Send(), Ct))).Message);
        Assert.Null(instances.For(A, "beta"));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_built_in_answer_passes_unchecked_and_never_raises_the_notice(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await AddonFixtures.StartAsync(db, s => OnlyBuiltIn(s, new FakeBuiltInBackend("snugshelf.arr", "sonarr")));

        var outcome = await host.Host.Services.GetRequiredService<IRequestBackends>().For("snugshelf.arr", "sonarr")!.SendAsync(Send(), Ct);

        Assert.Equal((false, "Not A Pattern"), (outcome.Success, outcome.Code));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_valid_addon_answer_passes_and_a_send_failure_code_gets_the_addon_id(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["shop"], ["shop"]));
        await using var host = await AddonFixtures.StartAsync(db);
        var backend = host.Host.Services.GetRequiredService<IRequestBackends>().For(A, "shop")!;
        var manager = host.Host.Services.GetRequiredService<IMediaManagers>().For(A, "shop")!;

        var sent = await backend.SendAsync(Send(), Ct);
        var failed = await backend.SendAsync(Send("404"), Ct);
        var holdings = await backend.ListHoldingsAsync(Service, Ct);
        var files = await manager.GetEntryFilesAsync(Service, "42", ManagerScope.Entry, Ct);
        var snapshot = await manager.LoadSnapshotAsync([Service], ServiceRules.Movie, Ct);
        var owners = await snapshot.ResolveAsync([new OwnershipQuery("/media/movies/a.mkv", new Dictionary<string, string>())], Ct);

        Assert.Equal((true, "42"), (sent.Success, sent.EntryKey));
        Assert.Equal((false, A + ".not-found", "No such title."), (failed.Success, failed.Code, failed.Message));
        Assert.Equal("42", Assert.Single(holdings.Value!).EntryKey);
        Assert.Equal(("f-1", "unmonitor"), (Assert.Single(files.Value!.Files).FileKey, files.Value.PendingAction!.Kind));
        Assert.True(snapshot.Complete);
        Assert.Equal((OwnershipStatus.Owned, (Guid?)Service.Id, "42"), (owners[0].Status, owners[0].ServiceId, owners[0].EntryKey));
        Assert.Equal(true, snapshot.IsMonitored(Service.Id, "42"));
        Assert.Equal(ServiceRules.Standard, backend.HoldingQuality(new HoldingQualityInput("7", [], [])));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throwing_slow_and_invalid_answers_count_as_a_service_that_did_not_answer_with_one_notice(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["shop"], ["shop"]));
        await using var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock));
        var backend = host.Host.Services.GetRequiredService<IRequestBackends>().For(A, "shop")!;
        var manager = host.Host.Services.GetRequiredService<IMediaManagers>().For(A, "shop")!;
        var query = new OwnershipQuery("/media/movies/a.mkv", new Dictionary<string, string>());

        await SetModeAsync(host, A, "throws");
        var thrownSend = await backend.SendAsync(Send(), Ct);
        var thrownHoldings = await backend.ListHoldingsAsync(Service, Ct);
        var thrownFiles = await manager.GetEntryFilesAsync(Service, "42", ManagerScope.Entry, Ct);
        var thrownSnapshot = await manager.LoadSnapshotAsync([Service], ServiceRules.Movie, Ct);
        var thrownActive = backend.IsActive([]);
        var thrownValidation = backend.ValidateTargetSettings("{}");

        await SetModeAsync(host, A, "slow");
        var slowSend = backend.SendAsync(Send(), Ct);
        clock.Advance(ServiceCallLimits.Service);
        var slowHoldings = backend.ListHoldingsAsync(Service, Ct);
        clock.Advance(ServiceCallLimits.Service);
        var slowFiles = manager.GetEntryFilesAsync(Service, "42", ManagerScope.Entry, Ct);
        clock.Advance(ServiceCallLimits.Service);
        var slowSnapshot = manager.LoadSnapshotAsync([Service], ServiceRules.Movie, Ct);
        clock.Advance(ServiceCallLimits.Service);

        await SetModeAsync(host, A, "badkey");
        var badKeySend = await backend.SendAsync(Send(), Ct);
        var badKeyHoldings = await backend.ListHoldingsAsync(Service, Ct);
        var badKeyStates = await backend.GetEntryStatesAsync(Service, [RequestEntryQuery.Of("42", ServiceRules.Movie, null)], Ct);
        var badKeyFiles = await manager.GetEntryFilesAsync(Service, "42", ManagerScope.Entry, Ct);
        var badKeyOwners = await (await manager.LoadSnapshotAsync([Service], ServiceRules.Movie, Ct)).ResolveAsync([query], Ct);
        var badQuality = backend.HoldingQuality(new HoldingQualityInput("7", [], []));

        await SetModeAsync(host, A, "badcode");
        var badCodeSend = await backend.SendAsync(Send(), Ct);
        var badCodeValidation = backend.ValidateTargetSettings("{}");

        await SetModeAsync(host, A, "badaction");
        var badActionFiles = await manager.GetEntryFilesAsync(Service, "42", ManagerScope.Entry, Ct);

        foreach (var send in new[] { thrownSend, await slowSend, badKeySend, badCodeSend })
            Assert.Equal((false, (string?)null, AddonErrors.HandlerFailed), (send.Success, send.EntryKey, send.Code));
        foreach (var holdings in new[] { thrownHoldings, await slowHoldings, badKeyHoldings })
            Assert.Equal((false, AddonErrors.HandlerFailed), (holdings.IsOk, holdings.Code));
        Assert.Equal((false, AddonErrors.HandlerFailed), (badKeyStates.IsOk, badKeyStates.Code));
        foreach (var files in new[] { thrownFiles, await slowFiles, badKeyFiles, badActionFiles })
            Assert.Equal((ManagerCallStatus.Unavailable, AddonErrors.HandlerFailed), (files.Status, files.Code));
        foreach (var snapshot in new[] { thrownSnapshot, await slowSnapshot })
        {
            Assert.False(snapshot.Complete);
            Assert.Equal([new ManagerServiceState(Service.Id, false, AddonErrors.HandlerFailed)], snapshot.Services);
            Assert.Equal(OwnershipStatus.Unknown, Assert.Single(await snapshot.ResolveAsync([query], Ct)).Status);
            Assert.Null(snapshot.IsMonitored(Service.Id, "42"));
        }
        Assert.Equal(OwnershipStatus.Unknown, Assert.Single(badKeyOwners).Status);
        Assert.Equal((false, null), (thrownActive, badQuality));
        Assert.Equal((false, AddonErrors.HandlerFailed), (thrownValidation.IsValid, thrownValidation.Code));
        Assert.Equal((false, AddonErrors.HandlerFailed), (badCodeValidation.IsValid, badCodeValidation.Code));

        var notice = Assert.Single(await WaitForNoticesAsync(host, AddonErrors.HandlerFailed));
        Assert.Equal(A, notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_points_of_present_addons_follow_their_registrations_and_rows_of_absent_addons_stay(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["zeta", "alpha"], ["alpha"]));
        await AddonFixtures.AddStateAsync(db, "org.example.off", "1.0.0", enabled: false);
        var rows = new (string AddonId, string Kind, string Points)[]
        {
            (A, "alpha", ""),
            (A, "zeta", "request-backend,media-manager"),
            (A, "gone", "media-manager"),
            (A, "unchanged", ""),
            ("org.example.off", "shop", "media-manager"),
            ("org.example.missing", "shop", "request-backend,media-manager"),
            ("snugshelf.arr", "radarr", "request-backend,media-manager"),
            ("snugshelf.arr", "sonarr", "request-backend,media-manager"),
        };
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            foreach (var (addonId, serviceKind, points) in rows)
            {
                context.ExternalServices.Add(new ExternalService
                {
                    AddonId = addonId, Kind = serviceKind, Name = addonId + " " + serviceKind, BaseUrl = "http://service.example.org",
                    SecretEncrypted = "x", CreatedAt = DateTimeOffset.UtcNow, Points = points,
                });
            }
            await context.SaveChangesAsync(Ct);
        }

        await using var host = await AddonFixtures.StartAsync(db, s => OnlyBuiltIn(s, new FakeBuiltInBackend("snugshelf.arr", "radarr")));

        await using var read = await host.ContextAsync();
        var stored = await read.ExternalServices.AsNoTracking().Select(s => new { s.AddonId, s.Kind, s.Points }).ToListAsync(Ct);
        Assert.Equal(
            [
                ("org.example.missing", "shop", "request-backend,media-manager"),
                ("org.example.off", "shop", "media-manager"),
                (A, "alpha", "request-backend,media-manager"),
                (A, "gone", ""),
                (A, "unchanged", ""),
                (A, "zeta", "request-backend"),
                ("snugshelf.arr", "radarr", "request-backend"),
                ("snugshelf.arr", "sonarr", ""),
            ],
            stored.Select(s => (s.AddonId, s.Kind, s.Points)).OrderBy(s => s.AddonId, StringComparer.Ordinal).ThenBy(s => s.Kind, StringComparer.Ordinal));
    }

    /// <summary>An image without <c>snugshelf.arr</c>, whose kinds the fake takes, and with no other built-in service.</summary>
    private static void OnlyBuiltIn(IServiceCollection services, IBuiltInRequestBackend backend)
    {
        services.UseFirstPartyBundle(WithoutArr);
        services.RemoveAll<IBuiltInRequestBackend>();
        services.RemoveAll<IBuiltInMediaManager>();
        services.AddSingleton(backend);
    }
}

/// <summary>
/// What <see cref="RegistryCaseAddon"/> registers, read from <c>services.json</c> in its addon folder: up to two request
/// backend kinds and two media manager kinds, in this order. The behaviour comes from <c>mode.txt</c> in the same folder,
/// read for every instance: <c>ok</c> (default), <c>throws</c>, <c>slow</c> (never answers), <c>badkey</c> (keys off the
/// pattern), <c>badcode</c> (a send failure code off the pattern), <c>badaction</c> (an undeclared pending action kind).
/// </summary>
public sealed record RegistryCaseSpec(IReadOnlyList<string>? Backends = null, IReadOnlyList<string>? Managers = null)
{
    public const string FileName = "services.json";

    public const string ModeFile = "mode.txt";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record ServiceCaseFolder(string Path)
{
    public string Mode => File.Exists(System.IO.Path.Combine(Path, RegistryCaseSpec.ModeFile))
        ? File.ReadAllText(System.IO.Path.Combine(Path, RegistryCaseSpec.ModeFile)).Trim()
        : "ok";
}

public sealed class RegistryCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<RegistryCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, RegistryCaseSpec.FileName)), RegistryCaseSpec.Json)!;
        builder.Services.AddSingleton(new ServiceCaseFolder(builder.Context.Folder));
        var backends = spec.Backends ?? [];
        if (backends.Count > 0)
            builder.AddRequestBackend<RegistryCaseBackend<First>>(backends[0]);
        if (backends.Count > 1)
            builder.AddRequestBackend<RegistryCaseBackend<Second>>(backends[1]);
        var managers = spec.Managers ?? [];
        if (managers.Count > 0)
            builder.AddMediaManager<RegistryCaseManager<First>>(managers[0]);
        if (managers.Count > 1)
            builder.AddMediaManager<RegistryCaseManager<Second>>(managers[1]);
    }
}

public sealed class RegistryCaseBackend<TSlot>(ServiceCaseFolder folder) : IRequestBackend
{
    private readonly string _mode = folder.Mode;

    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport =>
        [new(ServiceRules.Movie, [typeof(TSlot) == typeof(First) ? "tmdb" : "bookdb"], ["imdb"], [])];

    public RequestValidation ValidateTargetSettings(string settingsJson) => _mode switch
    {
        "throws" => throw new InvalidOperationException("validation broke."),
        "badcode" => RequestValidation.Invalid("Bad Code"),
        _ => RequestValidation.Valid(settingsJson),
    };

    public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

    public bool IsActive(IReadOnlyList<RequestServiceState> services) => _mode == "throws" ? throw new InvalidOperationException("IsActive broke.") : true;

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) => _mode switch
    {
        "throws" => throw new InvalidOperationException("send broke."),
        "slow" => new TaskCompletionSource<RequestSendOutcome>().Task,
        "badkey" => Task.FromResult(RequestSendOutcome.Sent("a b")),
        "badcode" => Task.FromResult(RequestSendOutcome.Failed("Bad Code", "refused")),
        _ => Task.FromResult(context.CatalogueKey == "404" ? RequestSendOutcome.Failed("not-found", "No such title.") : RequestSendOutcome.Sent("42")),
    };

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(
            entries.ToDictionary(e => e, _ => _mode == "badkey" ? (RequestEntryState)7 : RequestEntryState.Complete)));

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]));

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) => _mode switch
    {
        "throws" => throw new InvalidOperationException("holdings broke."),
        "slow" => new TaskCompletionSource<RequestCallResult<IReadOnlyList<RequestHolding>>>().Task,
        _ => Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Ok(
            [new RequestHolding(_mode == "badkey" ? "a b" : "42", ServiceRules.Movie, new Dictionary<string, string> { ["tmdb"] = "603" }, "7", null)])),
    };

    public string? HoldingQuality(HoldingQualityInput input) => _mode == "badkey" ? "hd" : ServiceRules.Standard;
}

public sealed class RegistryCaseManager<TSlot>(ServiceCaseFolder folder) : IMediaManager
{
    private readonly string _mode = folder.Mode;

    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie];

    public IReadOnlyList<ManagerActionKind> ActionKinds => [new("unmonitor", "Movie")];

    public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ManagerCoverage>>([.. libraries.Select(l => new ManagerCoverage(l.Id, [.. services.Select(s => s.Id)], true))]);

    public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) => _mode switch
    {
        "throws" => throw new InvalidOperationException("snapshot broke."),
        "slow" => new TaskCompletionSource<IOwnershipSnapshot>().Task,
        _ => Task.FromResult<IOwnershipSnapshot>(new CaseSnapshot([.. services.Select(s => s.Id)], _mode == "badkey" ? "a b" : "42")),
    };

    public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken) => _mode switch
    {
        "throws" => throw new InvalidOperationException("files broke."),
        "slow" => new TaskCompletionSource<ManagerCallResult<ManagerEntryFiles>>().Task,
        _ => Task.FromResult(ManagerCallResult<ManagerEntryFiles>.Ok(new ManagerEntryFiles(
            [new ManagerFile(_mode == "badkey" ? "a b" : "f-1", "/media/movies/a.mkv", 10, null)],
            new ManagerPendingAction(_mode == "badaction" ? "nope" : "unmonitor", "{}")))),
    };

    public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Ok(true));

    public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Ok(true));

    public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Removed));
}

public sealed class CaseSnapshot(IReadOnlyList<Guid> services, string entryKey) : IOwnershipSnapshot
{
    public bool Complete => true;

    public IReadOnlyList<ManagerServiceState> Services => [.. services.Select(s => new ManagerServiceState(s, true))];

    public Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OwnershipResult>>([.. queries.Select(_ => OwnershipResult.Owned(services[0], entryKey))]);

    public bool? IsMonitored(Guid serviceId, string entryKey) => true;

    public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok([.. references.Select(r => new ManagerMonitorState(r, true))]));
}

/// <summary>A built-in request backend of the tests; <see cref="Throws"/> makes every send throw.</summary>
public sealed class FakeBuiltInBackend(string addonId, string kind, bool throws = false) : IBuiltInRequestBackend
{
    public string AddonId => addonId;

    public string Kind => kind;

    public bool Throws => throws;

    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie, ServiceRules.Series];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport => [new(ServiceRules.Series, ["tmdb"], ["tvdb"], ["tvdb"])];

    public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

    public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
        throws ? throw new InvalidOperationException("built-in send broke.") : Task.FromResult(RequestSendOutcome.Failed("Not A Pattern", "built-in"));

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public string? HoldingQuality(HoldingQualityInput input) => null;
}
