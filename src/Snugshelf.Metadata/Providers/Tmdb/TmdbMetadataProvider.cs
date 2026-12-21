using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>
/// The built-in metadata provider <c>tmdb</c> (D169 (2)): active only with a TMDB key; identity keys <c>tmdb</c>,
/// <c>imdb</c>, <c>tvdb</c>; ordering <c>aired</c> (stored <c>tmdb.aired</c>); the match finds the TMDB id through a known
/// IMDb or TVDB id, else by a title search. Item images are original-size TMDB URLs (their source keys stay those of
/// before contract 1.4.0, so no image is fetched again), person photos and candidate posters are image keys.
/// <see cref="TmdbUnavailableException"/> surfaces as <see cref="ProviderUnavailableException"/>.
/// </summary>
public sealed partial class TmdbMetadataProvider(ITmdbClientProvider tmdb, TmdbProviderImages images) : IBuiltInMetadataProvider
{
    public const string Aired = "aired";

    private const string Movie = "movie";
    private const string Show = "show";
    private const string Imdb = "imdb";
    private const string Tvdb = "tvdb";

    public string Id => TmdbIds.ProviderId;

    public IReadOnlyList<string> Kinds { get; } = [Movie, Show];

    public bool IsActive => tmdb.Client is not null;

    public IReadOnlyList<string> IdentityKeys { get; } = [TmdbIds.ProviderId, Imdb, Tvdb];

    public IReadOnlyList<MetadataOrdering> Orderings { get; } = [new(Aired, Aired)];

    public bool SupportsSearch => true;

    public IProviderImages? Images => images;

    public bool IsValidId(string key, string value) => key switch
    {
        TmdbIds.ProviderId or Tvdb => value is not null && Digits().IsMatch(value),
        Imdb => value is not null && ImdbId().IsMatch(value),
        _ => false,
    };

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CallAsync(async client =>
        {
            var isShow = query.Kind == Show;
            foreach (var key in new[] { Imdb, Tvdb })
            {
                if (query.KnownIds.TryGetValue(key, out var value)
                    && await client.FindAsync(isShow, key, value, cancellationToken).ConfigureAwait(false) is { } found)
                    return new MetadataMatch(found, BySearch: false);
            }
            return await client.SearchAsync(isShow, query.Title, query.Year, query.Language, cancellationToken).ConfigureAwait(false) is { } hit
                ? new MetadataMatch(hit, BySearch: true)
                : null;
        });
    }

    public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.OwnKey is not { } key || query.Kind is not (Movie or Show))
            return Task.FromResult<MetadataResult?>(null);
        return CallAsync(async client =>
            await client.GetAsync(query.Kind == Show, key, query.Language, query.RatingCountry, cancellationToken).ConfigureAwait(false) is { } record
                ? MetadataResults.ToResult(record, Id)
                : null);
    }

    public Task<MetadataSeason?> GetSeasonAsync(MetadataSeasonQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Ordering != Aired)
            return Task.FromResult<MetadataSeason?>(null);
        return CallAsync(async client =>
        {
            if (await client.GetSeasonAsync(query.SeriesKey, query.SeasonNumber, query.Language, cancellationToken).ConfigureAwait(false) is not { } season)
                return null;
            var episodes = season.Episodes.Select(e =>
            {
                e.Record.ExternalIds[Id] = e.Id;
                return new MetadataEpisode(e.Season, e.Episode, MetadataResults.ToResult(e.Record, Id));
            }).ToList();
            return new MetadataSeason(MetadataResults.ToResult(season.Season, Id), episodes);
        });
    }

    public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return await CallAsync<IReadOnlyList<MetadataCandidate>>(async client =>
            [.. (await client.SearchCandidatesAsync(search.Kind == Show, search.Text, search.Year, search.Language, search.Limit, cancellationToken).ConfigureAwait(false))
                .Select(c => new MetadataCandidate(c.Id, c.Title, c.OriginalTitle, c.Year, c.Overview,
                    c.PosterPath is { } poster ? poster[1..] : null))]).ConfigureAwait(false) ?? [];
    }

    private async Task<T?> CallAsync<T>(Func<TmdbClient, Task<T?>> call)
    {
        if (tmdb.Client is not { } client)
            throw new ProviderUnavailableException("TMDB is not configured.");
        try
        {
            return await call(client).ConfigureAwait(false);
        }
        catch (TmdbUnavailableException e)
        {
            throw new ProviderUnavailableException(e.Message, e);
        }
    }

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex Digits();

    [GeneratedRegex("^tt[0-9]{5,12}$")]
    private static partial Regex ImdbId();
}
