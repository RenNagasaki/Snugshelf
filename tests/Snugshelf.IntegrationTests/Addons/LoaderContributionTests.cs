using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The contribution checks of start step 8a that no fixture addon trips (criterion "Load checks"): each case is an
/// <see cref="IAddon"/> of this assembly, loaded from a copy of it in its own addon folder next to the Full fixture.
/// Names are namespaced by the addon id, so a collision is a second registration of the same name in one addon.
/// </summary>
public sealed class LoaderContributionTests(PostgresFixture postgres)
{
    internal const string AddonId = "org.example.contrib";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, string, string> Cases()
    {
        var cases = new (Type Addon, string Reason)[]
        {
            (typeof(LongNameAddon), "job '" + new string('a', 65) + "': the name does not match"),
            (typeof(OffPatternNameAddon), "timer 'Tick Tock': the name does not match"),
            (typeof(JobCollisionAddon), "job 'work' is registered twice."),
            (typeof(ClientEventCollisionAddon), "client event 'ping' is registered twice."),
            (typeof(EndpointCollisionAddon), "endpoint 'GET items/{x}' collides with 'GET items/{y}'."),
            (typeof(LockCollisionAddon), "lock 'gate' is registered twice."),
            (typeof(LockRankAddon), "lock 'gate': rank 50 is outside the addon band"),
            (typeof(ClientEventWithoutRuleAddon), "client event 'ping' has no visibility rule."),
            (typeof(ThrowingRuleAddon), "client event 'ping': the visibility rule threw in the self-check"),
            (typeof(ShortTimerAddon), "timer 'tick': interval 00:00:30 is outside 00:01:00..1.00:00:00."),
            (typeof(LongTimerAddon), "timer 'tick': interval 1.01:00:00 is outside 00:01:00..1.00:00:00."),
            (typeof(OpenApiSegmentAddon), "endpoint 'GET openapi.json': the first segment 'openapi.json' is reserved for the host."),
            (typeof(EnabledSegmentAddon), "endpoint 'PUT enabled/{value}': the first segment 'enabled' is reserved for the host."),
            (typeof(DeleteDataSegmentAddon), "endpoint 'POST delete-data': the first segment 'delete-data' is reserved for the host."),
            (typeof(UnlistedThemeSourceAddon), "'tunes' is registered but not listed in contributes.themeSources."),
            (typeof(OffPatternThemeSourceAddon), "theme source 'Tunes': the name does not match"),
        };
        var data = new TheoryData<DatabaseKind, string, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var (addon, reason) in cases)
                data.Add(kind, addon.FullName!, reason);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_refused_contribution_fails_only_that_addon(DatabaseKind kind, string entryType, string reason)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var addon = new AddonFixture(AppContext.BaseDirectory, AddonId, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(folder);
        File.Copy(typeof(LoaderContributionTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = AddonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.0 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entryType },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Contribution check" },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, AddonId, "1.0.0");

        await using var host = await AddonFixtures.StartAsync(db);

        await LoaderTests.AssertFailedAsync(host, addon, reason, AddonFixture.Full);
    }

    /// <summary>A contract 1.3.0 case: the entry type, its <c>contributes</c>, its translation files and the expected reason.</summary>
    private sealed record Case(Type Addon, JsonObject Contributes, IReadOnlyDictionary<string, string> Translations, string Reason);

    private const string ComicsLabel = """{ "libraryTypes.comics": "Comics" }""";

    private static JsonObject Comics(string libraryType = "comics") =>
        new() { ["libraryTypes"] = new JsonArray(libraryType), ["engines"] = new JsonArray("page-reader") };

    private static Dictionary<string, string> English(string json = ComicsLabel) => new() { ["en"] = json };

    /// <summary>
    /// The refusals of contract 1.3.0 (acceptance "Each refuses exactly the later addon"): the Library fixture
    /// (<c>org.example.books</c>) loads first in id order, the test built-ins add the library type <c>tapes</c>, the
    /// route <c>addon/org.example.contrib/builtin</c> and the navigation key <c>addon:org.example.contrib:taken</c>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Case> LibraryCases = new Dictionary<string, Case>
    {
        ["built-in type name"] = new(typeof(BuiltInNameAddon), Comics("tapes"),
            new Dictionary<string, string> { ["en"] = """{ "libraryTypes.tapes": "Tapes" }""" },
            "library type 'tapes' is already registered by the built-in library types."),
        ["earlier addon type name"] = new(typeof(EarlierNameAddon), Comics("books"),
            new Dictionary<string, string> { ["en"] = """{ "libraryTypes.books": "Books" }""" },
            "library type 'books' is already registered by addon org.example.books."),
        ["kind of an earlier addon with another descriptor"] = new(typeof(KindConflictAddon), Comics(), English(),
            "kind 'book' of library type 'comics' differs from the kind of the same name of library type 'books' of addon org.example.books."),
        ["kind of a built-in with another descriptor"] = new(typeof(BuiltInKindConflictAddon), Comics(), English(),
            "kind 'tape' of library type 'comics' differs from the kind of the same name of built-in library type 'tapes'."),
        ["item view of another addon's kind"] = new(typeof(ForeignKindViewAddon), Comics(), English(),
            "item view for kind 'book': the kind is not a kind of this addon's library types."),
        ["library view of another addon's type"] = new(typeof(ForeignLibraryViewAddon), Comics(), English(),
            "library view for 'books': the library type is not one of this addon's."),
        ["library tab of another addon's type"] = new(typeof(ForeignLibraryTabAddon), Comics(), English(),
            "library tab 'extra' for 'books': the library type is not one of this addon's."),
        ["playable kind without engine"] = new(typeof(NoEngineAddon), Comics(), English(),
            "library type 'comics': Kind 'comic' has the playable role Standalone and needs an engine."),
        ["engine not listed"] = new(typeof(ComicsAddon), new JsonObject { ["libraryTypes"] = new JsonArray("comics") }, English(),
            "'page-reader' is registered but not listed in contributes.engines."),
        ["container kind with engine"] = new(typeof(ContainerEngineAddon), Comics(), English(),
            "library type 'comics': Kind 'comic-series' has the container role Series and takes no engine."),
        ["kinds without a valid chain"] = new(typeof(NoChainAddon), Comics(), English(),
            "the kinds of library type 'comics' form no valid chain (a standalone kind, or a series, a series-group and a series-entry kind)."),
        ["type without items with kinds"] = new(typeof(NoItemsAddon), Comics(), English(),
            "library type 'comics' holds no items but registers kinds."),
        ["type calling itself otherwise"] = new(typeof(MisnamedAddon), Comics(), English(),
            "library type 'comics': the type calls itself 'comix'."),
        ["library type not listed"] = new(typeof(ComicsAddon), new JsonObject { ["engines"] = new JsonArray("page-reader") }, English(),
            "'comics' is registered but not listed in contributes.libraryTypes."),
        ["library type without English label"] = new(typeof(ComicsAddon), Comics(),
            new Dictionary<string, string> { ["de"] = """{ "libraryTypes.comics": "Comics" }""" },
            "library type 'comics' has no English label ('libraryTypes.comics' in translations/en.json)."),
        ["invalid ICU message"] = new(typeof(ComicsAddon), Comics(),
            new Dictionary<string, string> { ["en"] = ComicsLabel, ["de"] = """{ "count": "{count, plural, one {ein Heft}" }""" },
            "Invalid translations: translations/de.json: 'count' is no valid ICU message"),
        ["translation that is no string"] = new(typeof(ComicsAddon), Comics(),
            new Dictionary<string, string> { ["en"] = """{ "libraryTypes.comics": "Comics", "count": 3 }""" },
            "Invalid translations: translations/en.json: 'count' is not a string."),
        ["route shape taken"] = new(typeof(RouteShapeAddon), new JsonObject { ["routes"] = new JsonArray("shelf/{x}", "shelf/{y}") }, English(),
            "route 'shelf/{y}' has the shape of route 'shelf/{x}'."),
        ["route of a settings tab"] = new(typeof(SettingsRouteAddon),
            new JsonObject { ["routes"] = new JsonArray("settings/general"), ["settingsTabs"] = new JsonArray("general") }, English(),
            "settings tab 'general' has the shape of route 'settings/general'."),
        ["route of a built-in"] = new(typeof(BuiltInRouteAddon), new JsonObject { ["routes"] = new JsonArray("builtin") }, English(),
            "route 'builtin' has the shape of the built-in route 'addon/org.example.contrib/builtin'."),
        ["invalid route"] = new(typeof(InvalidRouteAddon), new JsonObject { ["routes"] = new JsonArray("{*rest}/more") }, English(),
            "route '{*rest}/more': the pattern is invalid"),
        ["navigation key twice"] = new(typeof(NavigationTwiceAddon), new JsonObject { ["navigation"] = new JsonArray("stats") }, English(),
            "navigation entry 'stats' is registered twice."),
        ["navigation key of a built-in"] = new(typeof(BuiltInNavigationAddon), new JsonObject { ["navigation"] = new JsonArray("taken") }, English(),
            "navigation entry 'taken': the key addon:org.example.contrib:taken is taken by a built-in entry."),
        ["settings tab twice"] = new(typeof(SettingsTabTwiceAddon), new JsonObject { ["settingsTabs"] = new JsonArray("general") }, English(),
            "settings tab 'general' is registered twice."),
        ["unknown slot"] = new(typeof(UnknownSlotAddon), new JsonObject { ["slots"] = new JsonArray("home:hub") }, English(),
            "slot section 'home:hub': the slot is not one of item.after-header, item.after-actions, item.after-children, item.end, search.results."),
        ["slot section not listed"] = new(typeof(SlotSectionAddon), new JsonObject { ["slots"] = new JsonArray("item.end:other") }, English(),
            "'item.end:notes' is registered but not listed in contributes.slots."),
        ["notification kind not listed"] = new(typeof(NotificationKindAddon), new JsonObject(), English(),
            "'arrived' is registered but not listed in contributes.notificationKinds."),
        ["notification kind off pattern"] = new(typeof(OffPatternNotificationKindAddon), new JsonObject { ["notificationKinds"] = new JsonArray("New Book") }, English(),
            "notification kind 'New Book': the name does not match"),
        ["endpoint name off pattern"] = new(typeof(OffPatternEndpointNameAddon), new JsonObject { ["endpoints"] = new JsonArray("GET items") }, English(),
            "endpoint name 'Items': the name does not match"),
        ["endpoint name twice"] = new(typeof(EndpointNameTwiceAddon), new JsonObject { ["endpoints"] = new JsonArray("GET items", "GET shelves") }, English(),
            "endpoint name 'list' is registered twice."),
    };

    public static TheoryData<DatabaseKind, string> LibraryCaseNames()
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var name in LibraryCases.Keys)
                data.Add(kind, name);
        }
        return data;
    }

    /// <summary>The built-ins the 1.3.0 cases collide with.</summary>
    private static void TestBuiltIns(IServiceCollection services)
    {
        services.AddSingleton<IBuiltInLibraryTypes>(new TestBuiltIns());
        services.AddSingleton<IBuiltInViewKeys>(new TestBuiltIns());
    }

    private Task<(TestDatabase Db, AddonFixture Addon)> InstallCaseAsync(DatabaseKind kind, Type entry, JsonObject contributes,
        IReadOnlyDictionary<string, string> translations) =>
        InstallCaseAsync(postgres, kind, entry, contributes, translations, ">=1.3 <2");

    /// <summary>The Library fixture plus <paramref name="entry"/> of this assembly as addon <c>org.example.contrib</c>.</summary>
    internal static async Task<(TestDatabase Db, AddonFixture Addon)> InstallCaseAsync(PostgresFixture postgres, DatabaseKind kind, Type entry,
        JsonObject contributes, IReadOnlyDictionary<string, string> translations, string contract)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        var addon = new AddonFixture(AppContext.BaseDirectory, AddonId, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(LoaderContributionTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        foreach (var (language, json) in translations)
            await File.WriteAllTextAsync(Path.Combine(folder, "translations", language + ".json"), json, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = AddonId,
            ["version"] = "1.0.0",
            ["contract"] = contract,
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entry.FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Contribution check" },
            ["contributes"] = contributes.DeepClone(),
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, AddonId, "1.0.0");
        return (db, addon);
    }

    [Theory]
    [MemberData(nameof(LibraryCaseNames))]
    public async Task A_refused_library_type_or_view_contribution_fails_only_that_addon(DatabaseKind kind, string name)
    {
        var @case = LibraryCases[name];
        var (db, addon) = await InstallCaseAsync(kind, @case.Addon, @case.Contributes, @case.Translations);

        await using var host = await AddonFixtures.StartAsync(db, TestBuiltIns);

        await LoaderTests.AssertFailedAsync(host, addon, @case.Reason, AddonFixture.Library);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_kind_with_the_same_descriptor_as_an_earlier_addon_and_every_view_registration_load(DatabaseKind kind)
    {
        var (db, _) = await InstallCaseAsync(kind, typeof(SharedKindAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray("pamphlets"),
            ["engines"] = new JsonArray("page-reader"),
            ["routes"] = new JsonArray("shelf/{id:guid}", "shelf/all"),
            ["slots"] = new JsonArray("item.end:notes"),
            ["navigation"] = new JsonArray("shelf"),
            ["settingsTabs"] = new JsonArray("general"),
            ["notificationKinds"] = new JsonArray("arrived"),
            ["endpoints"] = new JsonArray("GET items"),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.pamphlets": "Pamphlets" }""" });

        await using var host = await AddonFixtures.StartAsync(db, TestBuiltIns);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Equal([.. AddonFixtures.FirstPartyIds, AddonFixture.Library.Id, AddonId], registry.Addons.Select(a => a.Id));
        Assert.Equal(
            [(AddonFixtures.VideoId, "movies"), (AddonFixtures.VideoId, "shows"), (AddonFixtures.VideoId, "clips"), (AddonFixtures.YouTubeId, "youtube"), ("org.example.books", "books"), (AddonId, "pamphlets")],
            registry.LibraryTypes.Select(t => (t.Addon.Id, t.Type.Name)));
        Assert.Equal(registry.LibraryTypes[^2].Type.Kinds.Single(k => k.Name == "booklet"), registry.LibraryTypes[^1].Type.Kinds.Single());
    }
}

/// <summary>The test built-ins: library type <c>tapes</c> (kind <c>tape</c>), a route and a navigation key of the contribution addon.</summary>
internal sealed class TestBuiltIns : IBuiltInLibraryTypes, IBuiltInViewKeys
{
    public IReadOnlyList<ILibraryType> LibraryTypes { get; } = [new TapesType()];

    public IReadOnlyList<string> RoutePatterns { get; } = ["addon/org.example.contrib/builtin"];

    public IReadOnlyList<string> NavigationKeys { get; } = ["addon:org.example.contrib:taken"];

    public IReadOnlyList<string> SettingsTabKeys { get; } = [];

    private sealed class TapesType : TestLibraryType
    {
        public override string Name => "tapes";

        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("tape", KindRole.Standalone, KindFlags.Progress, engine: Engines.AudioPlayer)];
    }
}

/// <summary>A library type for loader tests: a name and kinds, nothing parsed, every setting valid.</summary>
public abstract class TestLibraryType : ILibraryType
{
    public abstract string Name { get; }

    public abstract IReadOnlyList<KindDescriptor> Kinds { get; }

    public bool HasFolders => true;

    public virtual bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => null;

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => null;

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}

public class ComicsType : TestLibraryType
{
    public override string Name => "comics";

    public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("comic", KindRole.Standalone, KindFlags.Listed, engine: Engines.PageReader)];
}

public sealed class NoView : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) => Task.FromResult<ViewDocument?>(null);
}

public sealed class NoDetails : IAddonNotificationDetails
{
    public Task<IReadOnlyDictionary<Guid, AddonNotificationDetail>> ResolveAsync(AddonViewer viewer, string language, IReadOnlyList<AddonNotificationRow> rows,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, AddonNotificationDetail>>(new Dictionary<Guid, AddonNotificationDetail>());
}

public sealed class ComicsAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<ComicsType>("comics");
}

public sealed class BuiltInNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Named>("tapes");

    public sealed class Named : ComicsType
    {
        public override string Name => "tapes";
    }
}

public sealed class EarlierNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Named>("books");

    public sealed class Named : ComicsType
    {
        public override string Name => "books";
    }
}

public sealed class KindConflictAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Conflicting>("comics");

    public sealed class Conflicting : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("book", KindRole.Standalone, KindFlags.Listed, engine: Engines.PageReader)];
    }
}

public sealed class BuiltInKindConflictAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Conflicting>("comics");

    public sealed class Conflicting : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("tape", KindRole.Standalone, KindFlags.Listed, engine: Engines.PageReader)];
    }
}

public sealed class ForeignKindViewAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<ComicsType>("comics");
        builder.AddItemView<NoView>("comic", "book");
    }
}

public sealed class ForeignLibraryViewAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<ComicsType>("comics");
        builder.AddLibraryView<NoView>("books");
    }
}

public sealed class ForeignLibraryTabAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<ComicsType>("comics");
        builder.AddLibraryTab<NoView>("books", "extra");
    }
}

public sealed class NoEngineAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<WithoutEngine>("comics");

    public sealed class WithoutEngine : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds => [new("comic", KindRole.Standalone, KindFlags.Listed)];
    }
}

public sealed class ContainerEngineAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<WithEngine>("comics");

    public sealed class WithEngine : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds =>
            [new("comic", KindRole.Standalone, KindFlags.Listed, engine: Engines.PageReader), new("comic-series", KindRole.Series, KindFlags.Listed, engine: Engines.PageReader)];
    }
}

public sealed class NoChainAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Broken>("comics");

    public sealed class Broken : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds { get; } =
            [new("comic-series", KindRole.Series, KindFlags.Listed), new("comic", KindRole.SeriesEntry, KindFlags.Listed, engine: Engines.PageReader)];
    }
}

public sealed class NoItemsAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<WithoutItems>("comics");

    public sealed class WithoutItems : ComicsType
    {
        public override bool HasItems => false;
    }
}

public sealed class MisnamedAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Misnamed>("comics");

    public sealed class Misnamed : ComicsType
    {
        public override string Name => "comix";
    }
}

public sealed class RouteShapeAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddViewRoute<NoView>("shelf/{x}");
        builder.AddViewRoute<NoView>("shelf/{y}");
    }
}

public sealed class SettingsRouteAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddViewRoute<NoView>("settings/general");
        builder.AddSettingsTab<NoView>("general");
    }
}

public sealed class BuiltInRouteAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddViewRoute<NoView>("builtin");
}

public sealed class InvalidRouteAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddViewRoute<NoView>("{*rest}/more");
}

public sealed class NavigationTwiceAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddNavigationEntry<NoView>("stats");
        builder.AddNavigationEntry<NoView>("stats");
    }
}

public sealed class BuiltInNavigationAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddNavigationEntry<NoView>("taken");
}

public sealed class SettingsTabTwiceAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddSettingsTab<NoView>("general");
        builder.AddSettingsTab<NoView>("general");
    }
}

public sealed class UnknownSlotAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddSlotSection<NoView>("home", "hub");
}

public sealed class SlotSectionAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddSlotSection<NoView>(ViewSlots.ItemEnd, "notes");
}

public sealed class NotificationKindAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddNotificationKind<NoDetails>("arrived");
}

public sealed class OffPatternNotificationKindAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddNotificationKind<NoDetails>("New Book");
}

public sealed class OffPatternEndpointNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapGet("items", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle, "Items");
}

public sealed class EndpointNameTwiceAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.MapGet("items", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle, "list");
        builder.MapGet("shelves", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle, "list");
    }
}

/// <summary>Shares <c>booklet</c> with the Library fixture under the same descriptor and registers one of every view kind.</summary>
public sealed class SharedKindAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<Pamphlets>("pamphlets");
        builder.AddItemView<NoView>("booklet");
        builder.AddLibraryView<NoView>("pamphlets");
        builder.AddLibraryTab<NoView>("pamphlets", "extra");
        builder.AddViewRoute<NoView>("shelf/{id:guid}");
        builder.AddViewRoute<NoView>("shelf/all");
        builder.AddSlotSection<NoView>(ViewSlots.ItemEnd, "notes");
        builder.AddNavigationEntry<NoView>("shelf");
        builder.AddSettingsTab<NoView>("general");
        builder.AddNotificationKind<NoDetails>("arrived");
        builder.MapGet("items", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle, "items");
    }

    public sealed class Pamphlets : ComicsType
    {
        public override string Name => "pamphlets";

        public override IReadOnlyList<KindDescriptor> Kinds { get; } =
            [new("booklet", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader)];
    }
}

public sealed class LongNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddJob<NoJob>(new string('a', 65));
}

public sealed class OffPatternNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("Tick Tock", TimeSpan.FromMinutes(5));
}

public sealed class JobCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddJob<NoJob>("work");
        builder.AddJob<NoJob>("work");
    }
}

public sealed class ClientEventCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddClientEvent("ping", (_, _) => true);
        builder.AddClientEvent("ping", (_, _) => false);
    }
}

public sealed class EndpointCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.MapGet("items/{x}", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
        builder.MapGet("items/{y}", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
    }
}

public sealed class LockCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLock("gate", 150);
        builder.AddLock("gate", 160);
    }
}

public sealed class LockRankAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLock("gate", 50);
}

public sealed class ClientEventWithoutRuleAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddClientEvent("ping", null!);
}

public sealed class ThrowingRuleAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddClientEvent("ping", (_, _) => throw new InvalidOperationException("no rule yet"));
}

public sealed class ShortTimerAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("tick", TimeSpan.FromSeconds(30));
}

public sealed class LongTimerAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("tick", TimeSpan.FromHours(25));
}

public sealed class OpenApiSegmentAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapGet("openapi.json", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
}

public sealed class EnabledSegmentAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapPut("enabled/{value}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, NoEndpoint.Handle);
}

public sealed class DeleteDataSegmentAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapPost("delete-data", AddonEndpointPolicy.Admin, AddonRateLimit.Api, NoEndpoint.Handle);
}

public sealed class UnlistedThemeSourceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<NoThemeSource>("tunes");
}

public sealed class OffPatternThemeSourceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<NoThemeSource>("Tunes");
}

public sealed class NoThemeSource : IThemeSource
{
    public Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThemeCandidate>>([]);
}

public sealed class NoJob : IAddonJobHandler
{
    public Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class NoTimer : IAddonTimer
{
    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class NoEndpoint
{
    public static Task<AddonResult> Handle(AddonRequest request) => Task.FromResult(AddonResult.NoContent());
}
