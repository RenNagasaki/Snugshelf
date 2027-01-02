using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Testing;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Auflösung „Quelle nach Typ“ über <see cref="IImportSources"/> und die Fake-Quelle des Harness (Review M3.5 H-9): Die
/// Quelle <see cref="ImportHarness.SourceId"/> hat Typ <c>fake</c>, eine lesbare Verbindung und findet ihren Handler.
/// </summary>
public sealed class ImportSourcesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Harness_source_resolves_to_the_fake_handler_with_its_connection(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var second = await s.AddFakeSourceAsync("fake-second", libraryKey: "2");
        await using var db = await s.Host.ContextAsync();
        var connections = s.Host.Host.Services.GetRequiredService<ImportSourceConnections>();
        var sources = s.Host.Host.Services.GetRequiredService<IImportSources>();
        var snapshot = await s.Host.Host.Services.GetRequiredService<IImportSourceSnapshots>().TakeAsync(Ct);

        foreach (var (id, instance) in new[] { (s.SourceId, s.Fake.InstanceKey), (second, "fake-second") })
        {
            var source = await db.ImportSources.FindAsync([id], Ct);
            Assert.NotNull(source);
            Assert.True(sources.TryGet(source.Type, snapshot, out var handle));
            Assert.Equal((FakeWatchHistorySource.TestAddonId, FakeWatchHistorySource.Type, true), (handle.AddonId, handle.Type, handle.Info.BuiltIn));
            var connection = await connections.ResolveAsync(db, source, Ct);
            Assert.NotNull(connection);
            // Je Quelle eine eigene URL und Instanz (R-M6), damit die Instanz-Prüfung jedes Laufs stimmt.
            Assert.Equal(source.SourceInstanceKey, instance);
            Assert.Equal(instance, (await handle.Source.TestAsync(connection, Ct)).SourceInstanceKey);
            Assert.Equal(connection, s.Fake.Connections[^1]);
        }
        Assert.Equal(ImportHarness.FakeConnection, await connections.ResolveAsync(db, (await db.ImportSources.FindAsync([s.SourceId], Ct))!, Ct));
        Assert.False(sources.TryGet("plex-not-registered", snapshot, out _));
        Assert.False(sources.TryGet(TestImportSource.Type, snapshot, out _));
        Assert.Equal([FakeWatchHistorySource.Type, PlexSeams.Type], sources.Types(snapshot));
    }

    [Fact]
    public void Two_handlers_for_one_type_are_rejected()
    {
        var registry = new ImportSourceRegistry();
        var fake = new ImportSourceTypeInfo(FakeWatchHistorySource.TestAddonId, FakeWatchHistorySource.Type, true, []);

        var error = Assert.Throws<InvalidOperationException>(() => registry.Freeze([fake, fake]));

        Assert.Contains("'fake'", error.Message);
        Assert.False(registry.IsFrozen);
    }

    [Fact]
    public void The_test_source_counts_only_with_the_setting()
    {
        var off = new SnugshelfSettings();
        var on = new SnugshelfSettings();
        on.Import.TestSource = true;

        Assert.False(new TestImportSourceRegistration(off).Enabled);
        Assert.True(new TestImportSourceRegistration(on).Enabled);
        var test = new TestImportSourceRegistration(on);
        Assert.Equal((TestImportSourceRegistration.AddonId, TestImportSource.Type), (((IBuiltInImportSource)test).AddonId, test.Type));
        Assert.Equal((null, null, null), (test.Watchlists, test.AccountProfiles, test.SelfImport));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_host_lists_the_test_source_only_with_the_setting(DatabaseKind kind)
    {
        foreach (var (setting, builtIns) in new[] { ("false", Array.Empty<string>()), ("true", [TestImportSource.Type]) })
        {
            var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
            await using var host = await AddonFixtures.StartAsync(db, null, ("Import:TestSource", setting));
            var registry = host.Host.Services.GetRequiredService<IImportSourceRegistry>();

            Assert.Equal([.. builtIns.Select(t => (t, true)), (PlexSeams.Type, false)], registry.All.Select(i => (i.Type, i.BuiltIn)));
            if (setting == "true")
            {
                var test = registry.Find(TestImportSource.Type)!;
                Assert.Equal((TestImportSourceRegistration.AddonId, true, 0), (test.AddonId, test.BuiltIn, test.Capabilities.Count));
            }
        }
    }

    [Fact]
    public async Task Counters_of_a_query_belong_to_that_query()
    {
        var fake = new ContractImportSourceAdapter(FakeWatchHistorySource.Type, new FakeWatchHistorySource { PlaysWithoutSourceItem = 2 });
        var account = new SourceAccount("a", "A", null, SourceAccountAccess.Unavailable);
        var first = new SourceReadCounters();
        var second = new SourceReadCounters();

        await foreach (var _ in fake.GetStatesAsync(ImportHarness.FakeConnection, account, new StateQuery(["1"], Counters: first), Ct))
        {
        }
        await foreach (var _ in fake.GetStatesAsync(ImportHarness.FakeConnection, account, new StateQuery(["1"], Counters: second), Ct))
        {
        }
        second.AddPlaysWithoutSourceItem();

        Assert.Equal(2, first.PlaysWithoutSourceItem);
        Assert.Equal(3, second.PlaysWithoutSourceItem);
        Assert.Equal(0, first.SkippedEntries);
    }
}
