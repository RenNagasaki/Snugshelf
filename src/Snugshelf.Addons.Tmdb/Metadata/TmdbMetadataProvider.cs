using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The metadata provider <c>tmdb</c> (D169 (2)): active only with an API key; identity keys <c>tmdb</c>, <c>imdb</c>,
/// <c>tvdb</c>; ordering <c>aired</c> (stored <c>tmdb.aired</c>). The match finds the TMDB id through a known IMDb or TVDB id,
/// else by a title search. Item images are original-size TMDB addresses, person photos and candidate posters image keys.
/// </summary>
internal sealed partial class TmdbMetadataProvider(TmdbClient client, TmdbImages images, TmdbBudget budget) : IMetadataProvider
{
    public const string Aired = "aired";

    private const string Movie = "movie";
    private const string Show = "show";
    private const string Imdb = "imdb";
    private const string Tvdb = "tvdb";

    public IReadOnlyList<string> Kinds { get; } = [Movie, Show];

    public bool IsActive => client.IsConfigured;

    public IReadOnlyList<string> IdentityKeys { get; } = [TmdbNames.ProviderId, Imdb, Tvdb];

    public IReadOnlyList<MetadataOrdering> Orderings { get; } = [new(Aired, Aired)];

    public bool SupportsSearch => true;

    public IProviderImages? Images => images;

    public bool IsValidId(string key, string value) => key switch
    {
        TmdbNames.ProviderId or Tvdb => value is not null && Digits().IsMatch(value),
        Imdb => value is not null && ImdbId().IsMatch(value),
        _ => false,
    };

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return budget.RunAsync(TmdbCallKind.Refresh, async token =>
        {
            var isShow = query.Kind == Show;
            foreach (var key in new[] { Imdb, Tvdb })
            {
                if (query.KnownIds.TryGetValue(key, out var value) && await client.FindAsync(isShow, key, value, token).ConfigureAwait(false) is { } found)
                    return new MetadataMatch(found, BySearch: false);
            }
            return await client.SearchAsync(isShow, query.Title, query.Year, query.Language, token).ConfigureAwait(false) is { } hit
                ? new MetadataMatch(hit, BySearch: true)
                : null;
        }, cancellationToken);
    }

    public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.OwnKey is not { } key || query.Kind is not (Movie or Show))
            return Task.FromResult<MetadataResult?>(null);
        return budget.RunAsync(TmdbCallKind.Refresh,
            token => client.GetAsync(query.Kind == Show, key, query.Language, query.RatingCountry, token), cancellationToken);
    }

    public Task<MetadataSeason?> GetSeasonAsync(MetadataSeasonQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Ordering == Aired
            ? budget.RunAsync(TmdbCallKind.Refresh, token => client.GetSeasonAsync(query.SeriesKey, query.SeasonNumber, query.Language, token), cancellationToken)
            : Task.FromResult<MetadataSeason?>(null);
    }

    public Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return budget.RunAsync(TmdbCallKind.Request,
            token => client.SearchCandidatesAsync(search.Kind == Show, search.Text, search.Year, search.Language, search.Limit, token), cancellationToken);
    }

    [GeneratedRegex(@"^[0-9]{1,12}\z")]
    private static partial Regex Digits();

    [GeneratedRegex(@"^tt[0-9]{5,12}\z")]
    private static partial Regex ImdbId();
}
