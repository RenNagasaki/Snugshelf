using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Gemeinsames Gerüst der Import-Tests (M3.5 Welle 0, Pläne ergänzen nur): Host mit Film-Bibliothek, eine Plex-Quelle
/// mit Bibliotheks-Zuordnung <c>"1"</c>, Bausteine für Quell-Items, Records und Import-Events, und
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

    /// <summary>Die Fake-Quelle des Hosts (<c>SourceType</c> <c>fake</c>); die Quelle <see cref="SourceId"/> hat Typ <c>plex</c>.</summary>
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
        var source = new ImportSource { Type = "plex", Name = "Plex", SourceInstanceKey = "machine-" + Guid.NewGuid().ToString("N"), CreatedAt = T0 };
        await using var db = await host.ContextAsync();
        db.ImportSources.Add(source);
        db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = source.Id, SourceLibraryKey = "1", LibraryId = library.Id });
        await db.SaveChangesAsync(Ct);
        return new ImportHarness(host, library.Id, folder, source.Id, fake);
    }

    public ImportSourceItem SourceItem(string key, Guid? itemId) => new()
    {
        ImportSourceId = SourceId,
        SourceItemKey = key,
        SourceLibraryKey = "1",
        Kind = ItemKind.Movie,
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
/// <c>false</c> wirft <see cref="SourceUnavailableException"/>.
/// </summary>
public sealed class FakeWatchHistorySource : IWatchHistorySource
{
    public string SourceType => "fake";

    public bool Reachable { get; set; } = true;

    public string InstanceKey { get; set; } = "fake-instance";

    public SourcePlatform Platform { get; set; } = SourcePlatform.Posix;

    public List<SourceLibrary> Libraries { get; } = [new SourceLibrary("1", "Movies", ItemKind.Movie, ImportHarness.T0.AddYears(-1))];

    public List<SourceAccount> Accounts { get; } = [];

    public List<SourceItem> Items { get; } = [];

    /// <summary>Zustände je Account-Schlüssel.</summary>
    public Dictionary<string, List<ImportedState>> States { get; } = [];

    public List<SourceActivity>? Active { get; set; }

    private void Check()
    {
        if (!Reachable)
            throw new SourceUnavailableException();
    }

    public Task<SourceInfo> TestAsync(SourceConnection connection, CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult(new SourceInfo(InstanceKey, "1.0", Platform, [.. Libraries]));
    }

    public async IAsyncEnumerable<SourceAccount> GetAccountsAsync(SourceConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check();
        foreach (var account in Accounts)
        {
            await Task.Yield();
            yield return account;
        }
    }

    public async IAsyncEnumerable<SourceItem> GetItemsAsync(SourceConnection connection, SourceLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check();
        foreach (var item in Items.Where(i => i.LibraryKey == library.Key))
        {
            await Task.Yield();
            yield return item;
        }
    }

    public async IAsyncEnumerable<ImportedState> GetStatesAsync(
        SourceConnection connection, SourceAccount account, StateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Check();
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
        Check();
        return Task.FromResult<IReadOnlyList<SourceActivity>?>(Active);
    }
}
