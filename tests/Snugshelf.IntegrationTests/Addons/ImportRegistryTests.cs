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
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests;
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
    private const string FullType = "org.example.full:fullimport";

    private static readonly SourceConnection Connection = new(new Uri("http://source.example.org"), "token");
    private static readonly SourceAccount Owner = new("owner", "Owner", null, SourceAccountAccess.Full);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InstallAsync(TestDatabase db, string addonId, ImportCaseSpec spec, string mode = ImportCaseModes.Ok)
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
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
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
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
        await using var host = await AddonFixtures.StartAsync(db, s => OnlyBuiltIn(s, new FakeBuiltInImportSource()));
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
        clock.Advance(GuardedImportSource.TestTimeout);
        codes.Add(await CodeAsync(() => slowTest));
        var slowItems = ListAsync(handle.Source.GetItemsAsync(Connection, new SourceLibrary("1", "Movies", ImportItemKind.Movie, null), Ct));
        clock.Advance(GuardedImportSource.StepTimeout);
        codes.Add(await CodeAsync(() => slowItems));
        var slowSessions = handle.Source.GetActiveSessionsAsync(Connection, Ct);
        clock.Advance(GuardedImportSource.SessionsTimeout);
        codes.Add(await CodeAsync(() => slowSessions));
        var slowProfile = handle.AccountProfiles!.GetAsync(Connection, Owner, Ct);
        clock.Advance(GuardedImportAccountProfiles.ProfileTimeout);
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
        var slow = await CodeAsync(() => fixture.AdvanceUntilAsync(ListAsync(handle.Source.GetItemsAsync(Connection, library, Ct))));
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
public sealed class FakeBuiltInImportSource : IBuiltInImportSource, IImportSource, IImportWatchlists
{
    public string AddonId => "snugshelf.fake";

    public string Type => "fake";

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
