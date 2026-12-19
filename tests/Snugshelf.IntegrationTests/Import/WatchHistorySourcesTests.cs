using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Auflösung „Quelle nach <c>SourceType</c>“ und die Fake-Quelle des Harness (Review M3.5 H-9): Die Quelle
/// <see cref="ImportHarness.SourceId"/> hat Typ <c>fake</c>, eine lesbare Verbindung und findet ihren Handler.
/// </summary>
public sealed class WatchHistorySourcesTests(PostgresFixture postgres)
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
        var sources = s.Host.Host.Services.GetRequiredService<WatchHistorySources>();

        foreach (var (id, instance) in new[] { (s.SourceId, s.Fake.InstanceKey), (second, "fake-second") })
        {
            var source = await db.ImportSources.FindAsync([id], Ct);
            Assert.NotNull(source);
            Assert.True(sources.TryGet(source.Type, out var handler));
            Assert.Same(s.Fake, handler);
            var connection = await connections.ResolveAsync(db, source, Ct);
            Assert.NotNull(connection);
            // Je Quelle eine eigene URL und Instanz (R-M6), damit die Instanz-Prüfung jedes Laufs stimmt.
            Assert.Equal(source.SourceInstanceKey, instance);
            Assert.Equal(instance, (await handler.TestAsync(connection, Ct)).SourceInstanceKey);
        }
        Assert.Equal(ImportHarness.FakeConnection, await connections.ResolveAsync(db, (await db.ImportSources.FindAsync([s.SourceId], Ct))!, Ct));
        Assert.False(sources.TryGet("plex-not-registered", out _));
        Assert.Contains("fake", sources.Types);
    }

    [Fact]
    public void Two_handlers_for_one_type_are_rejected()
    {
        var fake = new FakeWatchHistorySource();

        var error = Assert.Throws<InvalidOperationException>(() => new WatchHistorySources([fake, new FakeWatchHistorySource()]));

        Assert.Contains("'fake'", error.Message);
        Assert.Same(fake, new WatchHistorySources([fake]).TryGet("fake", out var found) ? found : null);
    }

    [Fact]
    public void The_test_source_counts_only_with_the_setting()
    {
        var test = new Snugshelf.Import.Testing.TestWatchHistorySource();
        var off = new Snugshelf.Core.Configuration.SnugshelfSettings();
        var on = new Snugshelf.Core.Configuration.SnugshelfSettings();
        on.Import.TestSource = true;

        Assert.False(new WatchHistorySources([test], off).TryGet("test", out _));
        Assert.False(new WatchHistorySources([test]).TryGet("test", out _));
        Assert.Same(test, new WatchHistorySources([test], on).TryGet("test", out var found) ? found : null);
    }

    [Fact]
    public async Task Counters_of_a_query_belong_to_that_query()
    {
        var fake = new FakeWatchHistorySource { PlaysWithoutSourceItem = 2 };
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
