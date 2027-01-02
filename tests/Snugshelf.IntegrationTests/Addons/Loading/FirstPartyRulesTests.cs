using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>
/// The first-party rules of the loader and the registries (work package m8-video-addon scope 5 to 7) with the bundled test
/// addon <c>snugshelf.reels</c> (<see cref="ReelsAddon"/>: library type <c>reels</c>, kind <c>reel</c>) next to
/// <c>snugshelf.video</c>, the Library fixture and a third-party addon <c>org.example.contrib</c>, whose id sorts before it. Both providers.
/// </summary>
public sealed class FirstPartyRulesTests(PostgresFixture postgres)
{
    private const string ReelsId = "snugshelf.reels";
    private const string ContribId = LoaderContributionTests.AddonId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ProviderCaseSpec ReelProvider = new([new MetadataSpec("comicdb", ["reel", "movie"])]);

    /// <summary>A bundle folder with the signed packages of <see cref="ReelsAddon"/> and of the default bundle.</summary>
    private static string ReelsBundle(FirstPartyHost first) => Bundle(first, ReelsId, typeof(ReelsAddon),
        new JsonObject { ["libraryTypes"] = new JsonArray("reels"), ["engines"] = new JsonArray("video-player") },
        """{ "libraryTypes.reels": "Reels", "problems.speed_unknown": "This speed is not known." }""",
        """{ "libraryTypes.reels": "Filmrollen", "problems.speed_unknown": "Dieses Tempo ist nicht bekannt." }""");

    /// <summary>
    /// A bundle with <paramref name="entry"/> of this assembly as addon <paramref name="id"/>; <paramref name="alone"/> leaves out the
    /// rest of the default bundle, <paramref name="providers"/> is the spec of a <see cref="ProviderCaseAddon"/>.
    /// </summary>
    internal static string Bundle(FirstPartyHost first, string id, Type entry, JsonObject contributes, string english, string german,
        ProviderCaseSpec? providers = null, bool alone = false)
    {
        var folder = Path.Combine(first.Db.Root, "bundled-source");
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(entry.Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        File.WriteAllText(Path.Combine(folder, "translations", "en.json"), english);
        File.WriteAllText(Path.Combine(folder, "translations", "de.json"), german);
        if (providers is not null)
            File.WriteAllText(Path.Combine(folder, ProviderCaseSpec.FileName), JsonSerializer.Serialize(providers, ProviderCaseSpec.Json));
        File.WriteAllText(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = id,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.4 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entry.FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Bundled" },
            ["contributes"] = contributes,
        }.ToJsonString());
        var options = new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey };
        return first.Bundle(FirstPartyHost.BundleKey,
            [("bundled.snugaddon", TestPackages.Build(folder, options)),
                .. (alone ? [] : TestFirstPartyBundle.FoldersWithout(id)).Select((addon, i) => ($"default-{i}.snugaddon", TestPackages.Build(addon, options)))]);
    }

    /// <summary>The Library fixture and <paramref name="entry"/> as <c>org.example.contrib</c> in a fresh database.</summary>
    private Task<FirstPartyHost> InstallAsync(DatabaseKind kind, Type entry, JsonObject contributes, string english) =>
        InstallAsync(postgres, kind, entry, contributes, english, ReelProvider);

    internal static async Task<FirstPartyHost> InstallAsync(PostgresFixture postgres, DatabaseKind kind, Type entry, JsonObject contributes, string english,
        ProviderCaseSpec providers)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        await AddonFixtures.InstallAsync(first.Db, AddonFixture.Library);
        var folder = AddonFixtures.Folder(first.Db, new AddonFixture(AppContext.BaseDirectory, ContribId, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(entry.Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), english, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, ProviderCaseSpec.FileName), JsonSerializer.Serialize(providers, ProviderCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = ContribId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.4 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entry.FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Contribution check" },
            ["contributes"] = contributes,
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(first.Db, ContribId, "1.0.0");
        return first;
    }

    private Task<FirstPartyHost> InstallProviderAsync(DatabaseKind kind) =>
        InstallAsync(kind, typeof(ProviderCaseAddon), new JsonObject { ["metadataProviders"] = new JsonArray("comicdb") },
            """{ "metadataProviders.comicdb": "ComicDB" }""");

    private static async Task<JsonArray> ListAsync(ItemHost host, string path, string property) =>
        JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, path)).Content.ReadAsStringAsync(Ct))![property]!.AsArray();

    private static async Task<string> KindsOfComicdbAsync(ItemHost host) =>
        string.Join(',', (await ListAsync(host, "/metadata-providers", "providers")).Single(p => (string)p!["id"]! == "comicdb")!["kinds"]!.AsArray()
            .Select(k => (string)k!));

    private static async Task<List<(string Name, string? AddonId)>> TypesAsync(ItemHost host) =>
        [.. (await ListAsync(host, "/library-types", "types")).Select(t => ((string)t!["name"]!, (string?)t["addonId"]))];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task First_party_addons_load_first_their_types_lead_the_list_and_an_earlier_sorting_provider_serves_their_kind(DatabaseKind kind)
    {
        var first = await InstallProviderAsync(kind);

        await using var host = await first.StartAsync(ReelsBundle(first));

        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal([AddonFixtures.ArrId, AddonFixtures.NfoId, AddonFixtures.PlexId, ReelsId, AddonFixtures.TmdbId, AddonFixtures.VideoId, AddonFixtures.YouTubeId, AddonFixture.Library.Id, ContribId], host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Select(a => a.Id));
        Assert.Equal(
            [("reels", ReelsId), ("movies", AddonFixtures.VideoId), ("shows", AddonFixtures.VideoId), ("clips", AddonFixtures.VideoId), ("youtube", AddonFixtures.YouTubeId), ("books", AddonFixture.Library.Id)],
            await TypesAsync(host));
        Assert.Equal("reel,movie", await KindsOfComicdbAsync(host));
        Assert.Empty(ProviderLoaderTests.AbsentKinds(host));
        Assert.Equal(["comicdb"], host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().EffectiveList("reels", null).Select(p => p.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_third_party_provider_loads_while_the_first_party_addon_of_its_kind_is_disabled_and_serves_it_again_when_it_is_back(DatabaseKind kind)
    {
        var first = await InstallProviderAsync(kind);
        var bundle = ReelsBundle(first);
        await first.StartOnceAsync(bundle);
        await first.ChangeStateAsync(a => a.Enabled = false, ReelsId);

        await first.StartOnceAsync(bundle, async host =>
        {
            Assert.Equal(AddonStatus.Loaded, (await first.StateAsync(ContribId)).Status);
            Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
            Assert.Equal([(ContribId, "comicdb", "reel")], ProviderLoaderTests.AbsentKinds(host));
            Assert.Equal("movie", await KindsOfComicdbAsync(host));
            Assert.Equal(
                [("movies", AddonFixtures.VideoId), ("shows", AddonFixtures.VideoId), ("clips", AddonFixtures.VideoId), ("youtube", AddonFixtures.YouTubeId), ("books", AddonFixture.Library.Id)],
                await TypesAsync(host));
            return 0;
        });

        await first.ChangeStateAsync(a => a.Enabled = true, ReelsId);
        await using var again = await first.StartAsync(bundle);
        Assert.Empty(ProviderLoaderTests.AbsentKinds(again));
        Assert.Equal("reel,movie", await KindsOfComicdbAsync(again));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_type_keeps_core_codes_and_stores_every_settings_key_in_pascal_case(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        await using var host = await first.StartAsync(ReelsBundle(first));

        Assert.Equal(
            ("item.setting_invalid", "Diese Einstellung ist ungültig. Prüf den Wert und versuch es noch einmal.", "settings.Anime"),
            await RefusedAsync(host, new { anime = 1 }, "de"));
        Assert.Equal(
            ("item.setting_invalid", "This setting is not valid. Check the value and try again.", "settings.Anime"),
            await RefusedAsync(host, new { anime = 1 }, "en"));
        Assert.Equal(
            ("snugshelf.reels.speed_unknown", "Dieses Tempo ist nicht bekannt.", "settings.Speed"),
            await RefusedAsync(host, new { speed = 7 }, "de"));

        var created = await host.CreateLibraryAsync("Reels", "reels", host.Folder("reels"), new { anime = true, shelfColor = "red" });
        await using var db = await host.ContextAsync();
        Assert.Equal("""{"Anime":true,"ShelfColor":"red"}""", await db.Libraries.Where(l => l.Id == created.Id).Select(l => l.Settings).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Theme_sources_notification_kinds_and_home_hubs_of_a_first_party_addon_come_before_an_earlier_sorting_addon(DatabaseKind kind)
    {
        const string bundled = "snugshelf.order";
        const string texts = """{ "notificationKinds.arrived": "Arrived" }""";
        static JsonObject Contributes(params string[] hubs) => new()
        {
            ["themeSources"] = new JsonArray("tunes"),
            ["notificationKinds"] = new JsonArray("arrived"),
            ["hubs"] = new JsonArray([.. hubs.Select(h => (JsonNode)h)]),
        };
        var first = await InstallAsync(kind, typeof(EarlyHubOrderAddon), Contributes("beta", "alpha", "early"), texts);

        await using var host = await first.StartAsync(Bundle(first, bundled, typeof(OrderAddon), Contributes("beta", "alpha"), texts, texts));

        var books = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        await host.AddItemAsync(books.Id, ItemKind.Parse("booklet"), "Saga");
        Assert.Equal([$"{bundled}:tunes", AddonFixtures.VideoId + ":tvthemes", $"{ContribId}:tunes"],
            (await host.Host.Services.GetRequiredService<IThemeSourceProvider>().SourcesAsync(Ct)).Select(s => s.Name));
        Assert.Equal([$"{bundled}:arrived", AddonFixtures.YouTubeId + ":video", "org.example.books:new-book", $"{ContribId}:arrived"],
            (await ListAsync(host, "/users/me/notification-prefs", "kinds")).Select(k => (string)k!).Where(k => k.Contains(':', StringComparison.Ordinal)));
        Assert.Equal([$"{ContribId}:early", $"{bundled}:alpha", $"{bundled}:beta", $"{ContribId}:alpha", $"{ContribId}:beta"],
            (await ListAsync(host, "/home", "hubs")).Select(h => (string)h!["key"]!).Where(k => k.Contains(':', StringComparison.Ordinal)));
    }

    /// <summary>Code, detail and the one field of the refused <c>POST /libraries</c>; the field's text equals the detail.</summary>
    private static async Task<(string Code, string Detail, string Field)> RefusedAsync(ItemHost host, object settings, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/libraries")
        {
            Content = JsonContent.Create(new { name = "Refused", type = "reels", folders = new[] { host.Folder("refused") }, settings }),
        };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        var (field, text) = Assert.Single(body["errors"]!.AsObject());
        Assert.Equal((string)body["detail"]!, (string)text!);
        return ((string)body["code"]!, (string)body["detail"]!, field);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, typeof(ReelsTwiceAddon), "reels", "library type 'reels' is already registered by addon snugshelf.reels.")]
    [InlineData(DatabaseKind.Sqlite, typeof(ReelsTwiceAddon), "reels", "library type 'reels' is already registered by addon snugshelf.reels.")]
    [InlineData(DatabaseKind.Postgres, typeof(ReelConflictAddon), "comics",
        "kind 'reel' of library type 'comics' differs from the kind of the same name of library type 'reels' of addon snugshelf.reels.")]
    [InlineData(DatabaseKind.Sqlite, typeof(ReelConflictAddon), "comics",
        "kind 'reel' of library type 'comics' differs from the kind of the same name of library type 'reels' of addon snugshelf.reels.")]
    public async Task A_third_party_addon_taking_a_first_party_type_or_changing_its_kind_is_refused(DatabaseKind kind, Type entry, string type, string reason)
    {
        var first = await InstallAsync(kind, entry,
            new JsonObject { ["libraryTypes"] = new JsonArray(type), ["engines"] = new JsonArray("video-player", "page-reader") },
            $$"""{ "libraryTypes.{{type}}": "Taken" }""");

        await using var host = await first.StartAsync(ReelsBundle(first));

        Assert.Equal((AddonStatus.Failed, reason), ((await first.StateAsync(ContribId)).Status, (await first.StateAsync(ContribId)).Reason));
        Assert.Equal(ContribId, Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Scope);
        Assert.Equal([AddonFixtures.ArrId, AddonFixtures.NfoId, AddonFixtures.PlexId, ReelsId, AddonFixtures.TmdbId, AddonFixtures.VideoId, AddonFixtures.YouTubeId, AddonFixture.Library.Id], host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Select(a => a.Id));
    }
}

/// <summary>The library type <c>reels</c>: refuses an <c>Anime</c> that is no boolean with a core code and any <c>Speed</c> with an own one.</summary>
public class ReelsType : ILibraryType
{
    public string Name => "reels";

    public IReadOnlyList<KindDescriptor> Kinds { get; } =
        [new("reel", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer)];

    public IReadOnlyList<string> DefaultMetadataProviders { get; } = ["comicdb"];

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => null;

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings["Anime"] is { } anime && anime.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            return new SettingsProblem("item.setting_invalid", "Anime", "Anime is not true or false.");
        return settings.ContainsKey("Speed") ? new SettingsProblem("speed_unknown", "Speed", null) : null;
    }

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}

public sealed class ReelsAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<ReelsType>("reels");
}

/// <summary>One theme source, one notification kind and the hubs <c>beta</c> and <c>alpha</c> of equal order.</summary>
public class OrderAddon : IAddon
{
    public virtual void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var titles = new Dictionary<string, string> { ["en"] = "Newest" };
        builder.AddThemeSource<LongThemeSource>("tunes");
        builder.AddNotificationKind<NoDetails>("arrived");
        builder.AddHomeHub<NewestItems>("beta", 150, titles);
        builder.AddHomeHub<NewestItems>("alpha", 150, titles);
    }

    public sealed class NewestItems : IAddonHomeHub
    {
        public async Task<IReadOnlyList<Guid>> GetAsync(AddonViewer viewer, IItemQuery items, CancellationToken cancellationToken) =>
            [.. (await items.NewestAsync(viewer, null, null, 20, cancellationToken)).Select(i => i.Id)];
    }
}

/// <summary><see cref="OrderAddon"/> with one more hub of a lower order.</summary>
public sealed class EarlyHubOrderAddon : OrderAddon
{
    public override void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.Configure(builder);
        builder.AddHomeHub<NewestItems>("early", 120, new Dictionary<string, string> { ["en"] = "Newest" });
    }
}

public sealed class ReelsTwiceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<ReelsType>("reels");
}

public sealed class ReelConflictAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLibraryType<Conflicting>("comics");

    public sealed class Conflicting : ComicsType
    {
        public override IReadOnlyList<KindDescriptor> Kinds { get; } = [new("reel", KindRole.Standalone, KindFlags.Progress, engine: Engines.PageReader)];
    }
}
