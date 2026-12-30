using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The request backend and media manager checks of start step 8a (contract 1.5.0, work package decision 5): the Library
/// fixture loads first, <see cref="ServiceCaseAddon"/> is the later addon (in its own load context, so types compare by
/// name). Both providers.
/// </summary>
public sealed class ServiceLoaderTests(PostgresFixture postgres)
{
    private const string Contract = ">=1.5 <2";
    private const string SecondId = "org.example.second";

    private const string Labels = """
        {
          "requestBackends.shop": "Shop",
          "requestBackends.second": "Second",
          "mediaManagers.shop": "Shop",
          "mediaManagers.vault": "Vault",
          "mediaManagers.second": "Second"
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RequestCatalogueSupport Support(string contentKind = ServiceRules.Movie, string[]? providers = null,
        string[]? alternates = null, string[]? required = null) =>
        new(contentKind, providers ?? ["bookdb"], alternates ?? [], required ?? []);

    private sealed record Case(ServiceCaseSpec Spec, string Reason, string Labels = Labels, JsonObject? Contributes = null);

    private static readonly IReadOnlyDictionary<string, Case> Cases = new Dictionary<string, Case>
    {
        ["backend kind off pattern"] = new(new([new BackendSpec("Shop")]), "request backend 'Shop': the kind does not match ^[a-z0-9][a-z0-9-]{0,31}$."),
        ["manager kind too long"] = new(new(Managers: [new ManagerSpec("v" + new string('a', 32))]),
            "media manager 'v" + new string('a', 32) + "': the kind does not match"),
        ["backend kind twice"] = new(new([new BackendSpec("shop"), new BackendSpec("shop")]), "request backend 'shop' is registered twice."),
        ["manager kind twice"] = new(new(Managers: [new ManagerSpec("vault"), new ManagerSpec("vault")]), "media manager 'vault' is registered twice."),
        ["backend not listed"] = new(new([new BackendSpec("shop")]), "'shop' is registered but not listed in contributes.requestBackends.",
            Contributes: new JsonObject { ["mediaManagers"] = new JsonArray() }),
        ["manager not listed"] = new(new(Managers: [new ManagerSpec("vault")]), "'vault' is registered but not listed in contributes.mediaManagers.",
            Contributes: new JsonObject { ["requestBackends"] = new JsonArray() }),
        ["backend without content kind"] = new(new([new BackendSpec("shop", ContentKinds: [])]), "request backend 'shop' serves no content kind."),
        ["manager without content kind"] = new(new(Managers: [new ManagerSpec("vault", ContentKinds: [])]), "media manager 'vault' serves no content kind."),
        ["backend content kind unknown"] = new(new([new BackendSpec("shop", ContentKinds: ["book"])]),
            "request backend 'shop': the content kind 'book' is neither 'movie' nor 'series'."),
        ["manager content kind unknown"] = new(new(Managers: [new ManagerSpec("vault", ContentKinds: ["show"])]),
            "media manager 'vault': the content kind 'show' is neither 'movie' nor 'series'."),
        ["content kind twice"] = new(new([new BackendSpec("shop", ContentKinds: ["movie", "movie"])]),
            "content kind of request backend 'shop' 'movie' is registered twice."),
        ["catalogue support for a content kind not served"] = new(new([new BackendSpec("shop", Support: [Support(ServiceRules.Series)])]),
            "request backend 'shop': the catalogue support names the content kind 'series', which the backend does not serve."),
        ["catalogue support twice for one content kind"] = new(new([new BackendSpec("shop", Support: [Support(), Support()])]),
            "catalogue support of request backend 'shop' for content kind 'movie' is registered twice."),
        ["catalogue provider id off pattern"] = new(new([new BackendSpec("shop", Support: [Support(providers: ["Book DB"])])]),
            "request backend 'shop': the catalogue provider id 'Book DB' for content kind 'movie' does not match"),
        ["alternate provider id off pattern"] = new(new([new BackendSpec("shop", Support: [Support(alternates: ["isbn_13"])])]),
            "request backend 'shop': the catalogue provider id 'isbn_13' for content kind 'movie' does not match"),
        ["required alternate provider id off pattern"] = new(new([new BackendSpec("shop", Support: [Support(required: [""])])]),
            "request backend 'shop': the catalogue provider id '' for content kind 'movie' does not match"),
        ["action kind off pattern"] = new(new(Managers: [new ManagerSpec("vault", Actions: [new ManagerActionKind("Unmonitor", "Movie")])]),
            "media manager 'vault': the action kind 'Unmonitor' does not match ^[a-z0-9][a-z0-9-]{0,31}$."),
        ["action kind twice"] = new(new(Managers: [new ManagerSpec("vault",
                Actions: [new ManagerActionKind("unmonitor", "Movie"), new ManagerActionKind("unmonitor", "Episode")])]),
            "action kind of media manager 'vault' 'unmonitor' is registered twice."),
        ["served content kind without catalogue support"] = new(new([new BackendSpec("shop", ContentKinds: ["movie", "series"])]),
            "request backend 'shop': the content kind 'series' has no catalogue support."),
        ["required alternate not among the alternates"] = new(new([new BackendSpec("shop", Support: [Support(alternates: ["isbn"], required: ["asin"])])]),
            "request backend 'shop': the required alternate provider 'asin' for content kind 'movie' is not among its alternate providers."),
        ["audit detail name off pattern"] = new(new(Managers: [new ManagerSpec("vault", Actions: [new ManagerActionKind("unmonitor", "un monitor")])]),
            "media manager 'vault': the audit detail name 'un monitor' of action kind 'unmonitor' does not match ^[A-Za-z][A-Za-z0-9]{0,31}$."),
        ["audit detail name too long"] = new(new(Managers: [new ManagerSpec("vault", Actions: [new ManagerActionKind("unmonitor", "A" + new string('a', 32))])]),
            "media manager 'vault': the audit detail name 'A" + new string('a', 32) + "' of action kind 'unmonitor' does not match"),
        ["backend without English label"] = new(new([new BackendSpec("shop")]),
            "request backend 'shop' has no English label ('requestBackends.shop' in translations/en.json).", """{ "mediaManagers.shop": "Shop" }"""),
        ["manager without English label"] = new(new(Managers: [new ManagerSpec("shop")]),
            "media manager 'shop' has no English label ('mediaManagers.shop' in translations/en.json).", """{ "requestBackends.shop": "Shop" }"""),
        ["backend throws while read"] = new(new([new BackendSpec("shop", Throws: true)]), "request backend 'shop': the content kinds are not ready."),
        ["manager throws while read"] = new(new(Managers: [new ManagerSpec("vault", Throws: true)]), "media manager 'vault': the content kinds are not ready."),
    };

    public static TheoryData<DatabaseKind, string> CaseNames()
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var name in Cases.Keys)
                data.Add(kind, name);
        }
        return data;
    }

    private static JsonObject ContributesOf(ServiceCaseSpec spec) => new()
    {
        ["requestBackends"] = new JsonArray([.. (spec.Backends ?? []).Select(b => (JsonNode)b.Kind).Distinct()]),
        ["mediaManagers"] = new JsonArray([.. (spec.Managers ?? []).Select(m => (JsonNode)m.Kind).Distinct()]),
    };

    private async Task<(TestDatabase Db, AddonFixture Addon)> InstallAsync(DatabaseKind kind, ServiceCaseSpec spec, string labels = Labels,
        JsonObject? contributes = null)
    {
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ServiceCaseAddon), contributes ?? ContributesOf(spec),
            new Dictionary<string, string> { ["en"] = labels }, Contract);
        await WriteSpecAsync(db, addon, spec);
        return (db, addon);
    }

    private static Task WriteSpecAsync(TestDatabase db, AddonFixture addon, ServiceCaseSpec spec) =>
        File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ServiceCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ServiceCaseSpec.Json), Ct);

    private static async Task InstallSecondAsync(TestDatabase db, ServiceCaseSpec spec)
    {
        var addon = new AddonFixture(AppContext.BaseDirectory, SecondId, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(ServiceLoaderTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), Labels, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = SecondId,
            ["version"] = "1.0.0",
            ["contract"] = Contract,
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(ServiceCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Second service addon" },
            ["contributes"] = ContributesOf(spec),
        }.ToJsonString(), Ct);
        await WriteSpecAsync(db, addon, spec);
        await AddonFixtures.AddStateAsync(db, SecondId, "1.0.0");
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task A_refused_request_backend_or_media_manager_fails_only_that_addon(DatabaseKind kind, string name)
    {
        var @case = Cases[name];
        var (db, addon) = await InstallAsync(kind, @case.Spec, @case.Labels, @case.Contributes);

        await using var host = await AddonFixtures.StartAsync(db);

        await LoaderTests.AssertFailedAsync(host, addon, @case.Reason, AddonFixture.Library);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task One_kind_for_both_points_loads_with_an_unregistered_catalogue_provider_and_is_listed_by_the_admin_api(DatabaseKind kind)
    {
        var spec = new ServiceCaseSpec(
            [
                new BackendSpec("shop", ["movie", "series"],
                    [Support(providers: ["bookdb", "nowhere"]), Support(ServiceRules.Series, ["tmdb"], ["tvdb", "imdb"], ["tvdb"])], Advanced: true),
                new BackendSpec("second", ["series"], [Support(ServiceRules.Series, ["tvdb"])]),
            ],
            [
                new ManagerSpec("shop", ["series"], [new ManagerActionKind("unmonitor", "unmonitor"), new ManagerActionKind("re-tag", "retag")]),
                new ManagerSpec("vault"),
            ]);
        var (db, _) = await InstallAsync(kind, spec);

        await using var host = await AddonFixtures.StartAsync(db);

        var loaded = host.Host.Services.GetRequiredService<AddonRegistry>().Find(LoaderContributionTests.AddonId);
        Assert.True(loaded is not null, (await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId)).Reason);
        var backends = loaded.Named.RequestBackends;
        Assert.Equal(
            [("shop", typeof(CaseRequestBackend<First>).FullName, true), ("second", typeof(CaseRequestBackend<Second>).FullName, false)],
            backends.Select(b => (b.Kind, b.BackendType.FullName, b.SupportsAdvancedOptions)));
        Assert.Equal(["movie", "series"], backends[0].ContentKinds);
        Assert.Equal(
            [("movie", "bookdb,nowhere", "", ""), ("series", "tmdb", "tvdb,imdb", "tvdb")],
            backends[0].CatalogueSupport.Select(s => (s.ContentKind, string.Join(',', s.ProviderIds), string.Join(',', s.AlternateProviderIds),
                string.Join(',', s.RequiredAlternateProviderIds))));
        Assert.Equal(["tvdb"], Assert.Single(backends[1].CatalogueSupport).ProviderIds);
        var managers = loaded.Named.MediaManagers;
        Assert.Equal(
            [("shop", typeof(CaseMediaManager<First>).FullName, "series", "unmonitor:unmonitor,re-tag:retag"), ("vault", typeof(CaseMediaManager<Second>).FullName, "movie", "")],
            managers.Select(m => (m.Kind, m.ManagerType.FullName, string.Join(',', m.ContentKinds), string.Join(',', m.ActionKinds.Select(a => a.Kind + ":" + a.AuditDetailName)))));

        var view = (await host.ReadAsync<AddonListView>(await host.SendAsync(HttpMethod.Get, "/addons"))).Addons
            .Single(a => a.Id == LoaderContributionTests.AddonId);
        Assert.Equal(AddonStatus.Loaded, view.Status);
        Assert.Equal(["shop", "second"], view.Contributes["requestBackends"]);
        Assert.Equal(["shop", "vault"], view.Contributes["mediaManagers"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_addons_with_the_same_kind_string_load_side_by_side(DatabaseKind kind)
    {
        var spec = new ServiceCaseSpec([new BackendSpec("shop")], [new ManagerSpec("shop")]);
        var (db, _) = await InstallAsync(kind, spec);
        await InstallSecondAsync(db, spec);

        await using var host = await AddonFixtures.StartAsync(db);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Equal(
            [
                (AddonFixtures.ArrId, "sonarr,radarr", "sonarr,radarr"),
                .. AddonFixtures.FirstPartyIds.Where(id => id != AddonFixtures.ArrId).Select(id => (id, "", "")),
                (AddonFixture.Library.Id, "", ""),
                (LoaderContributionTests.AddonId, "shop", "shop"),
                (SecondId, "shop", "shop"),
            ],
            registry.Addons.Select(a => (a.Id, string.Join(',', a.Named.RequestBackends.Select(b => b.Kind)),
                string.Join(',', a.Named.MediaManagers.Select(m => m.Kind)))));
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
    }
}

/// <summary>
/// What <see cref="ServiceCaseAddon"/> registers, read from <c>services.json</c> in its addon folder: up to two request
/// backends and two media managers.
/// </summary>
public sealed record ServiceCaseSpec(IReadOnlyList<BackendSpec>? Backends = null, IReadOnlyList<ManagerSpec>? Managers = null)
{
    public const string FileName = "services.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record BackendSpec(
    string Kind,
    IReadOnlyList<string>? ContentKinds = null,
    IReadOnlyList<RequestCatalogueSupport>? Support = null,
    bool Advanced = false,
    bool Throws = false);

public sealed record ManagerSpec(
    string Kind,
    IReadOnlyList<string>? ContentKinds = null,
    IReadOnlyList<ManagerActionKind>? Actions = null,
    bool Throws = false);

public sealed class ServiceCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<ServiceCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, ServiceCaseSpec.FileName)), ServiceCaseSpec.Json)!;
        builder.Services.AddSingleton(spec);
        var backends = spec.Backends ?? [];
        if (backends.Count > 0)
            builder.AddRequestBackend<CaseRequestBackend<First>>(backends[0].Kind);
        if (backends.Count > 1)
            builder.AddRequestBackend<CaseRequestBackend<Second>>(backends[1].Kind);
        var managers = spec.Managers ?? [];
        if (managers.Count > 0)
            builder.AddMediaManager<CaseMediaManager<First>>(managers[0].Kind);
        if (managers.Count > 1)
            builder.AddMediaManager<CaseMediaManager<Second>>(managers[1].Kind);
    }
}

public sealed class CaseRequestBackend<TSlot>(ServiceCaseSpec spec) : IRequestBackend
{
    private readonly BackendSpec _spec = spec.Backends![typeof(TSlot) == typeof(First) ? 0 : 1];

    public IReadOnlyList<string> ContentKinds =>
        _spec.Throws ? throw new InvalidOperationException("the content kinds are not ready.") : _spec.ContentKinds ?? [ServiceRules.Movie];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport =>
        _spec.Support ?? [new RequestCatalogueSupport(ServiceRules.Movie, ["bookdb"], [], [])];

    public bool SupportsAdvancedOptions => _spec.Advanced;

    public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

    public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
        Task.FromResult(RequestSendOutcome.Failed("not-sent", "The case backend sends nothing."));

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable("case"));

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable("case"));

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable("case"));

    public string? HoldingQuality(HoldingQualityInput input) => null;
}

public sealed class CaseMediaManager<TSlot>(ServiceCaseSpec spec) : IMediaManager
{
    private readonly ManagerSpec _spec = spec.Managers![typeof(TSlot) == typeof(First) ? 0 : 1];

    public IReadOnlyList<string> ContentKinds =>
        _spec.Throws ? throw new InvalidOperationException("the content kinds are not ready.") : _spec.ContentKinds ?? [ServiceRules.Movie];

    public IReadOnlyList<ManagerActionKind> ActionKinds => _spec.Actions ?? [];

    public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ManagerCoverage>>([]);

    public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case manager owns nothing.");

    public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<ManagerEntryFiles>.Unavailable("case"));

    public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Unavailable("case"));

    public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Unavailable("case"));

    public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<ManagerEntryRemoval>.Unavailable("case"));
}
