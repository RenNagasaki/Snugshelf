using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import.Plex;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>Uhr, die der Test vorstellt (Ablauf des Caches).</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class PlexTestKit
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static PlexSource Source(PlexFakeServer server, TimeProvider? clock = null, int pageSize = 500) =>
        Source(server, new PlexConnectionCache(clock ?? new ManualClock()), pageSize);

    public static PlexSource Source(PlexFakeServer server, PlexConnectionCache cache, int pageSize = 500) =>
        new(new FakeHttpClientFactory(server.CreateHandler()), cache, NullLogger<PlexSource>.Instance) { PageSize = pageSize };

    public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source.WithCancellation(Ct))
            list.Add(item);
        return list;
    }

    /// <summary>Alle Accounts samt Zuständen der Bibliotheken der Quelle, wie ein Lauf sie liest.</summary>
    public static async Task<Dictionary<string, (List<ImportState> States, ImportReadCounters Counters)>> ReadAllAsync(
        PlexSource source, ImportConnection connection, IReadOnlyCollection<string>? libraries = null)
    {
        var info = await source.TestAsync(connection, Ct);
        var keys = libraries ?? [.. info.Libraries.Select(l => l.Key)];
        var result = new Dictionary<string, (List<ImportState>, ImportReadCounters)>();
        foreach (var account in await source.GetAccountsAsync(connection, Ct).ToListAsync())
        {
            var counters = new ImportReadCounters();
            result[account.Key] = (await source.GetStatesAsync(connection, account, new ImportStateQuery(keys, Counters: counters), Ct).ToListAsync(), counters);
        }
        return result;
    }
}
