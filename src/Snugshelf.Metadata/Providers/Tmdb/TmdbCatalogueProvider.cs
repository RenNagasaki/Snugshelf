using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Scheduling;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>
/// The built-in TMDB catalogue (contract 1.4.0, D169 (1)): active while a TMDB key is set. Lists per
/// <see cref="TmdbCatalogueLists"/> in the server language, the anime current season through
/// <see cref="AnimeSeasonService"/>; keys are TMDB ids (<see cref="IsTmdbKey"/>), image keys TMDB paths without the
/// leading slash. Images pass through <c>/images/tmdb/</c>, so the provider has no <see cref="IProviderImages"/>.
/// An unreachable TMDB or AniList surfaces as <see cref="ProviderUnavailableException"/>.
/// </summary>
public sealed class TmdbCatalogueProvider(ITmdbClientProvider tmdb, AnimeSeasonService animeSeason, SnugshelfSettings settings)
    : IBuiltInCatalogueProvider
{
    public const string ProviderId = TmdbIds.ProviderId;

    public const string AttributionKey = "attribution";

    public string Id => ProviderId;

    public bool IsActive => tmdb.Client is not null;

    public IReadOnlyList<CatalogueList> Lists { get; } = [.. TmdbCatalogueLists.All.Select(e => e.List)];

    public string? AttributionLabelKey => AttributionKey;

    public bool IsValidKey(string key) => IsTmdbKey(key);

    /// <summary>A TMDB id: a positive decimal number of at most 12 digits without a leading zero.</summary>
    public static bool IsTmdbKey(string? key) =>
        key is { Length: > 0 and <= 12 } && key[0] != '0' && key.All(char.IsAsciiDigit);

    public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (TmdbCatalogueLists.Find(query.ListKey) is not { } entry)
            return Task.FromResult<CataloguePage?>(null);
        return CallAsync<CataloguePage?>(async client =>
        {
            var (category, list, kind) = entry.Legacy;
            var page = Math.Clamp(query.Page, 1, TmdbClient.MaxDiscoverPage);
            if (list == DiscoverList.CurrentSeason)
            {
                if (page > 1)
                    return new CataloguePage([], page, 1);
                var season = await animeSeason.CurrentAsync(client, kind, query.Language, cancellationToken).ConfigureAwait(false);
                return new CataloguePage([.. season.Select(TitleOf)], 1, season.Count == 0 ? 0 : 1);
            }
            var timeZone = list == DiscoverList.AiringToday ? CronPlan.Zone(settings.Server.TimeZone).Id : "UTC";
            var result = await client.DiscoverAsync(category, list, kind, page, query.Language, CatalogueContent.RegionOf(query.Language), timeZone, cancellationToken).ConfigureAwait(false);
            return new CataloguePage([.. result.Items.Select(TitleOf)], result.Page, result.TotalPages);
        });
    }

    public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CallAsync(async client =>
        {
            if (await client.GetTitleAsync(KindOf(query.ContentKind), query.Key, query.Language, cancellationToken).ConfigureAwait(false) is not { } title)
                return null;
            return new CatalogueTitleInfo
            {
                Title = new CatalogueTitle(title.TmdbId, query.ContentKind, title.Title, title.Year, title.Overview, ImageKey(title.PosterPath)),
                AlternateIds = string.IsNullOrWhiteSpace(title.TvdbId)
                    ? new Dictionary<string, string>()
                    : new Dictionary<string, string>(StringComparer.Ordinal) { [TvdbProviderId] = title.TvdbId.Trim() },
                IsAnime = title.IsAnime,
                Seasons = [.. title.Seasons.Select(s => new CatalogueSeason(s.Number, s.Name, s.EpisodeCount, s.AirDate))],
            };
        });
    }

    public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CallAsync(async client =>
        {
            var kind = KindOf(query.ContentKind);
            if (await client.GetTitleDetailsAsync(kind, query.Key, query.Language, query.RatingCountry, TmdbClient.VideoLanguageSet(query.VideoLanguages), cancellationToken)
                    .ConfigureAwait(false) is not { } details)
                return null;
            return DetailsOf(details, query.ContentKind);
        });
    }

    public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) =>
        CallAsync(async client => await client.GetPersonAsync(personKey, language, cancellationToken).ConfigureAwait(false) is { } person
            ? new CataloguePerson
            {
                Key = personKey,
                Biography = person.Biography,
                BirthDate = person.BirthDate,
                DeathDate = person.DeathDate,
                BirthPlace = person.BirthPlace,
                KnownFor = person.KnownFor,
            }
            : null);

    public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<CatalogueTitle>?>(async client =>
            await client.GetPersonTitlesAsync(personKey, language, cancellationToken).ConfigureAwait(false) is { } titles ? [.. titles.Select(TitleOf)] : null);

    public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CallAsync(client => client.GetRecommendationsAsync(KindOf(query.ContentKind), query.Key, query.Language, cancellationToken));
    }

    /// <summary>
    /// The episodes that aired in the window, from the seasons that can hold one: started by its end, and for a regular
    /// season not replaced by a later season that started before the window; a season without episodes is skipped. A season answered 404 counts as empty.
    /// </summary>
    public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CallAsync<IReadOnlyList<CatalogueAiredEpisode>?>(async client =>
        {
            if (await client.GetTitleAsync(DiscoverKind.Show, query.Key, MetadataLanguages.Default, cancellationToken).ConfigureAwait(false) is not { } title)
                return null;
            var aired = new List<CatalogueAiredEpisode>();
            foreach (var season in SeasonsFor(title.Seasons, query.From, query.To))
            {
                foreach (var (episode, date) in await client.GetEpisodeAirDatesAsync(query.Key, season, cancellationToken).ConfigureAwait(false) ?? [])
                {
                    if (date >= query.From && date <= query.To)
                        aired.Add(new CatalogueAiredEpisode(season, episode, date));
                }
            }
            return aired;
        });
    }

    public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return CallAsync(async client =>
            await client.SearchExactAsync(KindOf(search.ContentKind), search.Title, search.Year, search.Language, cancellationToken).ConfigureAwait(false) is { } hit
                ? TitleOf(hit)
                : null);
    }

    internal static CatalogueTitleDetails DetailsOf(TmdbTitleDetails details, string contentKind) =>
        new CatalogueTitleDetails
        {
            Title = new CatalogueTitle(details.TmdbId, contentKind, details.Title, details.Year, details.Overview, ImageKey(details.PosterPath), details.Rating),
            OriginalTitle = details.OriginalTitle,
            Tagline = details.Tagline,
            Genres = details.Genres,
            RuntimeMinutes = details.RuntimeMinutes,
            ContentRating = details.Certification,
            VoteCount = details.VoteCount,
            Adult = details.Adult,
            BackdropKey = ImageKey(details.BackdropPath),
            Backdrops = Images(details.Backdrops),
            Posters = Images(details.Posters),
            Trailers = [.. details.Videos.Select(v => new CatalogueVideo(v.Key, v.Name, v.Type, v.Language, v.Official, v.PublishedAt))],
            Cast = [.. details.Cast.Select(CreditOf)],
            Crew = [.. details.Crew.Select(CreditOf)],
            OriginalLanguage = details.OriginalLanguage,
        };

    internal static IReadOnlyList<int> SeasonsFor(IReadOnlyList<TmdbSeason> seasons, DateOnly from, DateOnly to)
    {
        var regular = seasons.Where(s => s.Number > 0).OrderBy(s => s.Number).ToList();
        var result = new List<int>();
        foreach (var season in seasons.OrderBy(s => s.Number))
        {
            if (season.EpisodeCount == 0 || season.AirDate is not { } started || started > to)
                continue;
            if (season.Number > 0 && regular.Any(later => later.Number > season.Number && later.AirDate is { } next && next < from))
                continue;
            result.Add(season.Number);
        }
        return result;
    }

    private const string TvdbProviderId = "tvdb";

    private async Task<T> CallAsync<T>(Func<TmdbClient, Task<T>> call)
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
        catch (AniListUnavailableException e)
        {
            throw new ProviderUnavailableException(e.Message, e);
        }
    }

    private static DiscoverKind KindOf(string contentKind) => contentKind == CatalogueContentKinds.Series ? DiscoverKind.Show : DiscoverKind.Movie;

    private static string ContentKindOf(DiscoverKind kind) => kind == DiscoverKind.Show ? CatalogueContentKinds.Series : CatalogueContentKinds.Movie;

    private static CatalogueTitle TitleOf(TmdbDiscoverItem item) =>
        new(item.TmdbId, ContentKindOf(item.Kind), item.Title, item.Year, item.Overview, ImageKey(item.PosterPath), item.Rating);

    private static string? ImageKey(string? path) => ProviderImageKeys.KeyOf(ProviderId, path);

    private static IReadOnlyList<CatalogueImage> Images(IReadOnlyList<TmdbImage> images) =>
        [.. images.Select(i => ImageKey(i.Path) is { } key ? new CatalogueImage(key, i.Width, i.Height) : null).OfType<CatalogueImage>()];

    private static CatalogueCredit CreditOf(TmdbCredit credit) => new(credit.TmdbId, credit.Name, credit.Kind switch
    {
        CreditKind.Director => MetadataCreditKinds.Director,
        CreditKind.Writer => MetadataCreditKinds.Writer,
        CreditKind.Producer => MetadataCreditKinds.Producer,
        _ => MetadataCreditKinds.Actor,
    }, credit.Role, ImageKey(credit.ProfilePath));
}
