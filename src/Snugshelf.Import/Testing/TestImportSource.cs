using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Configuration;
using Snugshelf.Import.Registries;

namespace Snugshelf.Import.Testing;

/// <summary>
/// Feste Quelle vom Typ <c>test</c> für das E2E der Admin-Seite Import (Review M3.5 M-5, D103), auf dem Vertrag
/// (decision 18 of plan <c>m8-ext-import-feeds</c>). Sie liegt im Image, zählt aber nur mit <c>Import:TestSource=true</c>
/// (sonst Anlegen → 400 <c>import.source_type_unknown</c>). Spricht mit niemandem: jede URL, kein Token nötig, immer
/// dieselbe Instanz. Inhalt: Bibliothek <c>1</c> „Test movies“ unter <see cref="Root"/> mit einem Film, den eine
/// Bibliothek aus <c>web/e2e/fixtures/media/import/movies</c> per Pfad trifft, und einem, den es dort nicht gibt; ein
/// Account <c>admin</c> mit einem Play am ersten Film.
/// </summary>
public sealed class TestImportSource : IImportSource
{
    public const string Type = "test";

    public const string InstanceKey = "snugshelf-test-source";

    /// <summary>Wurzel der Quell-Pfade, im E2E per Pfad-Mapping auf den Medienordner abgebildet.</summary>
    public const string Root = "/test-source/movies";

    private static readonly DateTimeOffset Created = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly ImportLibrary Movies = new("1", "Test movies", ImportItemKinds.Movie, Created);

    private static readonly ImportAccount Admin = new("1", "admin", null, ImportAccountAccess.Full);

    private static readonly ImportItem[] Items =
    [
        new("1:alpha", "1", ImportItemKinds.Movie, new Dictionary<string, string>(), null, Root + "/Alpha Import (2001)/Alpha Import (2001).mkv",
            "Alpha Import", 2001, Created.AddDays(1), true),
        new("1:omega", "1", ImportItemKinds.Movie, new Dictionary<string, string>(), null, Root + "/Omega Import (1999)/Omega Import (1999).mkv",
            "Omega Import", 1999, Created.AddDays(2), true),
    ];

    private static readonly DateTimeOffset Played = new(2024, 5, 1, 20, 0, 0, TimeSpan.Zero);

    private static readonly ImportState[] States =
    [
        new("1:alpha", true, Played, 1, Played, 0, 80, [new ImportPlay("1:" + Played.ToUnixTimeSeconds(), Played)]),
        new("1:omega", true, Played, 1, Played, 0, null, [new ImportPlay("2:" + Played.ToUnixTimeSeconds(), Played)]),
    ];

    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult(new ImportSourceInfo(InstanceKey, "1", ImportRules.Posix, [Movies]));

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return Admin;
    }

    public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        foreach (var item in Items.Where(i => i.LibraryKey == library.Key))
        {
            await Task.Yield();
            yield return item;
        }
    }

    public async IAsyncEnumerable<ImportState> GetStatesAsync(
        ImportConnection connection, ImportAccount account, ImportStateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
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

    public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImportActivity>?>([]);
}

/// <summary>
/// The built-in import source <c>test</c> of the core addon <see cref="AddonId"/>: history only, no capabilities.
/// <see cref="Enabled"/> follows <c>Import:TestSource</c>; the host lists the source only when it is on (decision 12).
/// </summary>
public sealed class TestImportSourceRegistration(SnugshelfSettings settings) : IBuiltInImportSource
{
    public const string AddonId = "snugshelf";

    string IBuiltInImportSource.AddonId => AddonId;

    public bool Enabled => settings.Import.TestSource;

    public string Type => TestImportSource.Type;

    public IImportSource Source { get; } = new TestImportSource();

    public IImportWatchlists? Watchlists => null;

    public IImportAccountProfiles? AccountProfiles => null;

    public IImportSelfImport? SelfImport => null;
}

/// <summary>
/// DI of the E2E test source (D103); the host skips it while <c>Import:TestSource</c> is off.
/// </summary>
public static class TestImportSourceServices
{
    public static IServiceCollection AddSnugshelfTestImportSource(this IServiceCollection services)
    {
        services.AddSingleton<IBuiltInImportSource, TestImportSourceRegistration>();
        return services;
    }
}
