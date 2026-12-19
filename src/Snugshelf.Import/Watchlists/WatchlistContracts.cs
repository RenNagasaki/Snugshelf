using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Watchlists;

/// <summary>An external id (<c>tmdb</c>, <c>tvdb</c>, <c>imdb</c>); one title may carry several of a provider.</summary>
public sealed record WatchlistExternalId(string Provider, string Value);

/// <summary>
/// One watchlist entry of a source (D155 (h)): kind, title, the external ids the source knows and when it was put on the
/// list, if the source says so.
/// </summary>
public sealed record WatchlistEntry(DiscoverKind Kind, string Title, int? Year, IReadOnlyList<WatchlistExternalId> ExternalIds, DateTimeOffset? AddedAt)
{
    /// <summary>The title in the catalogue: the first well-formed external id of the catalogue provider, else <c>null</c>.</summary>
    public CatalogueId? CatalogueId =>
        ExternalIds.Where(i => i.Provider == TransitionalCatalogue.TmdbProviderId)
            .Select(i => Core.Catalogue.CatalogueId.TryCreate(i.Provider, i.Value, out var id) ? id : (CatalogueId?)null)
            .FirstOrDefault(id => id is not null);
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

/// <summary>Resolves the optional capabilities of a source type (the last registration of a type wins).</summary>
public sealed class SourceCapabilities(IEnumerable<IWatchlistSource> watchlists, IEnumerable<ISourceAccountProfiles> profiles, IEnumerable<SelfImport.ISelfImportSource> selfImports)
{
    private readonly Dictionary<string, IWatchlistSource> _watchlists = Index(watchlists, w => w.SourceType);
    private readonly Dictionary<string, ISourceAccountProfiles> _profiles = Index(profiles, p => p.SourceType);
    private readonly Dictionary<string, SelfImport.ISelfImportSource> _selfImports = Index(selfImports, s => s.SourceType);

    public IWatchlistSource? Watchlist(string type) => _watchlists.GetValueOrDefault(type);

    public ISourceAccountProfiles? Profiles(string type) => _profiles.GetValueOrDefault(type);

    public SelfImport.ISelfImportSource? SelfImport(string type) => _selfImports.GetValueOrDefault(type);

    private static Dictionary<string, T> Index<T>(IEnumerable<T> all, Func<T, string> key)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in all)
            result[key(item)] = item;
        return result;
    }
}
