using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import.Registries;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Sources;

/// <summary>Hilfen der Quellen- und Export-Tests (Plan <c>m35-sources</c>) als Erweiterungen von <see cref="ImportHarness"/> (Re-Review R-N5).</summary>
internal static class SourcesHarness
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Host mit <see cref="FakeWatchHistorySource"/> und <see cref="DeniedWatchHistorySource"/> (Typ <c>fake-denied</c>).</summary>
    public static Task<ImportHarness> StartSourcesAsync(DatabaseKind kind, PostgresFixture postgres) =>
        ImportHarness.StartAsync(kind, postgres, s => s.AddSingleton<IBuiltInImportSource, DeniedWatchHistorySource>());

    /// <summary>Ein User (keine Admin-Rolle) mit Zugriff auf die angegebenen Bibliotheken.</summary>
    public static async Task<Guid> AddUserAsync(this ImportHarness h, string name, params Guid[] libraries)
    {
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Email = name + "@example.org", Role = UserRole.User, CreatedAt = ImportHarness.T0 };
        await using var db = await h.Host.ContextAsync();
        db.Users.Add(user);
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user.Id, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    /// <summary>Quell-Item ohne Treffer mit Record (<c>SourceState</c>) und <paramref name="parked"/> geparkten Events des Users.</summary>
    public static async Task<ImportSourceItem> AddUnmatchedAsync(this ImportHarness h, Guid userId, string key, int parked, int firstEvent, ImportMatchedBy matchedBy = ImportMatchedBy.Auto)
    {
        await using var db = await h.Host.ContextAsync();
        var item = h.SourceItem(key, null);
        item.MatchedBy = matchedBy;
        item.Title = "Unmatched " + key;
        item.Year = 1999;
        item.SourceExternalIds = """{"imdb":"tt-""" + key + "\"}";
        db.ImportSourceItems.Add(item);
        db.ImportRecords.Add(new ImportRecord
        {
            ImportSourceItemId = item.Id,
            UserId = userId,
            Hash = "state",
            ImportedAt = ImportHarness.T0,
            SourceState = new ImportedSourceState(true, ImportHarness.T0, ImportHarness.T0, parked, 0, 60).ToJson(),
        });
        for (var i = 0; i < parked; i++)
            db.PlayEvents.Add(h.ImportEvent(userId, null, key, firstEvent + i));
        await db.SaveChangesAsync(Ct);
        return item;
    }
}

/// <summary>Quelle, die jede Verbindung mit <c>import.source_unauthorized</c> ablehnt (abgelehntes Token), eingebaut über den Vertrag.</summary>
public sealed class DeniedWatchHistorySource : IBuiltInImportSource, IImportSource
{
    public const string Type = "fake-denied";

    string IBuiltInImportSource.AddonId => FakeWatchHistorySource.TestAddonId;

    string IBuiltInImportSource.Type => Type;

    IImportSource IBuiltInImportSource.Source => this;

    IImportWatchlists? IBuiltInImportSource.Watchlists => null;

    IImportAccountProfiles? IBuiltInImportSource.AccountProfiles => null;

    IImportSelfImport? IBuiltInImportSource.SelfImport => null;

    private static SourceUnavailableException Denied() => new("import.source_unauthorized", "The source rejected the token.");

    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) => throw Denied();

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        throw Denied();
#pragma warning disable CS0162 // Iterator braucht ein yield.
        yield break;
#pragma warning restore CS0162
    }

    public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        throw Denied();
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    public async IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        throw Denied();
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) => throw Denied();
}
