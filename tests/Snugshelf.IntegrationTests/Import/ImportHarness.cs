using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Gemeinsames Gerüst der Import-Tests (M3.5 Welle 0/0b, Pläne ergänzen nur): Host mit Film-Bibliothek, eine Quelle vom
/// Typ <c>fake</c> mit geschützter Verbindung und Bibliotheks-Zuordnung <c>"1"</c> (Review H-9: Lauf-Tests laufen so nie
/// gegen den echten Plex-Handler), Bausteine für Quell-Items, Records und Import-Events, und
/// <see cref="FakeWatchHistorySource"/>, damit <c>m35-merge</c> und <c>m35-sources</c> ohne <c>m35-plex</c> testen.
/// </summary>
internal sealed class ImportHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private ImportHarness(ItemHost host, Guid libraryId, string folder, Guid sourceId, FakeWatchHistorySource fake)
    {
        Fake = fake;
        Host = host;
        LibraryId = libraryId;
        Folder = folder;
        SourceId = sourceId;
    }

    public ItemHost Host { get; }

    public Guid LibraryId { get; }

    public string Folder { get; }

    public Guid SourceId { get; }

    /// <summary>Die Fake-Quelle des Hosts (<c>SourceType</c> <c>fake</c>), Handler der Quelle <see cref="SourceId"/>.</summary>
    public FakeWatchHistorySource Fake { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Host mit <see cref="Fake"/> als <c>IWatchHistorySource</c> (zusätzlich zu registrierten Quellen) und
    /// <paramref name="services"/> der Pläne.
    /// </summary>
    public static async Task<ImportHarness> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var fake = new FakeWatchHistorySource();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton(fake);
            s.AddSingleton<IWatchHistorySource>(fake);
            services?.Invoke(s);
        });
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var sourceId = await AddFakeSourceAsync(host, library.Id, "1", fake.InstanceKey, fake.Platform, FakeConnection);
        return new ImportHarness(host, library.Id, folder, sourceId, fake);
    }

    /// <summary>Verbindung der Quelle <see cref="SourceId"/> (Token zum Prüfen der Weitergabe).</summary>
    public static readonly SourceConnection FakeConnection = new(new Uri("http://fake.invalid:32400/"), "fake-token");

    /// <summary>Verbindung einer weiteren Fake-Quelle: eigene URL je Instanz (Re-Review R-M6).</summary>
    public static SourceConnection FakeConnectionFor(string instanceKey) => new(new Uri($"http://fake-{instanceKey}.invalid:32400/"), "fake-token");

    /// <summary>
    /// Weitere Quelle vom Typ <c>fake</c> (aktiv, mit eigener Verbindung <see cref="FakeConnectionFor"/> über
    /// <see cref="ImportSourceConnections.Protect"/>) samt Zuordnung <paramref name="libraryKey"/> → <see cref="LibraryId"/>.
    /// <paramref name="instanceKey"/> muss über alle Quellen eindeutig sein (D46), die Fake-Quelle meldet ihn für diese URL.
    /// </summary>
    public Task<Guid> AddFakeSourceAsync(string instanceKey, string libraryKey = "1", SourcePlatform platform = SourcePlatform.Posix)
    {
        var connection = FakeConnectionFor(instanceKey);
        Fake.InstanceKeys[connection.Url] = instanceKey;
        return AddFakeSourceAsync(Host, LibraryId, libraryKey, instanceKey, platform, connection);
    }

    private static async Task<Guid> AddFakeSourceAsync(ItemHost host, Guid libraryId, string libraryKey, string instanceKey, SourcePlatform platform, SourceConnection connection)
    {
        var connections = host.Host.Services.GetRequiredService<ImportSourceConnections>();
        var source = new ImportSource
        {
            Type = FakeWatchHistorySource.Type,
            Name = "Fake " + instanceKey,
            SourceInstanceKey = instanceKey,
            Platform = platform,
            ConfigEncrypted = connections.Protect(connection),
            CreatedAt = T0,
        };
        await using var db = await host.ContextAsync();
        db.ImportSources.Add(source);
        db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = source.Id, SourceLibraryKey = libraryKey, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return source.Id;
    }

    /// <summary>Ordnet <paramref name="accountKey"/> der Quelle dem User zu (<c>null</c> = überspringen).</summary>
    public async Task MapAccountAsync(Guid sourceId, string accountKey, Guid? userId)
    {
        await using var db = await Host.ContextAsync();
        db.ImportAccountMaps.Add(new ImportAccountMap { ImportSourceId = sourceId, SourceAccountKey = accountKey, UserId = userId });
        await db.SaveChangesAsync(Ct);
    }

    public ImportSourceItem SourceItem(string key, Guid? itemId) => new()
    {
        ImportSourceId = SourceId,
        SourceItemKey = key,
        SourceLibraryKey = "1",
        Kind = ImportItemKind.Movie,
        ItemId = itemId,
        Status = itemId is null ? ImportMatchStatus.Unmatched : ImportMatchStatus.Matched,
        IdentityHash = "h-" + key,
    };

    /// <summary>Import-Event Nummer <paramref name="n"/> mit <c>SourceKey</c> nach D90.</summary>
    public PlayEvent ImportEvent(Guid userId, Guid? itemId, string sourceItemKey, int n) => new()
    {
        UserId = userId,
        ItemId = itemId,
        PlayedAt = T0.AddDays(n),
        Origin = PlayOrigin.Import,
        ImportSourceId = SourceId,
        SourceKey = $"{n}:{T0.AddDays(n).ToUnixTimeSeconds()}",
        SourceItemKey = sourceItemKey,
    };

    /// <summary>Quell-Item am Item mit Record (Offset, <c>LastPlayedAt</c> = T0 + 50 Tage), Account-Zuordnung und Import-Events.</summary>
    public async Task<ImportSourceItem> AddImportedAsync(Guid userId, Guid? itemId, string key, int events, int offset, int firstEvent = 0)
    {
        await using var db = await Host.ContextAsync();
        var sourceItem = SourceItem(key, itemId);
        db.ImportSourceItems.Add(sourceItem);
        db.ImportSourceItemKeys.Add(new ImportSourceItemKey { ImportSourceItemId = sourceItem.Id, Provider = "tmdb", Value = key });
        db.ImportRecords.Add(new ImportRecord
        {
            ImportSourceItemId = sourceItem.Id,
            UserId = userId,
            Hash = "state",
            ImportedAt = T0,
            ImportedPlayOffset = itemId is null ? 0 : offset,
            LastPlayedAt = T0.AddDays(50),
        });
        for (var i = 0; i < events; i++)
            db.PlayEvents.Add(ImportEvent(userId, itemId, key, firstEvent + i));
        db.ImportAccountMaps.Add(new ImportAccountMap { ImportSourceId = SourceId, SourceAccountKey = "acc-" + key + userId.ToString("N"), UserId = userId });
        await db.SaveChangesAsync(Ct);
        return sourceItem;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>
/// Quelle im Speicher für Lauf- und Quellen-Tests (<c>SourceType</c> <c>fake</c>). Inhalt setzt der Test, <see cref="Reachable"/>
/// <c>false</c> wirft <see cref="SourceUnavailableException"/>. <see cref="Accounts"/> tragen ihren <c>Access</c> (H-4).
/// </summary>
public sealed class FakeWatchHistorySource : IWatchHistorySource
{
    public const string Type = "fake";

    public string SourceType => Type;

    public bool Reachable { get; set; } = true;

    /// <summary>Instanz der Quelle <see cref="ImportHarness.SourceId"/> und jeder URL ohne Eintrag in <see cref="InstanceKeys"/>.</summary>
    public string InstanceKey { get; set; } = "fake-instance";

    /// <summary>Instanz je URL (weitere Fake-Quellen, <see cref="ImportHarness.AddFakeSourceAsync"/>).</summary>
    public Dictionary<Uri, string> InstanceKeys { get; } = [];

    public SourcePlatform Platform { get; set; } = SourcePlatform.Posix;

    public List<SourceLibrary> Libraries { get; } = [new SourceLibrary("1", "Movies", ImportItemKind.Movie, ImportHarness.T0.AddYears(-1))];

    public List<SourceAccount> Accounts { get; } = [];

    public List<SourceItem> Items { get; } = [];

    /// <summary>Zustände je Account-Schlüssel.</summary>
    public Dictionary<string, List<ImportedState>> States { get; } = [];

    /// <summary>Was <see cref="GetStatesAsync"/> je Aufruf in <see cref="StateQuery.Counters"/> zählt (H-3).</summary>
    public long PlaysWithoutSourceItem { get; set; }

    /// <summary>Verbindungen, mit denen die Quelle gerufen wurde (prüft die Auflösung über <c>ImportSourceConnections</c>).</summary>
    public List<SourceConnection> Connections { get; } = [];

    public List<SourceActivity>? Active { get; set; }

    private void Check(SourceConnection connection)
    {
        lock (Connections)
            Connections.Add(connection);
        if (!Reachable)
            throw new SourceUnavailableException();
    }

    public Task<SourceInfo> TestAsync(SourceConnection connection, CancellationToken cancellationToken)
    {
        Check(connection);
        return Task.FromResult(new SourceInfo(InstanceKeys.GetValueOrDefault(connection.Url) ?? InstanceKey, "1.0", Platform, [.. Libraries]));
    }

    public async IAsyncEnumerable<SourceAccount> GetAccountsAsync(SourceConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check(connection);
        foreach (var account in Accounts)
        {
            await Task.Yield();
            yield return account;
        }
    }

    public async IAsyncEnumerable<SourceItem> GetItemsAsync(SourceConnection connection, SourceLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check(connection);
        foreach (var item in Items.Where(i => i.LibraryKey == library.Key))
        {
            await Task.Yield();
            yield return item;
        }
    }

    public async IAsyncEnumerable<ImportedState> GetStatesAsync(
        SourceConnection connection, SourceAccount account, StateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check(connection);
        query.Counters?.AddPlaysWithoutSourceItem(PlaysWithoutSourceItem);
        foreach (var state in States.GetValueOrDefault(account.Key) ?? [])
        {
            if (query.SourceItemKeys is { } keys && !keys.Contains(state.SourceItemKey))
                continue;
            await Task.Yield();
            yield return state;
        }
    }

    public Task<IReadOnlyList<SourceActivity>?> GetActiveSessionsAsync(SourceConnection connection, CancellationToken cancellationToken)
    {
        Check(connection);
        return Task.FromResult<IReadOnlyList<SourceActivity>?>(Active);
    }
}
