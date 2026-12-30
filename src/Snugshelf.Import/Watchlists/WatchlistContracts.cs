using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Registries;

namespace Snugshelf.Import.Watchlists;

/// <summary>An external id (provider and value, such as <c>tmdb</c> <c>603</c>); one title may carry several of a provider.</summary>
public sealed record WatchlistExternalId(string Provider, string Value);

/// <summary>
/// One watchlist entry of a source (D155 (h)): kind, title, the external ids the source knows and when it was put on the
/// list, if the source says so.
/// </summary>
public sealed record WatchlistEntry(DiscoverKind Kind, string Title, int? Year, IReadOnlyList<WatchlistExternalId> ExternalIds, DateTimeOffset? AddedAt)
{
    /// <summary>
    /// The title in the catalogue (decision 18 of plan <c>m8-ext-import-feeds</c>): the first external id whose provider is
    /// a catalogue provider with a valid key, by the rule of <see cref="ICatalogueProviderRegistry.CatalogueIdOf"/>;
    /// <c>null</c> without one.
    /// </summary>
    public Core.Catalogue.CatalogueId? CatalogueId(ICatalogueProviderRegistry catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        return catalogue.CatalogueIdOf(ExternalIds.Select(i => KeyValuePair.Create(i.Provider, i.Value)));
    }
}

/// <summary>A read watchlist; <see cref="Private"/> = the source refused it (privacy setting of the account).</summary>
public sealed record WatchlistRead(IReadOnlyList<WatchlistEntry> Entries, bool Private)
{
    public static WatchlistRead Hidden { get; } = new([], true);
}

/// <summary>
/// Optional capability of an import source type: the watchlist of an account of a configured source (admin run). Resolved
/// by <see cref="SourceType"/>; a type without it imports no watchlists.
/// </summary>
public interface IWatchlistSource
{
    string SourceType { get; }

    Task<WatchlistRead> ReadAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken);
}

/// <summary>Name and picture of an account for an invitation preset (D155 (o)).</summary>
public sealed record SourceAccountProfile(string Name, Uri? Picture);

/// <summary>Optional capability: profile and picture of an account, for "invite as new user".</summary>
public interface ISourceAccountProfiles
{
    string SourceType { get; }

    /// <summary>The profile, <c>null</c> when the source does not know the account.</summary>
    Task<SourceAccountProfile?> GetAsync(SourceConnection connection, SourceAccount account, CancellationToken cancellationToken);

    /// <summary>The picture bytes (at most <paramref name="maxBytes"/>), <c>null</c> on any failure.</summary>
    Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken);
}
