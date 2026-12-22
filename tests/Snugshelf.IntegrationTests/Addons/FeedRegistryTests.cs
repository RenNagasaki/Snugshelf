using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Integrations.Feeds.Registries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The feed source registry after start step 8a (contract 1.6.0, decisions 12 and 13): registry order, the availability
/// snapshot and the guarded calls of addon feed sources. Addons are <see cref="FeedCaseAddon"/> under two ids (serving the
/// test built-in <c>radio</c>) and the Full fixture (<c>fullfeed</c> with its member modes). Both providers.
/// </summary>
public sealed class FeedRegistryTests(PostgresFixture postgres)
{
    private const string A = "org.example.feed-a";
    private const string B = "org.example.feed-b";

    private static readonly Guid User = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InstallAsync(TestDatabase db, string addonId, string name, string mode = FeedCaseModes.Ok)
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(FeedRegistryTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), new JsonObject { ["feedSources." + name] = name }.ToJsonString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, FeedCaseAddon.NameFile), name, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, FeedCaseAddon.ModeFile), mode, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.6 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(FeedCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Feed case" },
            ["contributes"] = new JsonObject
            {
                ["feedSources"] = new JsonArray(name),
                ["engines"] = new JsonArray(Engines.AudioPlayer),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private static async Task SetModeAsync(ItemHost host, string addonId, string mode) =>
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(host.Db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0")),
            FeedCaseAddon.ModeFile), mode, Ct);

    private static void Radio(IServiceCollection services) => services.AddSingleton<IBuiltInLibraryTypes>(new RadioBuiltIns());

    private static IFeedSource SourceOf(IServiceProvider services, string addonId) =>
        services.GetRequiredService<IFeedSources>().For(addonId) ?? throw new InvalidOperationException($"{addonId} has no feed source.");

    private static async Task<string> FailedAsync(Func<Task> call) => (await Assert.ThrowsAsync<FeedSourceFailedException>(call)).AddonId;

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

    private static FeedResolveQuery Input(string input) => new(input, User, "en");

    [Fact]
    public void The_instances_are_read_only_after_the_freeze()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();
        var guard = new AddonFailureGuard(empty, TimeProvider.System, NullLogger<AddonFailureGuard>.Instance);
        var registry = new FeedSourceRegistry();
        var sources = new ContractFeedSources(new AddonRegistry(), registry, new AddonServiceCalls(guard, TimeProvider.System));

        Assert.Equal("The feed sources are read before start step 8a froze them.",
            Assert.Throws<InvalidOperationException>(() => sources.For(A)).Message);
        Assert.False(registry.IsFrozen);

        sources.Freeze();

        Assert.True(registry.IsFrozen);
        Assert.Empty(registry.All);
        Assert.Null(sources.For(A));
        Assert.Equal("The feed source registry is frozen already.", Assert.Throws<InvalidOperationException>(sources.Freeze).Message);
    }

    [Fact]
    public void The_feed_rules_widths_equal_the_entity_columns()
    {
        Assert.Equal(
            Enumerable.Repeat(FeedRules.MaxExternalIdLength, 3),
            [FeedSource.MaxExternalIdLength, FeedEntry.MaxExternalIdLength, FeedEntryState.MaxExternalIdLength]);
        Assert.Equal(Enumerable.Repeat(FeedRules.MaxTitleLength, 2), [FeedSource.MaxTitleLength, FeedEntry.MaxTitleLength]);
        Assert.Equal(Enumerable.Repeat(FeedRules.MaxThumbnailUrlLength, 2), [FeedSource.MaxThumbnailUrlLength, FeedEntry.MaxThumbnailUrlLength]);
        Assert.Equal(FeedRules.MaxFetchStateLength, FeedSource.MaxFetchStateLength);
        Assert.Equal(
            Enumerable.Repeat(AddonManifestParser.MaxIdLength, 2),
            [FeedSource.MaxAddonIdLength, FeedEntryState.MaxSourceKindLength]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Addons_come_by_id_and_a_disabled_addon_is_absent_from_the_snapshot(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, B, "pods");
        await InstallAsync(db, A, "casts");
        await using var host = await AddonFixtures.StartAsync(db, Radio);
        var services = host.Host.Services;
        var registry = services.GetRequiredService<IFeedSourceRegistry>();
        var snapshots = services.GetRequiredService<IFeedSourceSnapshots>();

        Assert.Equal([(A, "casts", "radio"), (B, "pods", "radio")], registry.All.Select(i => (i.AddonId, i.Name, string.Join(",", i.LibraryTypes))));
        Assert.Equal(["radio"], SourceOf(services, A).LibraryTypes);
        var first = await snapshots.TakeAsync(Ct);
        Assert.Equal([A, B], registry.ForLibraryType("radio", first).Select(i => i.AddonId));
        Assert.Empty(registry.ForLibraryType("casts", first));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{A}/enabled", new { enabled = false })).StatusCode);
        var disabled = await snapshots.TakeAsync(Ct);

        Assert.Equal([B], registry.ForLibraryType("radio", disabled).Select(i => i.AddonId));
        Assert.Equal([B], registry.Available(disabled).Select(i => i.AddonId));
        Assert.Null(registry.AvailableFor(disabled, A));
        Assert.Equal("casts", registry.Find(A)!.Name);
        Assert.Empty(registry.Available(FeedSourceSnapshot.None));
        Assert.Null(services.GetRequiredService<IFeedSources>().For("org.example.none"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Valid_answers_pass_and_an_invalid_input_code_comes_back_with_the_addon_id(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, "casts");
        await using var host = await AddonFixtures.StartAsync(db, Radio);
        var source = SourceOf(host.Host.Services, A);

        var found = await source.ResolveAsync(Input("feed:7"), Ct);
        var notFound = await source.ResolveAsync(Input("other"), Ct);
        var invalid = await source.ResolveAsync(Input("bad"), Ct);
        var fetched = await source.FetchAsync(new FeedFetchContext("feed-7", null, null), Ct);
        var target = await source.GetPlayTargetAsync(new FeedPlayQuery("feed-7", "feed-7.e1", User), Ct);
        var gone = await source.GetPlayTargetAsync(new FeedPlayQuery("feed-7", "gone", User), Ct);

        Assert.Equal((FeedResolutionStatus.Found, "feed-7", "Feed 7", "https://images.example.org/7.png"),
            (found.Status, found.ExternalId, found.Title, found.ThumbnailUrl));
        Assert.Equal(FeedResolutionStatus.NotFound, notFound.Status);
        Assert.Equal((FeedResolutionStatus.Invalid, A + ".bad-input"), (invalid.Status, invalid.Code));
        Assert.Equal(["feed-7.e1", "feed-7.e2"], fetched.Entries.Select(e => e.ExternalId));
        Assert.Equal(("""{"state":1}""", true), (fetched.FetchState, fetched.Complete));
        Assert.Equal((Engines.AudioPlayer, """{"url":"https://media.example.org/feed-7.e1.mp3"}"""), (target!.Engine, target.ParametersJson));
        Assert.Null(gone);
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throwing_slow_and_invalid_answers_fail_with_one_notice_per_addon(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, "casts");
        await InstallAsync(db, B, "pods");
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            Radio(s);
            s.AddSingleton<TimeProvider>(clock);
        });
        var source = SourceOf(host.Host.Services, A);
        var context = new FeedFetchContext("feed-7", null, null);
        var play = new FeedPlayQuery("feed-7", "feed-7.e1", User);
        var failures = new List<string>();

        await SetModeAsync(host, A, FeedCaseModes.Throws);
        failures.Add(await FailedAsync(() => source.ResolveAsync(Input("feed:7"), Ct)));
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));
        failures.Add(await FailedAsync(() => source.GetPlayTargetAsync(play, Ct)));

        await SetModeAsync(host, A, FeedCaseModes.Slow);
        var slowResolve = source.ResolveAsync(Input("feed:7"), Ct);
        clock.Advance(GuardedFeedSource.ResolveTimeout);
        failures.Add(await FailedAsync(() => slowResolve));
        var slowFetch = source.FetchAsync(context, Ct);
        clock.Advance(GuardedFeedSource.FetchTimeout);
        failures.Add(await FailedAsync(() => slowFetch));
        var slowPlay = source.GetPlayTargetAsync(play, Ct);
        clock.Advance(GuardedFeedSource.PlayTimeout);
        failures.Add(await FailedAsync(() => slowPlay));

        await SetModeAsync(host, A, FeedCaseModes.LongId);
        failures.Add(await FailedAsync(() => source.ResolveAsync(Input("feed:7"), Ct)));
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));
        failures.Add(await FailedAsync(() => source.GetPlayTargetAsync(play, Ct)));

        await SetModeAsync(host, A, FeedCaseModes.Broken);
        failures.Add(await FailedAsync(() => source.ResolveAsync(Input("bad"), Ct)));
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));
        failures.Add(await FailedAsync(() => source.GetPlayTargetAsync(play, Ct)));

        await SetModeAsync(host, A, FeedCaseModes.TooMany);
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));

        await SetModeAsync(host, A, FeedCaseModes.Null);
        failures.Add(await FailedAsync(() => source.ResolveAsync(Input("feed:7"), Ct)));
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));

        Assert.Equal(Enumerable.Repeat(A, 15), failures);
        Assert.Equal("feed-7", (await SourceOf(host.Host.Services, B).ResolveAsync(Input("feed:7"), Ct)).ExternalId);
        var notice = Assert.Single(await WaitForNoticesAsync(host, AddonErrors.HandlerFailed));
        Assert.Equal(A, notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_full_fixture_feed_source_passes_and_each_bad_member_fails_as_decision_13_says(DatabaseKind kind)
    {
        await using var fixture = await ServiceFixtureHost.StartAsync(kind, postgres);
        var registry = fixture.Services.GetRequiredService<IFeedSourceRegistry>();
        var source = SourceOf(fixture.Services, ServiceFixtureHost.FullId);
        var published = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var written = await fixture.FullAsync(HttpMethod.Put, "feeds/1", new
        {
            title = "Morning cast",
            entries = new[] { new { entryId = "ep-1", title = "Episode 1", publishedAt = published } },
        });
        Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);
        var context = new FeedFetchContext("feed-1", null, null);
        var play = new FeedPlayQuery("feed-1", "feed-1.ep-1", User);

        var found = await source.ResolveAsync(Input("feed:1"), Ct);
        var fetched = await source.FetchAsync(context, Ct);
        var target = await source.GetPlayTargetAsync(play, Ct);

        Assert.Equal((ServiceFixtureHost.FullId, "fullfeed", "casts"),
            (registry.Find(ServiceFixtureHost.FullId)!.AddonId, registry.Find(ServiceFixtureHost.FullId)!.Name, string.Join(",", source.LibraryTypes)));
        Assert.Equal(("feed-1", "Morning cast", "https://images.example.org/feeds/1.png"), (found.ExternalId, found.Title, found.ThumbnailUrl));
        Assert.Equal(("Morning cast", """{"fetch":1}"""), (fetched.Title, fetched.FetchState));
        Assert.Equal(("feed-1.ep-1", "Episode 1", published), (Assert.Single(fetched.Entries).ExternalId, fetched.Entries[0].Title, fetched.Entries[0].PublishedAt));
        Assert.Equal((Engines.AudioPlayer, """{"url":"https://media.example.org/fullfeed/1/ep-1.mp3"}"""), (target!.Engine, target.ParametersJson));
        Assert.Empty(await fixture.NoticesAsync(AddonErrors.HandlerFailed));

        await fixture.StateAsync(new { modes = new Dictionary<string, string> { ["fullfeed.resolve"] = "invalid" } });
        var invalid = await source.ResolveAsync(Input("feed:1"), Ct);
        Assert.Equal((FeedResolutionStatus.Invalid, ServiceFixtureHost.FullId + ".bad-input"), (invalid.Status, invalid.Code));
        Assert.Empty(await fixture.NoticesAsync(AddonErrors.HandlerFailed));

        await fixture.StateAsync(new { modes = new Dictionary<string, string> { ["fullfeed.resolve"] = "badKey", ["fullfeed.fetch"] = "badKey", ["fullfeed.play"] = "badKey" } });
        var failures = new List<string>
        {
            await FailedAsync(() => source.ResolveAsync(Input("feed:1"), Ct)),
            await FailedAsync(() => source.FetchAsync(context, Ct)),
            await FailedAsync(() => source.GetPlayTargetAsync(play, Ct)),
        };
        await fixture.StateAsync(new { modes = new Dictionary<string, string> { ["fullfeed.play"] = "badEngine", ["fullfeed.fetch"] = "throw", ["fullfeed.resolve"] = "slow" } });
        failures.Add(await FailedAsync(() => source.GetPlayTargetAsync(play, Ct)));
        failures.Add(await FailedAsync(() => source.FetchAsync(context, Ct)));
        failures.Add(await FailedAsync(() => fixture.AdvanceUntilAsync(source.ResolveAsync(Input("feed:1"), Ct))));

        Assert.Equal(Enumerable.Repeat(ServiceFixtureHost.FullId, 6), failures);
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await fixture.WaitForNoticesAsync(AddonErrors.HandlerFailed)).Scope);
    }
}

/// <summary>
/// <see cref="Ok"/> valid answers: <c>feed:&lt;n&gt;</c> resolves to <c>feed-&lt;n&gt;</c>, <c>bad</c> is invalid with code
/// <c>bad-input</c>, anything else is not found; a fetch returns two entries, a play target the declared engine (entry
/// <c>gone</c>: none). <see cref="Throws"/> every member throws; <see cref="Slow"/> never answers; <see cref="LongId"/> a
/// 201-character external id and play parameters that are no JSON object; <see cref="Broken"/> a code off the pattern, an
/// entry returned twice and an undeclared engine; <see cref="TooMany"/> 501 entries; <see cref="Null"/> no resolution and
/// no fetch result.
/// </summary>
public static class FeedCaseModes
{
    public const string Ok = "ok";
    public const string Throws = "throws";
    public const string Slow = "slow";
    public const string LongId = "longid";
    public const string Broken = "broken";
    public const string TooMany = "toomany";
    public const string Null = "null";
}

/// <summary>A throwaway addon with one feed source for the test built-in <c>radio</c>, its name in <c>name.txt</c>, its behaviour in <c>mode.txt</c>.</summary>
public sealed class FeedCaseAddon : IAddon
{
    public const string NameFile = "name.txt";

    public const string ModeFile = "mode.txt";

    public void Configure(IAddonBuilder builder)
    {
        builder.Services.AddSingleton(new FeedCaseFolder(builder.Context.Folder));
        builder.AddFeedSource<FeedCaseSource>(File.ReadAllText(Path.Combine(builder.Context.Folder, NameFile)).Trim());
    }
}

public sealed record FeedCaseFolder(string Path)
{
    public string Mode => File.ReadAllText(System.IO.Path.Combine(Path, FeedCaseAddon.ModeFile)).Trim();
}

public sealed class FeedCaseSource(FeedCaseFolder folder) : IFeedSource
{
    private readonly string _mode = folder.Mode;

    public IReadOnlyList<string> LibraryTypes { get; } = ["radio"];

    public Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken) => Answer(_mode switch
    {
        FeedCaseModes.LongId => FeedResolution.Found(new string('f', FeedRules.MaxExternalIdLength + 1), "Long"),
        FeedCaseModes.Broken => FeedResolution.Invalid("Bad Code"),
        FeedCaseModes.Null => null!,
        _ when query.Input == "bad" => FeedResolution.Invalid("bad-input"),
        _ when query.Input.StartsWith("feed:", StringComparison.Ordinal) =>
            FeedResolution.Found("feed-" + query.Input[5..], "Feed " + query.Input[5..], $"https://images.example.org/{query.Input[5..]}.png"),
        _ => FeedResolution.NotFound(),
    });

    public Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken)
    {
        var at = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        List<FeedEntryData> entries = _mode switch
        {
            FeedCaseModes.LongId => [new FeedEntryData(new string('e', FeedRules.MaxExternalIdLength + 1), "Long", at, null)],
            FeedCaseModes.Broken => [new FeedEntryData(context.ExternalId + ".e1", "One", at, null), new FeedEntryData(context.ExternalId + ".e1", "Again", at, null)],
            FeedCaseModes.TooMany => [.. Enumerable.Range(0, FeedRules.MaxEntriesPerFetch + 1).Select(i => new FeedEntryData($"{context.ExternalId}.e{i}", "Entry", at, null))],
            _ => [new FeedEntryData(context.ExternalId + ".e1", "One", at, null), new FeedEntryData(context.ExternalId + ".e2", "Two", at, null)],
        };
        return Answer(_mode == FeedCaseModes.Null ? null! : new FeedFetchResult(null, null, entries, """{"state":1}""", true));
    }

    public Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken) => Answer(query.EntryExternalId == "gone"
        ? null
        : _mode switch
        {
            FeedCaseModes.LongId => new FeedPlayTarget(Engines.AudioPlayer, "[]"),
            FeedCaseModes.Broken => new FeedPlayTarget(Engines.VideoPlayer, "{}"),
            _ => new FeedPlayTarget(Engines.AudioPlayer, $$"""{"url":"https://media.example.org/{{query.EntryExternalId}}.mp3"}"""),
        });

    private Task<T> Answer<T>(T value) => _mode switch
    {
        FeedCaseModes.Throws => throw new InvalidOperationException("the case feed source broke."),
        FeedCaseModes.Slow => new TaskCompletionSource<T>().Task,
        _ => Task.FromResult(value),
    };
}
