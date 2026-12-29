using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.FirstPartyData;
using Snugshelf.Server.Tests.Addons.Packages;
using AddonStoreScope = Snugshelf.Data.Addons.AddonStoreScope;

namespace Snugshelf.IntegrationTests.Addons.FirstPartyData;

/// <summary>
/// The data copy the loader runs from store schema version 0 (work package m8-youtube-addon scope 4), with a copy for the
/// fixture <c>snugshelf.fixture</c> and, for an addon with an own upgrade, <see cref="UpgradeCaseAddon"/> under the same id.
/// Both providers.
/// </summary>
public sealed class DataCopyLoaderTests(PostgresFixture postgres)
{
    private const string Id = FirstPartyHost.Id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<string>> RowsAsync(FirstPartyHost first)
    {
        await using var db = first.Db.CreateContexts().CreateDbContext();
        return [.. (await db.AddonData.AsNoTracking().Where(d => d.AddonId == Id).ToListAsync(Ct)).Select(d => $"{d.Key}={d.Value} v{d.Version}")
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>A package of <see cref="UpgradeCaseAddon"/> with store schema 2.</summary>
    private static byte[] UpgradePackage(FirstPartyHost first, string version, bool failUpgrade = false)
    {
        var folder = Path.Combine(first.Db.Root, "upgrade-source-" + version);
        Directory.CreateDirectory(folder);
        File.Copy(typeof(UpgradeCaseAddon).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        if (failUpgrade)
            File.WriteAllText(Path.Combine(folder, UpgradeCaseAddon.FailMarker), "fail");
        File.WriteAllText(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = Id,
            ["version"] = version,
            ["contract"] = ">=1.8 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(UpgradeCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Upgrade check" },
            ["contributes"] = new JsonObject(),
            ["storeSchemaVersion"] = 2,
        }.ToJsonString());
        return TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_copy_runs_at_the_first_load_and_never_again(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        var copy = new FixtureCopy();
        var bundle = first.Bundle(first.Package());

        await first.StartOnceAsync(bundle, copy.Register);
        var afterFirst = await first.StateAsync();
        var rows = await RowsAsync(first);
        await first.StartOnceAsync(bundle, copy.Register);

        Assert.Equal((AddonStatus.Loaded, 1), (afterFirst.Status, afterFirst.StoreSchemaVersion));
        Assert.Equal(["copied=\"run 1\" v0"], rows);
        Assert.Equal(rows, await RowsAsync(first));
        Assert.Equal(1, copy.Runs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_copy_that_throws_writes_nothing_fails_the_addon_and_runs_again_at_the_next_start(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        var copy = new FixtureCopy { Fails = true };
        var bundle = first.Bundle(first.Package());

        var ping = await first.StartOnceAsync(bundle, FirstPartyHost.PingAsync, copy.Register);
        var failed = await first.StateAsync();
        var rows = await RowsAsync(first);
        var notice = Assert.Single(await first.NoticesAsync(AddonErrors.LoadFailed));
        copy.Fails = false;
        await first.StartOnceAsync(bundle, copy.Register);

        Assert.Null(ping);
        Assert.Equal((AddonStatus.Failed, 0, $"The data copy to store schema version 1 failed: {FixtureCopy.Failure}"),
            (failed.Status, failed.StoreSchemaVersion, failed.Reason));
        Assert.Equal(Id, notice.Scope);
        Assert.Empty(rows);
        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Loaded, 1), (state.Status, state.StoreSchemaVersion));
        Assert.Equal(["copied=\"run 2\" v0"], await RowsAsync(first));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_later_store_schema_gets_the_copy_first_and_then_the_own_upgrade_from_the_layout_version(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        var copy = new FixtureCopy();

        await first.StartOnceAsync(first.Bundle(UpgradePackage(first, "1.0.0")), copy.Register);

        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Loaded, 2), (state.Status, state.StoreSchemaVersion));
        Assert.Equal(["copied=\"run 1\" v0", "upgraded=\"1 to 2 with run 1\" v0"], await RowsAsync(first));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task When_the_own_upgrade_fails_the_copy_stays_and_the_next_start_continues_from_it(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        var copy = new FixtureCopy();

        await first.StartOnceAsync(first.Bundle(UpgradePackage(first, "1.0.0", failUpgrade: true)), copy.Register);
        var failed = await first.StateAsync();
        var rows = await RowsAsync(first);
        await first.StartOnceAsync(first.Bundle(UpgradePackage(first, "1.1.0")), copy.Register);

        Assert.Equal((AddonStatus.Failed, 1, $"The store upgrade from version 1 to 2 failed: {UpgradeCaseAddon.FailMarker}"),
            (failed.Status, failed.StoreSchemaVersion, failed.Reason));
        Assert.Equal(["copied=\"run 1\" v0"], rows);
        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Loaded, "1.1.0", 2), (state.Status, state.InstalledVersion, state.StoreSchemaVersion));
        Assert.Equal(["copied=\"run 1\" v0", "upgraded=\"1 to 2 with run 1\" v0"], await RowsAsync(first));
        Assert.Equal(1, copy.Runs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_failing_after_its_copy_committed_becomes_the_installed_one_as_failed(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        await first.StartOnceAsync(first.Bundle(first.Package(storeSchemaVersion: 0)));
        var before = await first.StateAsync();
        var copy = new FixtureCopy();

        await first.StartOnceAsync(first.Bundle(UpgradePackage(first, "1.1.0", failUpgrade: true)), copy.Register);

        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Loaded, "1.0.0", 0), (before.Status, before.InstalledVersion, before.StoreSchemaVersion));
        Assert.Equal((AddonStatus.Failed, "1.1.0", (string?)null, 1), (state.Status, state.InstalledVersion, state.PendingVersion, state.StoreSchemaVersion));
        Assert.Equal(["copied=\"run 1\" v0"], await RowsAsync(first));
        Assert.Empty(await first.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_older_than_the_layout_is_refused_before_the_copy(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        using var database = first.Db;
        var copy = new FixtureCopy();

        await first.StartOnceAsync(first.Bundle(first.Package(storeSchemaVersion: 0)), copy.Register);

        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Failed, 0, "The server copies data with store schema version 1, this version of the addon supports up to 0."),
            (state.Status, state.StoreSchemaVersion, state.Reason));
        Assert.Equal(0, copy.Runs);
    }
}

/// <summary>Writes the row <c>copied</c> with the number of its run, then throws while <see cref="Fails"/> is set.</summary>
internal sealed class FixtureCopy : IFirstPartyDataCopy
{
    public const string Failure = "The test fails the copy.";

    public bool Fails { get; set; }

    public int Runs { get; private set; }

    public string AddonId => FirstPartyHost.Id;

    public int LayoutVersion => 1;

    public void Register(IServiceCollection services) => services.AddSingleton<IFirstPartyDataCopy>(this);

    public async Task CopyAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        Runs++;
        await new AddonStoreService(TimeProvider.System).SetAsync(db, AddonId, AddonStoreScope.Global, "copied", $"\"run {Runs}\"", null, long.MaxValue,
            cancellationToken);
        if (Fails)
            throw new InvalidOperationException(Failure);
    }
}

/// <summary>An addon with a store upgrade that throws while the file <see cref="FailMarker"/> lies in its folder.</summary>
public sealed class UpgradeCaseAddon : IAddon
{
    public const string FailMarker = "fail-upgrade";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.SetStoreUpgrade<UpgradeCase>();
    }
}

/// <summary>Writes the versions it got and the value the copy left into the row <c>upgraded</c>.</summary>
public sealed class UpgradeCase(AddonContext context) : IAddonStoreUpgrade
{
    public async Task UpgradeAsync(int from, int to, IAddonStore store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var copied = (await store.GetAsync(AddonStoreTarget.Global(), "copied", cancellationToken))?.Value.GetString();
        await store.SetAsync(AddonStoreTarget.Global(), "upgraded", JsonSerializer.SerializeToElement($"{from} to {to} with {copied}"),
            cancellationToken: cancellationToken);
        if (File.Exists(Path.Combine(context.Folder, UpgradeCaseAddon.FailMarker)))
            throw new InvalidOperationException(UpgradeCaseAddon.FailMarker);
    }
}
