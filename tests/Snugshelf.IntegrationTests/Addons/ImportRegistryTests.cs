using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Data;
using Snugshelf.Import;
using Snugshelf.Import.Registries;
using Snugshelf.Import.SelfImport;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;
using ImportItemKinds = Snugshelf.Addons.Abstractions.Imports.ImportItemKinds;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The import source registry after start step 8a (contract 1.6.0, decisions 12 and 13): registry order and capabilities,
/// the availability snapshot, the guarded calls of addon sources and capabilities, unwrapped built-ins. Addons are
/// <see cref="ImportCaseAddon"/> under two ids and the Full fixture (<c>fullimport</c> with its member modes); the built-in
/// is a test fake. Both providers.
/// </summary>
public sealed class ImportRegistryTests(PostgresFixture postgres)
{
    private const string A = "org.example.imp-a";
    private const string B = "org.example.imp-b";
    private const string Plex = "snugshelf.plex";
    private const string FullType = "org.example.full:fullimport";

    private static readonly TestFirstPartyBundle WithoutPlex = new(TestFirstPartyBundle.FoldersWithout(Plex));
    private static readonly SourceConnection Connection = new(new Uri("http://source.example.org"), "token");
    private static readonly SourceAccount Owner = new("owner", "Owner", null, SourceAccountAccess.Full);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InstallAsync(TestDatabase db, string addonId, ImportCaseSpec spec, string mode = ImportCaseModes.Ok)
    {
        await WriteAddonAsync(AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0")), addonId, spec, mode);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private static async Task WriteAddonAsync(string folder, string addonId, ImportCaseSpec spec, string mode, int storeSchemaVersion = 0)
    {
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(ImportRegistryTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        var labels = new JsonObject();
        foreach (var name in spec.Sources)
            labels["importSources." + name] = name;
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), labels.ToJsonString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, ImportCaseSpec.FileName), JsonSerializer.Serialize(spec, ImportCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, ImportCaseSpec.ModeFile), mode, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.6 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(ImportCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Import case" },
            ["contributes"] = new JsonObject { ["importSources"] = new JsonArray([.. spec.Sources.Select(n => (JsonNode)n)]) },
            ["storeSchemaVersion"] = storeSchemaVersion,
        }.ToJsonString(), Ct);
    }

    /// <summary>A bundle with <see cref="ImportCaseAddon"/> as <c>snugshelf.plex</c>, store schema 1 as its data copy needs.</summary>
    private static async Task<string> PlexBundleAsync(FirstPartyHost images, ImportCaseSpec spec)
    {
        var folder = Path.Combine(images.Db.Root, "plex-source");
        await WriteAddonAsync(folder, Plex, spec, ImportCaseModes.Ok, storeSchemaVersion: 1);
        return images.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
    }

    private static async Task<List<(string? Type, string? AddonId, string? LabelKey)>> SourceTypesAsync(ItemHost host)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/import/source-types");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return [.. document.RootElement.EnumerateArray().Select(t =>
            (t.GetProperty("type").GetString(), t.GetProperty("addonId").GetString(), t.GetProperty("labelKey").GetString()))];
    }

    private static async Task SetModeAsync(ItemHost host, string addonId, string mode) =>
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(host.Db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0")),
            ImportCaseSpec.ModeFile), mode, Ct);

    private static void OnlyBuiltIn(IServiceCollection services, IBuiltInImportSource builtIn)
    {
        services.RemoveAll<IBuiltInImportSource>();
        services.AddSingleton(builtIn);
    }

    private static async Task<ImportSourceHandle> HandleAsync(IServiceProvider services, string type)
    {
        var snapshot = await services.GetRequiredService<IImportSourceSnapshots>().TakeAsync(Ct);
        Assert.True(services.GetRequiredService<IImportSources>().TryGet(type, snapshot, out var handle), $"{type} is not available.");
        return handle;
    }

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var element in source)
            list.Add(element);
        return list;
    }

    private static async Task<string> CodeAsync(Func<Task> call) => (await Assert.ThrowsAsync<SourceUnavailableException>(call)).Code;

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
    public void The_instances_are_read_only_after_the_freeze()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();
        var guard = new AddonFailureGuard(empty, TimeProvider.System, NullLogger<AddonFailureGuard>.Instance);
        var registry = new ImportSourceRegistry();
        var sources = new ContractImportSources([new FakeBuiltInImportSource()], new AddonRegistry(), registry, new AddonImportCalls(guard, TimeProvider.System));

        Assert.Equal("The import sources are read before start step 8a froze them.",
            Assert.Throws<InvalidOperationException>(() => sources.Types(ImportSourceSnapshot.None)).Message);
        Assert.Equal("The import sources are read before start step 8a froze them.",
            Assert.Throws<InvalidOperationException>(() => sources.TryGet("fake", ImportSourceSnapshot.None, out _)).Message);
        Assert.False(registry.IsFrozen);

        sources.Freeze();

        Assert.True(registry.IsFrozen);
        Assert.Equal(["fake"], sources.Types(ImportSourceSnapshot.None));
        Assert.False(sources.TryGet("other", ImportSourceSnapshot.None, out _));
        Assert.Equal("The import source registry is frozen already.", Assert.Throws<InvalidOperationException>(sources.Freeze).Message);
    }

    [Fact]
    public void A_built_in_type_registered_twice_stops_the_freeze()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();
        var guard = new AddonFailureGuard(empty, TimeProvider.System, NullLogger<AddonFailureGuard>.Instance);
        var sources = new ContractImportSources([new FakeBuiltInImportSource(), new FakeBuiltInImportSource()], new AddonRegistry(),
            new ImportSourceRegistry(), new AddonImportCalls(guard, TimeProvider.System));

        Assert.Equal("The import source type 'fake' is registered twice.", Assert.Throws<InvalidOperationException>(sources.Freeze).Message);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Built_ins_come_first_then_addons_by_id_and_registration_order_and_a_disabled_addon_is_absent(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, B, new ImportCaseSpec(["zeta", "alpha"]));
        await InstallAsync(db, A, new ImportCaseSpec(["zeta", "alpha"], Capable: ["alpha"]));
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.UseFirstPartyBundle(WithoutPlex);
            OnlyBuiltIn(s, new FakeBuiltInImportSource());
        });
        var services = host.Host.Services;
        var registry = services.GetRequiredService<IImportSourceRegistry>();
        var sources = services.GetRequiredService<IImportSources>();
        var snapshots = services.GetRequiredService<IImportSourceSnapshots>();

        string[] all = ["fake", $"{A}:zeta", $"{A}:alpha", $"{B}:zeta", $"{B}:alpha"];
        Assert.Equal(
            [
                ("snugshelf.fake", "fake", true, "watchlists"), (A, $"{A}:zeta", false, ""), (A, $"{A}:alpha", false, "watchlists,accountProfiles,selfImport"),
                (B, $"{B}:zeta", false, ""), (B, $"{B}:alpha", false, ""),
            ],
            registry.All.Select(i => (i.AddonId, i.Type, i.BuiltIn, string.Join(",", i.Capabilities))));
        var first = await snapshots.TakeAsync(Ct);
        Assert.Equal(all, sources.Types(first));
        Assert.True(sources.TryGet($"{A}:alpha", first, out var alpha));
        Assert.Equal(($"{A}:alpha", A, true, true, true), (alpha.Type, alpha.AddonId, alpha.Watchlists is not null, alpha.AccountProfiles is not null, alpha.SelfImport is not null));
        Assert.True(sources.TryGet($"{A}:zeta", first, out var zeta));
        Assert.Equal(($"{A}:zeta", false, false, false), (zeta.Source.SourceType, zeta.Watchlists is not null, zeta.AccountProfiles is not null, zeta.SelfImport is not null));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{A}/enabled", new { enabled = false })).StatusCode);
        var disabled = await snapshots.TakeAsync(Ct);

        Assert.Equal(["fake", $"{B}:zeta", $"{B}:alpha"], sources.Types(disabled));
        Assert.False(sources.TryGet($"{A}:alpha", disabled, out _));
        Assert.Null(registry.AvailableFor(disabled, $"{A}:alpha"));
        Assert.Equal((A, false), (registry.Find($"{A}:alpha")!.AddonId, registry.Find($"{A}:alpha")!.BuiltIn));
        Assert.Equal(5, registry.All.Count);
        Assert.Equal(["fake"], sources.Types(ImportSourceSnapshot.None));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_reserved_name_of_its_addon_gets_the_bare_type_and_every_other_name_the_addon_id(DatabaseKind kind)
    {
        var images = await FirstPartyHost.CreateAsync(kind, postgres);
        await InstallAsync(images.Db, A, new ImportCaseSpec(["plex"]));
        var bundle = await PlexBundleAsync(images, new ImportCaseSpec(["plex", "other"], Capable: ["plex"]));
        await using var host = await images.StartAsync(bundle, s => OnlyBuiltIn(s, new FakeBuiltInImportSource()));

        Assert.Equal(
            [("snugshelf.fake", "fake", true), (Plex, "plex", false), (Plex, Plex + ":other", false), (A, A + ":plex", false)],
            host.Host.Services.GetRequiredService<IImportSourceRegistry>().All.Select(i => (i.AddonId, i.Type, i.BuiltIn)));
        Assert.Equal(
            [("fake", "snugshelf.fake", "types.fake"), ("plex", Plex, "types.plex"), (Plex + ":other", Plex, "importSources.other"), (A + ":plex", A, "importSources.plex")],
            await SourceTypesAsync(host));
        var handle = await HandleAsync(host.Host.Services, "plex");
        Assert.Equal(("plex", "plex", true), (handle.Type, handle.Source.SourceType, handle.SelfImport is not null));
        Assert.Equal("case-server", (await handle.Source.TestAsync(Connection, Ct)).SourceInstanceKey);

        using var created = await host.SendAsync(HttpMethod.Post, "/import/sources",
            new { type = "plex", name = "Library", url = "http://source.example.org", token = "token" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await using var db = await host.ContextAsync();
        Assert.Equal(["plex"], db.ImportSources.Select(s => s.Type).ToList());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_built_in_of_the_reserved_type_of_a_loaded_addon_stops_the_start(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        await using var host = await db.StartHostAsync(s => s.AddSingleton<IBuiltInImportSource>(new FakeBuiltInImportSource(Plex, "plex")), Ct);

        Assert.Equal(ExitCodes.LibraryTypesInvalid, host.ExitCode);
        Assert.Contains("The import source type 'plex' is registered twice.", host.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_built_in_runs_unwrapped_passes_unchecked_and_never_raises_the_notice(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await AddonFixtures.StartAsync(db, s => OnlyBuiltIn(s, new FakeBuiltInImportSource()));
        var handle = await HandleAsync(host.Host.Services, "fake");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => handle.Source.TestAsync(Connection, Ct));
        var accounts = await ListAsync(handle.Source.GetAccountsAsync(Connection, Ct));
        var watchlist = await handle.Watchlists!.ReadAsync(Connection, Owner, Ct);

        Assert.Equal("built-in test broke.", thrown.Message);
        Assert.Equal(new string('k', ImportRules.MaxAccountKeyLength + 1), Assert.Single(accounts).Key);
        Assert.Equal("Bad\u0007Title", Assert.Single(watchlist.Entries).Title);
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_valid_addon_answer_passes_mapped_and_the_counters_reach_the_caller_once_the_states_finished(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new ImportCaseSpec(["shop"], Capable: ["shop"]));
        await using var host = await AddonFixtures.StartAsync(db);
        var handle = await HandleAsync(host.Host.Services, $"{A}:shop");
        var counters = new SourceReadCounters();

        var info = await handle.Source.TestAsync(Connection, Ct);
        var accounts = await ListAsync(handle.Source.GetAccountsAsync(Connection, Ct));
        var items = await ListAsync(handle.Source.GetItemsAsync(Connection, info.Libraries[0], Ct));
        var states = await ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"], Counters: counters), Ct));
        var sessions = await handle.Source.GetActiveSessionsAsync(Connection, Ct);
        var watchlist = await handle.Watchlists!.ReadAsync(Connection, Owner, Ct);
        var profile = await handle.AccountProfiles!.GetAsync(Connection, Owner, Ct);
        var picture = await handle.AccountProfiles.DownloadPictureAsync(new Uri("https://images.example.org/owner.png"), 4, Ct);
        var pin = await handle.SelfImport!.CreatePinAsync(Ct);
        var identity = await handle.SelfImport.GetIdentityAsync("t", Ct);
        var server = Assert.Single(await handle.SelfImport.GetServersAsync("t", Ct));
        var playlist = Assert.Single(await handle.SelfImport.GetPlaylistsAsync(Connection, Ct));

        Assert.Equal(("case-server", SourcePlatform.Windows, "1", ImportItemKind.Movie), (info.SourceInstanceKey, info.Platform, info.Libraries[0].Key, info.Libraries[0].Kind));
        Assert.Equal(["owner", "guest"], accounts.Select(a => a.Key));
        Assert.Equal(("1:a", ImportItemKind.Movie, "603"), (Assert.Single(items).Key, items[0].Kind, items[0].ExternalIds["tmdb"]));
        Assert.Equal(("1:a", 2, "p-1"), (Assert.Single(states).SourceItemKey, states[0].PlayCount, states[0].Plays[0].SourceKey));
        Assert.Equal((3L, 1L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
        Assert.Equal("1:a", Assert.Single(sessions!).SourceItemKey);
        Assert.Equal((DiscoverKind.Show, "Harbour"), (Assert.Single(watchlist.Entries).Kind, watchlist.Entries[0].Title));
        Assert.Equal("Owner Person", profile!.Name);
        Assert.Equal([1, 2, 3, 4], picture);
        Assert.Equal(("pin-1", "CODE"), (pin.PinId, pin.Code));
        Assert.Equal("owner", identity.AccountId);
        Assert.Equal("owner", handle.SelfImport.AccountKeyOn(identity, server));
        Assert.Equal("case-server:pl-1", handle.SelfImport.PlaylistImportKey(server.MachineIdentifier, playlist));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throwing_slow_and_invalid_answers_fail_as_source_failed_with_one_notice(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new ImportCaseSpec(["shop"], Capable: ["shop"]));
        await using var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock));
        var handle = await HandleAsync(host.Host.Services, $"{A}:shop");
        var identity = new SelfImportIdentity("owner", "Owner");
        var server = new SelfImportServer("case-server", "Case", true, null);
        var codes = new List<string>();

        await SetModeAsync(host, A, ImportCaseModes.Throws);
        codes.Add(await CodeAsync(() => handle.Source.TestAsync(Connection, Ct)));
        codes.Add(await CodeAsync(() => ListAsync(handle.Source.GetAccountsAsync(Connection, Ct))));
        codes.Add(await CodeAsync(() => handle.Watchlists!.ReadAsync(Connection, Owner, Ct)));
        codes.Add(await CodeAsync(() => handle.SelfImport!.CreatePinAsync(Ct)));
        codes.Add(Assert.Throws<SourceUnavailableException>(() => handle.SelfImport!.AccountKeyOn(identity, server)).Code);

        await SetModeAsync(host, A, ImportCaseModes.Slow);
        var slowTest = handle.Source.TestAsync(Connection, Ct);
        clock.Advance(ImportCallLimits.Admin);
        codes.Add(await CodeAsync(() => slowTest));
        var slowItems = ListAsync(handle.Source.GetItemsAsync(Connection, new SourceLibrary("1", "Movies", ImportItemKind.Movie, null), Ct));
        clock.Advance(ImportCallLimits.Job);
        codes.Add(await CodeAsync(() => slowItems));
        var slowSessions = handle.Source.GetActiveSessionsAsync(Connection, Ct);
        clock.Advance(ImportCallLimits.Admin);
        codes.Add(await CodeAsync(() => slowSessions));
        var slowProfile = handle.AccountProfiles!.GetAsync(Connection, Owner, Ct);
        clock.Advance(ImportCallLimits.Page);
        codes.Add(await CodeAsync(() => slowProfile));

        await SetModeAsync(host, A, ImportCaseModes.LongKey);
        codes.Add(await CodeAsync(() => ListAsync(handle.Source.GetAccountsAsync(Connection, Ct))));
        codes.Add(Assert.Throws<SourceUnavailableException>(() => handle.SelfImport!.AccountKeyOn(identity, server)).Code);
        codes.Add(await CodeAsync(() => handle.AccountProfiles!.DownloadPictureAsync(new Uri("https://images.example.org/owner.png"), 4, Ct)));

        await SetModeAsync(host, A, ImportCaseModes.BadCode);
        codes.Add(await CodeAsync(() => handle.Source.TestAsync(Connection, Ct)));

        Assert.Equal(Enumerable.Repeat(ImportErrors.SourceFailed, 13), codes);
        var notice = Assert.Single(await WaitForNoticesAsync(host, AddonErrors.HandlerFailed));
        Assert.Equal(A, notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_enumeration_aborted_midway_throws_after_its_elements_and_copies_no_counters(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new ImportCaseSpec(["shop"]), ImportCaseModes.Abort);
        await using var host = await AddonFixtures.StartAsync(db);
        var handle = await HandleAsync(host.Host.Services, $"{A}:shop");
        var counters = new SourceReadCounters();
        var seen = new List<string>();

        var failure = await Assert.ThrowsAsync<SourceUnavailableException>(async () =>
        {
            await foreach (var state in handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"], Counters: counters), Ct))
                seen.Add(state.SourceItemKey);
        });

        Assert.Equal(ImportErrors.SourceFailed, failure.Code);
        Assert.Equal(["1:a"], seen);
        Assert.Equal((0L, 0L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
        Assert.Equal(A, Assert.Single(await WaitForNoticesAsync(host, AddonErrors.HandlerFailed)).Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_own_outage_keeps_its_code_with_the_addon_id_and_raises_no_notice(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new ImportCaseSpec(["shop"], Capable: ["shop"]), ImportCaseModes.Own);
        await using var host = await AddonFixtures.StartAsync(db);
        var handle = await HandleAsync(host.Host.Services, $"{A}:shop");

        var test = await Assert.ThrowsAsync<SourceUnavailableException>(() => handle.Source.TestAsync(Connection, Ct));
        var states = await CodeAsync(() => ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), Ct)));
        var pin = await CodeAsync(() => handle.SelfImport!.CreatePinAsync(Ct));

        Assert.Equal((A + ".offline", "The shop is offline."), (test.Code, test.Message));
        Assert.Equal((A + ".offline", A + ".offline"), (states, pin));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_full_fixture_source_passes_and_each_bad_member_or_its_down_switch_fails_as_decision_13_says(DatabaseKind kind)
    {
        await using var fixture = await ServiceFixtureHost.StartAsync(kind, postgres);
        var handle = await HandleAsync(fixture.Services, FullType);
        const string Token = "fullimport-token:owner";
        var playlist = new SourcePlaylist("pl-1", "Full favourites", ["1:pocket-guide"]);
        var identity = new SelfImportIdentity("owner", "Owner");
        var server = new SelfImportServer("fullimport-server", "Full server", true, null);
        var picture = new Uri("https://images.example.org/fullimport/owner.png");
        var written = await fixture.FullAsync(HttpMethod.Put, "import/states", new
        {
            accounts = new Dictionary<string, object>
            {
                ["owner"] = new object[]
                {
                    new { sourceItemKey = "1:pocket-guide", watched = true, playCount = 1, positionTicks = 0, plays = new[] { new { sourceKey = "p-1", playedAt = "2024-01-01T00:00:00Z" } } },
                    new { sourceItemKey = "1:gone", watched = true, playCount = 2, positionTicks = 0, plays = new[] { new { sourceKey = "p-2", playedAt = "2024-01-02T00:00:00Z" }, new { sourceKey = "p-3", playedAt = "2024-01-03T00:00:00Z" } } },
                },
            },
        });
        Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);
        var counters = new SourceReadCounters();

        var info = await handle.Source.TestAsync(Connection, Ct);
        var states = await ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1", "2"], Counters: counters), Ct));

        Assert.Equal(("fullimport-server", "1,2"), (info.SourceInstanceKey, string.Join(",", info.Libraries.Select(l => l.Key))));
        Assert.Equal(["1:pocket-guide"], states.Select(s => s.SourceItemKey));
        Assert.Equal(2L, counters.PlaysWithoutSourceItem);
        Assert.Empty(await fixture.NoticesAsync(AddonErrors.HandlerFailed));

        string[] members =
        [
            "test", "accounts", "items", "states", "sessions", "watchlist", "profile", "picture", "pin-create", "pin-check", "identity",
            "servers", "own-watchlist", "account-key", "playlists", "playlist-key",
        ];
        await fixture.StateAsync(new { modes = members.ToDictionary(m => "fullimport." + m, _ => "badKey") });
        var library = new SourceLibrary("1", "Full movies", ImportItemKind.Movie, null);
        var codes = new List<string>
        {
            await CodeAsync(() => handle.Source.TestAsync(Connection, Ct)),
            await CodeAsync(() => ListAsync(handle.Source.GetAccountsAsync(Connection, Ct))),
            await CodeAsync(() => ListAsync(handle.Source.GetItemsAsync(Connection, library, Ct))),
            await CodeAsync(() => ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), Ct))),
            await CodeAsync(() => handle.Source.GetActiveSessionsAsync(Connection, Ct)),
            await CodeAsync(() => handle.Watchlists!.ReadAsync(Connection, Owner, Ct)),
            await CodeAsync(() => handle.AccountProfiles!.GetAsync(Connection, Owner, Ct)),
            await CodeAsync(() => handle.AccountProfiles!.DownloadPictureAsync(picture, 64, Ct)),
            await CodeAsync(() => handle.SelfImport!.CreatePinAsync(Ct)),
            await CodeAsync(() => handle.SelfImport!.CheckPinAsync("pin-1", Ct)),
            await CodeAsync(() => handle.SelfImport!.GetIdentityAsync(Token, Ct)),
            await CodeAsync(() => handle.SelfImport!.GetServersAsync(Token, Ct)),
            await CodeAsync(() => handle.SelfImport!.ReadOwnWatchlistAsync(Token, Ct)),
            Assert.Throws<SourceUnavailableException>(() => handle.SelfImport!.AccountKeyOn(identity, server)).Code,
            await CodeAsync(() => handle.SelfImport!.GetPlaylistsAsync(Connection, Ct)),
            Assert.Throws<SourceUnavailableException>(() => handle.SelfImport!.PlaylistImportKey("fullimport-server", playlist)).Code,
        };
        Assert.Equal(Enumerable.Repeat(ImportErrors.SourceFailed, members.Length), codes);

        await fixture.StateAsync(new { modes = new Dictionary<string, string> { ["fullimport.items"] = "slow", ["fullimport.pin-check"] = "throw" } });
        var slow = await CodeAsync(() => fixture.AdvanceUntilAsync(ListAsync(handle.Source.GetItemsAsync(Connection, library, Ct)), TimeSpan.FromSeconds(30)));
        var thrown = await CodeAsync(() => handle.SelfImport!.CheckPinAsync("pin-1", Ct));
        Assert.Equal((ImportErrors.SourceFailed, ImportErrors.SourceFailed), (slow, thrown));
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await fixture.WaitForNoticesAsync(AddonErrors.HandlerFailed)).Scope);

        await fixture.StateAsync(new { modes = new Dictionary<string, string>() });
        await fixture.SwitchAsync("fullimport-down");
        var down = new List<string>
        {
            await CodeAsync(() => handle.Source.TestAsync(Connection, Ct)),
            await CodeAsync(() => ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), Ct))),
            await CodeAsync(() => handle.SelfImport!.CreatePinAsync(Ct)),
        };
        Assert.Equal(Enumerable.Repeat(ServiceFixtureHost.FullId + ".source_down", 3), down);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_member_answers_below_its_time_limit_and_is_a_failed_source_at_it(DatabaseKind kind)
    {
        await using var fixture = await ServiceFixtureHost.StartAsync(kind, postgres);
        var handle = await HandleAsync(fixture.Services, FullType);
        await PutTwoStatesAsync(fixture);
        const string Token = "fullimport-token:owner";
        var source = handle.Source;
        var selfImport = handle.SelfImport!;
        var picture = new Uri("https://images.example.org/fullimport/owner.png");
        (string Member, int Seconds, string Answer, Func<CancellationToken, Task<string>> Call)[] members =
        [
            ("fullimport.items", 900, "3", async ct => Count(await ListAsync(source.GetItemsAsync(Connection, Movies, ct)))),
            ("fullimport.states", 900, "2", async ct => Count(await ListAsync(source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), ct)))),
            ("fullimport.watchlist", 900, "Harbour Tales", async ct => Assert.Single((await handle.Watchlists!.ReadAsync(Connection, Owner, ct)).Entries).Title),
            ("fullimport.own-watchlist", 900, "Harbour Tales", async ct => Assert.Single((await selfImport.ReadOwnWatchlistAsync(Token, ct)).Entries).Title),
            ("fullimport.playlists", 900, "Full favourites", async ct => Assert.Single(await selfImport.GetPlaylistsAsync(Connection, ct)).Title),
            ("fullimport.accounts", 120, "2", async ct => Count(await ListAsync(source.GetAccountsAsync(Connection, ct)))),
            ("fullimport.test", 120, "fullimport-server", async ct => (await source.TestAsync(Connection, ct)).SourceInstanceKey),
            ("fullimport.sessions", 120, "0", async ct => Count((await source.GetActiveSessionsAsync(Connection, ct))!)),
            ("fullimport.pin-create", 15, "https://example.org/fullimport/link", async ct => (await selfImport.CreatePinAsync(ct)).AuthUrl.AbsoluteUri),
            ("fullimport.pin-check", 15, "expired", async ct => (await selfImport.CheckPinAsync("unknown", ct)).Expired ? "expired" : "open"),
            ("fullimport.identity", 15, "Owner", async ct => (await selfImport.GetIdentityAsync(Token, ct)).Name),
            ("fullimport.servers", 15, "Full server", async ct => Assert.Single(await selfImport.GetServersAsync(Token, ct)).Name),
            ("fullimport.profile", 15, "Owner", async ct => (await handle.AccountProfiles!.GetAsync(Connection, Owner, ct))!.Name),
            ("fullimport.picture", 10, "True", async ct => (await handle.AccountProfiles!.DownloadPictureAsync(picture, 1_000_000, ct) is { Length: > 0 }).ToString()),
        ];

        foreach (var (member, seconds, answer, call) in members)
        {
            var limit = await fixture.LimitAsync(member, seconds, async ct =>
            {
                try
                {
                    return await call(ct);
                }
                catch (SourceUnavailableException e)
                {
                    return e.Code;
                }
            });
            Assert.Equal((member, answer, ImportErrors.SourceFailed, true), (member, limit.Late, limit.AtLimit, limit.Cancelled));
        }
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await fixture.WaitForNoticesAsync(AddonErrors.HandlerFailed)).Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_step_limit_of_a_list_starts_anew_with_each_element(DatabaseKind kind)
    {
        await using var fixture = await ServiceFixtureHost.StartAsync(kind, postgres);
        var handle = await HandleAsync(fixture.Services, FullType);
        await PutTwoStatesAsync(fixture);

        Assert.Equal(["owner", "guest"], await PacedAsync(fixture, "fullimport.accounts", 120, handle.Source.GetAccountsAsync(Connection, Ct), a => a.Name.ToLowerInvariant()));
        Assert.Equal(["Pocket Guide", "Quiet Harbour", "Lost Reel"],
            await PacedAsync(fixture, "fullimport.items", 900, handle.Source.GetItemsAsync(Connection, Movies, Ct), i => i.Title!));
        Assert.Equal(["1:pocket-guide", "1:quiet-harbour"],
            await PacedAsync(fixture, "fullimport.states", 900, handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), Ct), s => s.SourceItemKey));
        Assert.Empty(await fixture.NoticesAsync(AddonErrors.HandlerFailed));

        await fixture.ModeAsync("fullimport.items", "each:899");
        await using var items = handle.Source.GetItemsAsync(Connection, Movies, Ct).GetAsyncEnumerator(Ct);
        var first = items.MoveNextAsync().AsTask();
        fixture.Clock.Advance(TimeSpan.FromSeconds(899));
        Assert.True(await first.WaitAsync(ItemHost.Wait, Ct));
        await fixture.ModeAsync("fullimport.items", "each:901");
        var second = items.MoveNextAsync().AsTask();
        fixture.Clock.Advance(TimeSpan.FromSeconds(900) - TimeSpan.FromMilliseconds(1));
        Assert.False(second.IsCompleted);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(ImportErrors.SourceFailed, await CodeAsync(() => second.WaitAsync(ItemHost.Wait, Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_outage_with_a_reason_gets_the_code_of_the_host_and_an_undefined_reason_counts_as_a_refused_value(DatabaseKind kind)
    {
        await using var fixture = await ServiceFixtureHost.StartAsync(kind, postgres);
        var handle = await HandleAsync(fixture.Services, FullType);
        (string Switch, string Code)[] reasons =
        [
            ("fullimport-unreachable", "import.source_unreachable"),
            ("fullimport-unauthorized", "import.source_unauthorized"),
            ("fullimport-bad-response", "import.source_bad_response"),
            ("fullimport-rate-limited", "import.source_rate_limited"),
        ];

        foreach (var (name, code) in reasons)
        {
            await fixture.SwitchAsync(name);
            var test = await Assert.ThrowsAsync<SourceUnavailableException>(() => handle.Source.TestAsync(Connection, Ct));
            var states = await CodeAsync(() => ListAsync(handle.Source.GetStatesAsync(Connection, Owner, new StateQuery(["1"]), Ct)));
            var pin = await CodeAsync(() => handle.SelfImport!.CreatePinAsync(Ct));
            await fixture.SwitchAsync(name, on: false);
            Assert.Equal((code, $"The switch {name} is on.", code, code), (test.Code, test.Message, states, pin));
        }
        Assert.Empty(await fixture.NoticesAsync(AddonErrors.HandlerFailed));

        await fixture.SwitchAsync("fullimport-undefined-reason");
        Assert.Equal(ImportErrors.SourceFailed, await CodeAsync(() => handle.Source.TestAsync(Connection, Ct)));
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await fixture.WaitForNoticesAsync(AddonErrors.HandlerFailed)).Scope);
    }

    [Fact]
    public void A_path_and_an_opaque_value_pass_up_to_the_length_of_the_contract()
    {
        static ImportItem Item(int length) => new("1:a", "1", ImportItemKinds.Movie, new Dictionary<string, string>(), null, new string('p', length), "A", null, null, false);

        Assert.Null(ImportValueChecks.Item(Item(1024)));
        Assert.Equal("the path of item '1:a' is longer than 1024 characters.", ImportValueChecks.Item(Item(1025)));
        Assert.Null(ImportValueChecks.PinCheck(new ImportPinCheck(new string('t', 4096), false)));
        Assert.Equal("the token is empty, longer than 4096 characters or holds a control character.",
            ImportValueChecks.PinCheck(new ImportPinCheck(new string('t', 4097), false)));
    }

    private static readonly SourceLibrary Movies = new("1", "Full movies", ImportItemKind.Movie, null);

    private static string Count<T>(IReadOnlyCollection<T> values) => values.Count.ToString(CultureInfo.InvariantCulture);

    private static async Task PutTwoStatesAsync(ServiceFixtureHost fixture)
    {
        using var written = await fixture.FullAsync(HttpMethod.Put, "import/states", new
        {
            accounts = new Dictionary<string, object>
            {
                ["owner"] = new[] { "1:pocket-guide", "1:quiet-harbour" }
                    .Select(k => new { sourceItemKey = k, watched = true, playCount = 1, positionTicks = 0, plays = Array.Empty<object>() }).ToArray(),
            },
        });
        Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);
    }

    /// <summary>Reads a list whose every step, the last one to the end included, takes one second less than its limit.</summary>
    private static async Task<List<string>> PacedAsync<T>(ServiceFixtureHost fixture, string member, int limitSeconds, IAsyncEnumerable<T> list, Func<T, string> name)
    {
        await fixture.ModeAsync(member, $"each:{limitSeconds - 1}");
        var seen = new List<string>();
        await using var elements = list.GetAsyncEnumerator(Ct);
        while (true)
        {
            var move = elements.MoveNextAsync().AsTask();
            Assert.False(move.IsCompleted, $"{member} did not wait.");
            fixture.Clock.Advance(TimeSpan.FromSeconds(limitSeconds - 1));
            if (!await move.WaitAsync(ItemHost.Wait, Ct))
                return seen;
            seen.Add(name(elements.Current));
        }
    }
}

/// <summary>
/// What <see cref="ImportCaseAddon"/> registers, read from <c>imports.json</c> in its addon folder: up to two import
/// sources in this order; the ones in <see cref="Capable"/> also get every optional capability. The behaviour comes from
/// <c>mode.txt</c> in the same folder (<see cref="ImportCaseModes"/>), read for every instance.
/// </summary>
public sealed record ImportCaseSpec(IReadOnlyList<string> Sources, IReadOnlyList<string>? Capable = null)
{
    public const string FileName = "imports.json";

    public const string ModeFile = "mode.txt";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// <see cref="Ok"/> valid answers; <see cref="Throws"/> every member throws; <see cref="Slow"/> never answers;
/// <see cref="LongKey"/> a 201-character account key and a picture larger than asked; <see cref="Abort"/> the states
/// throw after one state with counters filled; <see cref="Own"/> an outage with code <c>offline</c>; <see cref="BadCode"/>
/// an outage with a code off the pattern.
/// </summary>
public static class ImportCaseModes
{
    public const string Ok = "ok";
    public const string Throws = "throws";
    public const string Slow = "slow";
    public const string LongKey = "longkey";
    public const string Abort = "abort";
    public const string Own = "own";
    public const string BadCode = "badcode";
}

public sealed record ImportCaseFolder(string Path)
{
    public string Mode => File.Exists(System.IO.Path.Combine(Path, ImportCaseSpec.ModeFile))
        ? File.ReadAllText(System.IO.Path.Combine(Path, ImportCaseSpec.ModeFile)).Trim()
        : ImportCaseModes.Ok;
}

public sealed class ImportCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<ImportCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, ImportCaseSpec.FileName)), ImportCaseSpec.Json)!;
        builder.Services.AddSingleton(new ImportCaseFolder(builder.Context.Folder));
        for (var i = 0; i < spec.Sources.Count && i < 2; i++)
        {
            var name = spec.Sources[i];
            var capable = spec.Capable?.Contains(name) == true;
            if (i == 0)
                Register<ImportCaseSource<First>>(builder, name, capable);
            else
                Register<ImportCaseSource<Second>>(builder, name, capable);
        }
    }

    private static void Register<T>(IAddonBuilder builder, string name, bool capable)
        where T : class, IImportSource, IImportWatchlists, IImportAccountProfiles, IImportSelfImport
    {
        builder.AddImportSource<T>(name);
        if (!capable)
            return;
        builder.AddImportWatchlists<T>(name);
        builder.AddImportAccountProfiles<T>(name);
        builder.AddImportSelfImport<T>(name);
    }
}

public sealed class ImportCaseSource<TSlot>(ImportCaseFolder folder) : IImportSource, IImportWatchlists, IImportAccountProfiles, IImportSelfImport
{
    private readonly string _mode = folder.Mode;

    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        Answer(new ImportSourceInfo("case-server", "2.0", ImportRules.Windows, [new ImportLibrary("1", "Movies", ImportItemKinds.Movie, null)]));

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Enter();
        yield return new ImportAccount(_mode == ImportCaseModes.LongKey ? new string('k', ImportRules.MaxAccountKeyLength + 1) : "owner", "Owner", null,
            ImportAccountAccess.Full);
        yield return new ImportAccount("guest", "Guest", null, ImportAccountAccess.HistoryOnly);
    }

    public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Enter();
        yield return new ImportItem("1:a", library.Key, ImportItemKinds.Movie, new Dictionary<string, string> { ["tmdb"] = "603" }, null,
            "C:\\Movies\\A.mkv", "A", 1999, null, true);
    }

    public async IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Enter();
        query.Counters?.AddPlaysWithoutSourceItem(3);
        query.Counters?.AddSkippedEntries();
        yield return new ImportState("1:a", true, null, 2, null, 0, 80, [new ImportPlay("p-1", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero))]);
        if (_mode == ImportCaseModes.Abort)
            throw new InvalidOperationException("states broke midway.");
    }

    public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<ImportActivity>?>([new ImportActivity("owner", "1:a", 10)]);

    public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        Answer(new ImportWatchlistRead([new ImportWatchlistEntry(ImportWatchlistKinds.Series, "Harbour", 1999, [new ImportExternalId("tmdb", "42")], null)], false));

    public Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        Answer<ImportAccountProfile?>(new ImportAccountProfile("Owner Person", new Uri("https://images.example.org/owner.png")));

    public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
        Answer<byte[]?>(_mode == ImportCaseModes.LongKey ? new byte[maxBytes + 1] : [1, 2, 3, 4]);

    public Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken) =>
        Answer(new ImportPin("pin-1", "CODE", new Uri("https://example.org/link"), new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)));

    public Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) => Answer(new ImportPinCheck("token", false));

    public Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken) => Answer(new ImportIdentity("owner", "Owner"));

    public Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<ImportServer>>([new ImportServer("case-server", "Case", true, "server-token")]);

    public Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) => Answer(ImportWatchlistRead.Hidden);

    public string AccountKeyOn(ImportIdentity identity, ImportServer server) => _mode switch
    {
        ImportCaseModes.Throws => throw new InvalidOperationException("AccountKeyOn broke."),
        ImportCaseModes.LongKey => new string('k', ImportRules.MaxAccountKeyLength + 1),
        _ => identity.AccountId,
    };

    public Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<ImportPlaylist>>([new ImportPlaylist("pl-1", "Favourites", ["1:a"])]);

    public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist) => machineIdentifier + ":" + playlist.Key;

    private Task<T> Answer<T>(T value) => _mode switch
    {
        ImportCaseModes.Throws => throw new InvalidOperationException("the case source broke."),
        ImportCaseModes.Slow => new TaskCompletionSource<T>().Task,
        ImportCaseModes.Own => throw new ImportSourceUnavailableException("offline", "The shop is offline."),
        ImportCaseModes.BadCode => throw new ImportSourceUnavailableException("Bad Code", "refused"),
        _ => Task.FromResult(value),
    };

    private Task Enter() => Answer(true);
}

/// <summary>A built-in import source of the tests (type <c>fake</c> with watchlists): the test throws, the answers break every rule.</summary>
public sealed class FakeBuiltInImportSource(string addonId = "snugshelf.fake", string type = "fake") : IBuiltInImportSource, IImportSource, IImportWatchlists
{
    public string AddonId => addonId;

    public string Type => type;

    public IImportSource Source => this;

    public IImportWatchlists? Watchlists => this;

    public IImportAccountProfiles? AccountProfiles => null;

    public IImportSelfImport? SelfImport => null;

    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("built-in test broke.");

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return new ImportAccount(new string('k', ImportRules.MaxAccountKeyLength + 1), "Long", null, ImportAccountAccess.Full);
    }

    public IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
        Task.FromResult(new ImportWatchlistRead([new ImportWatchlistEntry(ImportWatchlistKinds.Movie, "Bad\u0007Title", null, [], null)], false));
}
