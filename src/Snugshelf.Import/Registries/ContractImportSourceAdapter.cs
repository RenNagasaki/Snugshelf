using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using static Snugshelf.Import.Registries.ImportSourceMapping;

namespace Snugshelf.Import.Registries;

/// <summary>
/// A contract import source in the Core shape <see cref="IWatchHistorySource"/> (decision 12): every record through
/// <see cref="ImportSourceMapping"/>. The counters of a state query reach the caller only when the enumeration finished
/// (decision 13); an exception or an enumeration the caller stops early copies none. Exceptions pass unchanged: the
/// host's guard maps an addon's failures before they get here.
/// </summary>
public sealed class ContractImportSourceAdapter : IWatchHistorySource
{
    private readonly IImportSource _source;

    public ContractImportSourceAdapter(string type, IImportSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(source);
        SourceType = type;
        _source = source;
    }

    public string SourceType { get; }

    /// <summary>
    /// The handle of one type: the history source and the given optional capabilities, each adapted. Throws when the
    /// capabilities of <paramref name="info"/> do not match the parts given.
    /// </summary>
    public static ImportSourceHandle Handle(
        ImportSourceTypeInfo info,
        IImportSource source,
        IImportWatchlists? watchlists,
        IImportAccountProfiles? accountProfiles,
        IImportSelfImport? selfImport)
    {
        ArgumentNullException.ThrowIfNull(info);
        var given = ImportSourceCapabilities.Of(watchlists is not null, accountProfiles is not null, selfImport is not null);
        if (!given.SequenceEqual(ImportSourceCapabilities.All.Where(info.Has)))
            throw new InvalidOperationException(
                $"The import source type '{info.Type}' lists the capabilities [{string.Join(", ", info.Capabilities)}] but gives [{string.Join(", ", given)}].");
        return new(info,
            new ContractImportSourceAdapter(info.Type, source),
            watchlists is null ? null : new ContractWatchlistAdapter(info.Type, watchlists),
            accountProfiles is null ? null : new ContractAccountProfilesAdapter(info.Type, accountProfiles),
            selfImport is null ? null : new ContractSelfImportAdapter(info.Type, selfImport));
    }

    public async Task<SourceInfo> TestAsync(SourceConnection connection, CancellationToken cancellationToken) =>
        ToCore(await _source.TestAsync(ToContract(connection), cancellationToken).ConfigureAwait(false));

    public async IAsyncEnumerable<SourceAccount> GetAccountsAsync(SourceConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var account in _source.GetAccountsAsync(ToContract(connection), cancellationToken).ConfigureAwait(false))
            yield return ToCore(account);
    }

    public async IAsyncEnumerable<SourceItem> GetItemsAsync(SourceConnection connection, SourceLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in _source.GetItemsAsync(ToContract(connection), ToContract(library), cancellationToken).ConfigureAwait(false))
            yield return ToCore(item);
    }

    public async IAsyncEnumerable<ImportedState> GetStatesAsync(
        SourceConnection connection,
        SourceAccount account,
        StateQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var contractQuery = ToContract(query);
        await foreach (var state in _source.GetStatesAsync(ToContract(connection), ToContract(account), contractQuery, cancellationToken).ConfigureAwait(false))
            yield return ToCore(state);
        if (contractQuery.Counters is { } read && query.Counters is { } target)
            AddTo(read, target);
    }

    public async Task<IReadOnlyList<SourceActivity>?> GetActiveSessionsAsync(SourceConnection connection, CancellationToken cancellationToken) =>
        await _source.GetActiveSessionsAsync(ToContract(connection), cancellationToken).ConfigureAwait(false) is { } sessions
            ? [.. sessions.Select(ToCore)]
            : null;
}
