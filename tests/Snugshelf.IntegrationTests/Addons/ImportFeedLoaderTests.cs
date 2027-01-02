using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The import source and feed source checks of start step 8a (contract 1.6.0, work package decision 11): the Library
/// fixture (<c>org.example.books</c>, type <c>books</c> with items and an own library view) loads first,
/// <see cref="ImportFeedCaseAddon"/> is the case addon. <c>youtube</c> of the first-party addon has
/// an own library view, the test built-in <c>radio</c> has no items. Both providers.
/// </summary>
public sealed class ImportFeedLoaderTests(PostgresFixture postgres)
{
    private const string Contract = ">=1.6 <2";
    private const string EarlierId = "org.example.casts";
    private const string LaterId = "org.example.second";
    private const string Name32 = "a2345678901234567890123456789012";

    private const string Labels = """
        {
          "importSources.shop": "Shop",
          "importSources.a2345678901234567890123456789012": "Long",
          "feedSources.casts": "Casts",
          "feedSources.two": "Two",
          "libraryTypes.pods": "Pods",
          "libraryTypes.leaflets": "Leaflets",
          "libraryTypes.streams": "Streams",
          "libraryTypes.later": "Later",
          "libraryTypes.earlycasts": "Early casts"
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly OwnTypeSpec Pods = new("pods");

    private sealed record Case(ImportFeedCaseSpec Spec, string Reason, string Labels = Labels, JsonObject? Contributes = null);

    private static readonly IReadOnlyDictionary<string, Case> Cases = new Dictionary<string, Case>
    {
        ["import source name off pattern"] = new(new(["Shop"]), "import source 'Shop': the name does not match ^[a-z0-9][a-z0-9-]{0,31}$."),
        ["import source name with a leading hyphen"] = new(new(["-a"]), "import source '-a': the name does not match"),
        ["import source name of 33 characters"] = new(new([Name32 + "3"]), $"import source '{Name32}3': the name does not match"),
        ["import source twice"] = new(new(["shop", "shop"]), "import source 'shop' is registered twice."),
        ["watchlists without their source"] = new(new(["shop"], Watchlists: ["other"]),
            "watchlists of import source 'other': the addon registers no import source of that name."),
        ["account profiles without their source"] = new(new(AccountProfiles: ["shop"]),
            "account profiles of import source 'shop': the addon registers no import source of that name."),
        ["self-import without its source"] = new(new(["shop"], SelfImports: ["other"]),
            "self-import of import source 'other': the addon registers no import source of that name."),
        ["watchlists twice for one source"] = new(new(["shop"], Watchlists: ["shop", "shop"]),
            "watchlists of import source 'shop' is registered twice."),
        ["import source without English label"] = new(new(["shop"]),
            "import source 'shop' has no English label ('importSources.shop' in translations/en.json).", "{}"),
        ["import source not listed"] = new(new(["shop"]), "'shop' is registered but not listed in contributes.importSources.",
            Contributes: new JsonObject { ["feedSources"] = new JsonArray() }),
        ["second feed source"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio"]), new FeedCaseSpec("two", ["radio"])]),
            "feed source 'two': the addon registers a second feed source; at most one is allowed."),
        ["feed source name off pattern"] = new(new(FeedSources: [new FeedCaseSpec("a b", ["radio"])]),
            "feed source 'a b': the name does not match ^[a-z0-9][a-z0-9-]{0,31}$."),
        ["feed source without library types"] = new(new(FeedSources: [new FeedCaseSpec("casts", [])]), "feed source 'casts' serves no library type."),
        ["feed source with an unknown library type"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["nowhere"])]),
            "feed source 'casts' serves the library type 'nowhere', which is neither a built-in type, a type of an addon earlier in load order nor a type of this addon."),
        ["feed source with a library type twice"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio", "radio"])]),
            "library type of feed source 'casts' 'radio' is registered twice."),
        ["feed source on a built-in type with items"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["reels"])]),
            "feed source 'casts' serves the library type 'reels' (built-in), which holds items."),
        ["feed source on a first-party type with items"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["movies"])]),
            "feed source 'casts' serves the library type 'movies' (addon snugshelf.video), which holds items."),
        ["feed source on youtube"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio", "youtube"])]),
            "feed source 'casts' serves the library type 'youtube' (addon snugshelf.youtube), which has an own library view."),
        ["feed source on an earlier addon's type with items"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["books"])]),
            "feed source 'casts' serves the library type 'books' (addon org.example.books), which holds items."),
        ["feed source on an own type with items"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["leaflets"])],
                LibraryTypes: [new OwnTypeSpec("leaflets", HasItems: true)]),
            "feed source 'casts' serves the library type 'leaflets' (this addon), which holds items."),
        ["feed source on an own type with an own library view"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["pods", "streams"])],
                LibraryTypes: [Pods, new OwnTypeSpec("streams", LibraryView: true)]),
            "feed source 'casts' serves the library type 'streams' (this addon), which has an own library view."),
        ["feed source without English label"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio"])]),
            "feed source 'casts' has no English label ('feedSources.casts' in translations/en.json).", "{}"),
        ["feed source not listed"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio"])]),
            "'casts' is registered but not listed in contributes.feedSources.", Contributes: new JsonObject { ["importSources"] = new JsonArray() }),
        ["feed source throws while read"] = new(new(FeedSources: [new FeedCaseSpec("casts", ["radio"], Throws: true)]),
            "feed source 'casts': the library types are not ready."),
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

    private static void FeedBuiltIns(IServiceCollection services) => services.AddSingleton<IBuiltInLibraryTypes>(new RadioBuiltIns());

    private static JsonObject ContributesOf(ImportFeedCaseSpec spec)
    {
        var types = spec.LibraryTypes ?? [];
        return new JsonObject
        {
            ["importSources"] = new JsonArray([.. (spec.ImportSources ?? []).Distinct().Select(n => (JsonNode)n)]),
            ["feedSources"] = new JsonArray([.. (spec.FeedSources ?? []).Select(f => (JsonNode)f.Name)]),
            ["libraryTypes"] = new JsonArray([.. types.Select(t => (JsonNode)t.Name)]),
            ["engines"] = new JsonArray([.. types.Any(t => t.HasItems) ? [(JsonNode)Engines.PageReader] : Array.Empty<JsonNode>()]),
        };
    }

    private async Task<(TestDatabase Db, AddonFixture Addon)> InstallAsync(DatabaseKind kind, ImportFeedCaseSpec spec, string labels = Labels,
        JsonObject? contributes = null)
    {
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ImportFeedCaseAddon), contributes ?? ContributesOf(spec),
            new Dictionary<string, string> { ["en"] = labels }, Contract);
        await WriteSpecAsync(db, addon, spec);
        return (db, addon);
    }

    private static Task WriteSpecAsync(TestDatabase db, AddonFixture addon, ImportFeedCaseSpec spec) =>
        File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ImportFeedCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ImportFeedCaseSpec.Json), Ct);

    private static async Task InstallOtherAsync(TestDatabase db, string id, ImportFeedCaseSpec spec)
    {
        var addon = new AddonFixture(AppContext.BaseDirectory, id, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(ImportFeedLoaderTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), Labels, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = id,
            ["version"] = "1.0.0",
            ["contract"] = Contract,
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(ImportFeedCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Other import and feed addon" },
            ["contributes"] = ContributesOf(spec),
        }.ToJsonString(), Ct);
        await WriteSpecAsync(db, addon, spec);
        await AddonFixtures.AddStateAsync(db, id, "1.0.0");
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task A_refused_import_or_feed_source_fails_only_that_addon(DatabaseKind kind, string name)
    {
        var @case = Cases[name];
        var (db, addon) = await InstallAsync(kind, @case.Spec, @case.Labels, @case.Contributes);

        await using var host = await AddonFixtures.StartAsync(db, FeedBuiltIns);

        await LoaderTests.AssertFailedAsync(host, addon, @case.Reason, AddonFixture.Library);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_feed_source_naming_a_type_of_a_later_addon_is_refused_and_the_later_addon_loads(DatabaseKind kind)
    {
        var (db, addon) = await InstallAsync(kind, new ImportFeedCaseSpec(FeedSources: [new FeedCaseSpec("casts", ["later"])]));
        await InstallOtherAsync(db, LaterId, new ImportFeedCaseSpec(LibraryTypes: [new OwnTypeSpec("later")]));

        await using var host = await AddonFixtures.StartAsync(db, FeedBuiltIns);

        var state = await AddonFixtures.StateAsync(db, addon.Id);
        Assert.Equal(AddonStatus.Failed, state.Status);
        Assert.Equal(
            "feed source 'casts' serves the library type 'later', which is neither a built-in type, a type of an addon earlier in load order nor a type of this addon.",
            state.Reason);
        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Equal([.. AddonFixtures.FirstPartyIds, AddonFixture.Library.Id, LaterId], registry.Addons.Select(a => a.Id));
        Assert.Equal(["later"], registry.Find(LaterId)!.Named.LibraryTypes.Select(t => t.Name));
        Assert.Equal([addon.Id], (await host.NoticesAsync(AddonErrors.LoadFailed)).Select(n => n.Scope));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_source_with_all_three_capabilities_and_a_feed_source_load_and_are_listed_by_the_admin_api(DatabaseKind kind)
    {
        var spec = new ImportFeedCaseSpec(
            ["shop", Name32],
            Watchlists: ["shop"],
            AccountProfiles: ["shop"],
            SelfImports: ["shop"],
            FeedSources: [new FeedCaseSpec("casts", ["radio", "earlycasts", "pods"])],
            LibraryTypes: [Pods]);
        var (db, _) = await InstallAsync(kind, spec);
        await InstallOtherAsync(db, EarlierId, new ImportFeedCaseSpec(LibraryTypes: [new OwnTypeSpec("earlycasts")]));

        await using var host = await AddonFixtures.StartAsync(db, FeedBuiltIns);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        var loaded = registry.Find(LoaderContributionTests.AddonId);
        Assert.True(loaded is not null, (await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId)).Reason);
        Assert.Equal([.. AddonFixtures.FirstPartyIds, AddonFixture.Library.Id, EarlierId, LoaderContributionTests.AddonId], registry.Addons.Select(a => a.Id));
        Assert.Equal(
            [
                ("shop", typeof(CaseImportSource<First>).FullName, typeof(CaseWatchlists<First>).FullName,
                    typeof(CaseAccountProfiles<First>).FullName, typeof(CaseSelfImport<First>).FullName),
                (Name32, typeof(CaseImportSource<Second>).FullName, null, null, null),
            ],
            loaded.Named.ImportSources.Select(s => (s.Name, s.SourceType.FullName, s.WatchlistsType?.FullName, s.AccountProfilesType?.FullName,
                s.SelfImportType?.FullName)));
        var feed = loaded.Named.FeedSource;
        Assert.NotNull(feed);
        Assert.Equal(("casts", typeof(CaseFeedSource<First>).FullName), (feed.Name, feed.SourceType.FullName));
        Assert.Equal(["radio", "earlycasts", "pods"], feed.LibraryTypes);
        Assert.Null(registry.Find(EarlierId)!.Named.FeedSource);
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));

        var view = (await host.ReadAsync<AddonListView>(await host.SendAsync(HttpMethod.Get, "/addons"))).Addons
            .Single(a => a.Id == LoaderContributionTests.AddonId);
        Assert.Equal(AddonStatus.Loaded, view.Status);
        Assert.Equal(["shop", Name32], view.Contributes["importSources"]);
        Assert.Equal(["casts"], view.Contributes["feedSources"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_addons_with_import_source_shop_load_side_by_side(DatabaseKind kind)
    {
        var spec = new ImportFeedCaseSpec(["shop"], Watchlists: ["shop"]);
        var (db, _) = await InstallAsync(kind, spec);
        await InstallOtherAsync(db, LaterId, spec);

        await using var host = await AddonFixtures.StartAsync(db, FeedBuiltIns);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Equal(
            [.. AddonFixtures.FirstPartyIds.Select(id => (id, id == AddonFixtures.PlexId ? "plex" : "")), (AddonFixture.Library.Id, ""), (LoaderContributionTests.AddonId, "shop"), (LaterId, "shop")],
            registry.Addons.Select(a => (a.Id, string.Join(',', a.Named.ImportSources.Select(s => s.Name)))));
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
    }
}

/// <summary>The test built-in library type <c>radio</c>: no items, no built-in library view, so a feed source may serve it; <c>reels</c> holds items.</summary>
internal sealed class RadioBuiltIns : IBuiltInLibraryTypes
{
    public IReadOnlyList<ILibraryType> LibraryTypes { get; } = [new RadioType(), new ReelsType()];

    private sealed class RadioType : TestLibraryType
    {
        public override string Name => "radio";

        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [];

        public override bool HasItems => false;
    }

    private sealed class ReelsType : TestLibraryType
    {
        public override string Name => "reels";

        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("reel", KindRole.Standalone, KindFlags.Progress, engine: Engines.VideoPlayer)];
    }
}

/// <summary>
/// What <see cref="ImportFeedCaseAddon"/> registers, read from <c>imports.json</c> in its addon folder: up to two import
/// sources, two of each capability, two feed sources and two library types.
/// </summary>
public sealed record ImportFeedCaseSpec(
    IReadOnlyList<string>? ImportSources = null,
    IReadOnlyList<string>? Watchlists = null,
    IReadOnlyList<string>? AccountProfiles = null,
    IReadOnlyList<string>? SelfImports = null,
    IReadOnlyList<FeedCaseSpec>? FeedSources = null,
    IReadOnlyList<OwnTypeSpec>? LibraryTypes = null)
{
    public const string FileName = "imports.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record FeedCaseSpec(string Name, IReadOnlyList<string> LibraryTypes, bool Throws = false);

/// <summary>An own library type: without items (no kinds) unless <see cref="HasItems"/>; <see cref="LibraryView"/> adds an own library view.</summary>
public sealed record OwnTypeSpec(string Name, bool HasItems = false, bool LibraryView = false);

public sealed class ImportFeedCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<ImportFeedCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, ImportFeedCaseSpec.FileName)), ImportFeedCaseSpec.Json)!;
        builder.Services.AddSingleton(spec);
        Register(spec.ImportSources, builder.AddImportSource<CaseImportSource<First>>, builder.AddImportSource<CaseImportSource<Second>>);
        Register(spec.Watchlists, builder.AddImportWatchlists<CaseWatchlists<First>>, builder.AddImportWatchlists<CaseWatchlists<Second>>);
        Register(spec.AccountProfiles, builder.AddImportAccountProfiles<CaseAccountProfiles<First>>, builder.AddImportAccountProfiles<CaseAccountProfiles<Second>>);
        Register(spec.SelfImports, builder.AddImportSelfImport<CaseSelfImport<First>>, builder.AddImportSelfImport<CaseSelfImport<Second>>);
        Register(spec.FeedSources?.Select(f => f.Name).ToList(), builder.AddFeedSource<CaseFeedSource<First>>, builder.AddFeedSource<CaseFeedSource<Second>>);
        var types = spec.LibraryTypes ?? [];
        Register(types.Select(t => t.Name).ToList(), builder.AddLibraryType<CaseLibraryType<First>>, builder.AddLibraryType<CaseLibraryType<Second>>);
        foreach (var type in types.Where(t => t.LibraryView))
            builder.AddLibraryView<NoView>(type.Name);
    }

    private static void Register(IReadOnlyList<string>? names, Action<string> first, Action<string> second)
    {
        if (names is { Count: > 0 })
            first(names[0]);
        if (names is { Count: > 1 })
            second(names[1]);
    }
}

public sealed class CaseLibraryType<TSlot>(ImportFeedCaseSpec spec) : TestLibraryType
{
    private readonly OwnTypeSpec _spec = spec.LibraryTypes![typeof(TSlot) == typeof(First) ? 0 : 1];

    public override string Name => _spec.Name;

    public override IReadOnlyList<KindDescriptor> Kinds =>
        _spec.HasItems ? [new KindDescriptor("leaflet", KindRole.Standalone, KindFlags.Listed, engine: Engines.PageReader)] : [];

    public override bool HasItems => _spec.HasItems;
}

public sealed class CaseFeedSource<TSlot>(ImportFeedCaseSpec spec) : IFeedSource
{
    private readonly FeedCaseSpec _spec = spec.FeedSources![typeof(TSlot) == typeof(First) ? 0 : 1];

    public IReadOnlyList<string> LibraryTypes =>
        _spec.Throws ? throw new InvalidOperationException("the library types are not ready.") : _spec.LibraryTypes;

    public Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case feed source is never called.");

    public Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case feed source is never called.");

    public Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case feed source is never called.");
}

public sealed class CaseImportSource<TSlot> : IImportSource
{
    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case import source is never called.");

    public IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case import source is never called.");

    public IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case import source is never called.");

    public IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case import source is never called.");
}

public sealed class CaseWatchlists<TSlot> : IImportWatchlists
{
    public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case watchlists are never called.");
}

public sealed class CaseAccountProfiles<TSlot> : IImportAccountProfiles
{
    public Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case account profiles are never called.");

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case account profiles are never called.");
}

public sealed class CaseSelfImport<TSlot> : IImportSelfImport
{
    public Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken) => throw new NotSupportedException("The case self-import is never called.");

    public Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case self-import is never called.");

    public Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case self-import is never called.");

    public Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case self-import is never called.");

    public Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case self-import is never called.");

    public string AccountKeyOn(ImportIdentity identity, ImportServer server) => throw new NotSupportedException("The case self-import is never called.");

    public Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The case self-import is never called.");

    public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist) =>
        throw new NotSupportedException("The case self-import is never called.");
}
