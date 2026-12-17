using System.Runtime.CompilerServices;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Testing;

/// <summary>
/// Feste Quelle vom Typ <c>test</c> für das E2E der Admin-Seite Import (Review M3.5 M-5, D103). Sie liegt im Image, ist
/// aber nur mit <c>Import:TestSource=true</c> sichtbar (<c>WatchHistorySources</c> lässt sie sonst weg, Anlegen → 400
/// <c>import.source_type_unknown</c>). Spricht mit niemandem: jede URL, kein Token nötig, immer dieselbe Instanz.
/// Inhalt: Bibliothek <c>1</c> „Test movies“ unter <see cref="Root"/> mit einem Film, den eine Bibliothek aus
/// <c>web/e2e/fixtures/media/import/movies</c> per Pfad trifft, und einem, den es dort nicht gibt; ein Account
/// <c>admin</c> mit einem Play am ersten Film.
/// </summary>
public sealed class TestWatchHistorySource : IWatchHistorySource
{
    public const string Type = "test";

    public const string InstanceKey = "snugshelf-test-source";

    /// <summary>Wurzel der Quell-Pfade, im E2E per Pfad-Mapping auf den Medienordner abgebildet.</summary>
    public const string Root = "/test-source/movies";

    private static readonly DateTimeOffset Created = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SourceLibrary Movies = new("1", "Test movies", ImportItemKind.Movie, Created);

    private static readonly SourceAccount Admin = new("1", "admin", null, SourceAccountAccess.Full);

    private static readonly SourceItem[] Items =
    [
        new("1:alpha", "1", ImportItemKind.Movie, new Dictionary<string, string>(), null, Root + "/Alpha Import (2001)/Alpha Import (2001).mkv",
            "Alpha Import", 2001, Created.AddDays(1), true),
        new("1:omega", "1", ImportItemKind.Movie, new Dictionary<string, string>(), null, Root + "/Omega Import (1999)/Omega Import (1999).mkv",
            "Omega Import", 1999, Created.AddDays(2), true),
    ];

    private static readonly DateTimeOffset Played = new(2024, 5, 1, 20, 0, 0, TimeSpan.Zero);

    private static readonly ImportedState[] States =
    [
        new("1:alpha", true, Played, 1, Played, 0, 80, [new SourcePlay("1:" + Played.ToUnixTimeSeconds(), Played)]),
        new("1:omega", true, Played, 1, Played, 0, null, [new SourcePlay("2:" + Played.ToUnixTimeSeconds(), Played)]),
    ];

    public string SourceType => Type;

    public Task<SourceInfo> TestAsync(SourceConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult(new SourceInfo(InstanceKey, "1", SourcePlatform.Posix, [Movies]));

    public async IAsyncEnumerable<SourceAccount> GetAccountsAsync(SourceConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return Admin;
    }

    public async IAsyncEnumerable<SourceItem> GetItemsAsync(SourceConnection connection, SourceLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        foreach (var item in Items.Where(i => i.LibraryKey == library.Key))
        {
            await Task.Yield();
            yield return item;
        }
    }

    public async IAsyncEnumerable<ImportedState> GetStatesAsync(
        SourceConnection connection, SourceAccount account, StateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(query);
        if (account.Key != Admin.Key || !query.LibraryKeys.Contains(Movies.Key))
            yield break;
        foreach (var state in States)
        {
            if (query.SourceItemKeys is { } keys && !keys.Contains(state.SourceItemKey))
                continue;
            if (query.Since is { } since && state.LastPlayedAt <= since)
                continue;
            await Task.Yield();
            yield return state;
        }
    }

    public Task<IReadOnlyList<SourceActivity>?> GetActiveSessionsAsync(SourceConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SourceActivity>?>([]);
}
