using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The catalogue provider <c>tmdb</c> (D169 (1)): active only with an API key. Lists per <see cref="TmdbCatalogueLists"/>, the current
/// anime season through <see cref="IAnimeCurrentSeason"/>; keys are TMDB ids, image keys TMDB paths without the slash. It names no
/// images of its own: the host serves them from the metadata provider of the same id.
/// </summary>
internal sealed class TmdbCatalogueProvider(TmdbClient client, TmdbBudget budget, TmdbAiredSeasons airedSeasons, IAnimeCurrentSeason currentSeason)
    : ICatalogueProvider
{
    private const string Tvdb = "tvdb";
    private const int MaxKeyLength = 12;

    public bool IsActive => client.IsConfigured;

    public IReadOnlyList<CatalogueList> Lists { get; } = [.. TmdbCatalogueLists.All.Select(e => e.List)];

    public string? AttributionLabelKey => "attribution";

    /// <summary>A positive number without a leading zero. The host keeps the same rule for the time this addon is off.</summary>
    public bool IsValidKey(string key) => key is { Length: > 0 and <= MaxKeyLength } && key[0] != '0' && key.All(char.IsAsciiDigit);

    public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (TmdbCatalogueLists.Find(query.ListKey) is not { } entry)
            return Task.FromResult<CataloguePage?>(null);
        var page = Math.Clamp(query.Page, 1, TmdbClient.MaxDiscoverPage);
        return budget.RunAsync<CataloguePage?>(TmdbCallKind.List, async token =>
        {
            if (entry.Source == DiscoverList.CurrentSeason)
                return await CurrentSeasonAsync(entry.List.ContentKind, page, query.Language, token).ConfigureAwait(false);
            var found = await client.DiscoverAsync(entry.Category, entry.Source, entry.List.ContentKind, page, query.Language,
                RegionOf(query.Language), query.TimeZone ?? "UTC", token).ConfigureAwait(false);
            return new CataloguePage([.. found.Items.Select(TitleOf)], found.Page, found.TotalPages);
        }, cancellationToken);
    }

    public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return budget.RunAsync(TmdbCallKind.Request, async token =>
            await client.GetTitleAsync(query.ContentKind, query.Key, query.Language, token).ConfigureAwait(false) is { } title
                ? InfoOf(title)
                : null, cancellationToken);
    }

    public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return budget.RunAsync(TmdbCallKind.Request, async token =>
            await client.GetTitleDetailsAsync(query.ContentKind, query.Key, query.Language, query.RatingCountry, query.VideoLanguages, token)
                .ConfigureAwait(false) is { } details
                ? DetailsOf(details)
                : null, cancellationToken);
    }

    public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) =>
        budget.RunAsync(TmdbCallKind.Request, async token => await client.GetPersonAsync(personKey, language, token).ConfigureAwait(false) is { } person
            ? new CataloguePerson
            {
                Key = personKey,
                Biography = person.Biography,
                BirthDate = person.BirthDate,
                DeathDate = person.DeathDate,
                BirthPlace = person.BirthPlace,
                KnownFor = person.KnownFor,
            }
            : null, cancellationToken);

    public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
        budget.RunAsync<IReadOnlyList<CatalogueTitle>?>(TmdbCallKind.Request, async token =>
            await client.GetPersonTitlesAsync(personKey, language, token).ConfigureAwait(false) is { } titles ? [.. titles.Select(TitleOf)] : null,
            cancellationToken);

    public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return budget.RunAsync(TmdbCallKind.Request,
            token => client.GetRecommendationsAsync(query.ContentKind, query.Key, query.Language, token), cancellationToken);
    }

    /// <summary>The episodes that aired in the window, from the seasons that can hold one (<see cref="SeasonsFor"/>).</summary>
    public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return budget.RunAsync<IReadOnlyList<CatalogueAiredEpisode>?>(TmdbCallKind.AiredEpisodes, async token =>
        {
            if (await client.GetTitleAsync(CatalogueContentKinds.Series, query.Key, TmdbLanguages.English, token).ConfigureAwait(false) is not { } title)
                return null;
            var seasons = await airedSeasons.GetAsync(query.Key, SeasonsFor(title.Seasons, query.From, query.To), token).ConfigureAwait(false);
            return [.. seasons.SelectMany(s => s.Episodes
                .Where(e => e.AirDate >= query.From && e.AirDate <= query.To)
                .Select(e => new CatalogueAiredEpisode(s.Season, e.Episode, e.AirDate)))];
        }, cancellationToken);
    }

    public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return budget.RunAsync(TmdbCallKind.Request, async token =>
            await client.SearchExactAsync(search.ContentKind, search.Title, search.Year, search.Language, token).ConfigureAwait(false) is { } hit
                ? TitleOf(hit)
                : null, cancellationToken);
    }

    /// <summary>
    /// The seasons with episodes that started by <paramref name="to"/>, ascending; a regular one only when no later regular season
    /// started before <paramref name="from"/>.
    /// </summary>
    internal static IReadOnlyList<int> SeasonsFor(IReadOnlyList<TmdbSeason> seasons, DateOnly from, DateOnly to)
    {
        var regular = seasons.Where(s => s.Number > 0).ToList();
        return [.. seasons
            .Where(s => s.EpisodeCount > 0 && s.AirDate <= to)
            .Where(s => s.Number == 0 || !regular.Any(later => later.Number > s.Number && later.AirDate < from))
            .Select(s => s.Number)
            .Order()];
    }

    private async Task<CataloguePage> CurrentSeasonAsync(string contentKind, int page, string language, CancellationToken cancellationToken)
    {
        if (page > 1)
            return new CataloguePage([], page, 1);
        var titles = await currentSeason.GetAsync(contentKind, language, cancellationToken).ConfigureAwait(false);
        return new CataloguePage([.. titles.Select(TitleOf)], 1, titles.Count == 0 ? 0 : 1);
    }

    /// <summary>The region of regional lists: <c>de-DE</c> gives <c>DE</c>, a language without a region <c>US</c>.</summary>
    private static string RegionOf(string language) => language.Length == 5 && language[2] == '-' ? language[3..].ToUpperInvariant() : "US";

    private static CatalogueTitle TitleOf(TmdbDiscoverItem item) =>
        new(item.TmdbId, item.ContentKind, item.Title, item.Year, item.Overview, TmdbImages.KeyOf(item.PosterPath), item.Rating);

    private static CatalogueTitleInfo InfoOf(TmdbTitle title) => new()
    {
        Title = new CatalogueTitle(title.TmdbId, title.ContentKind, title.Title, title.Year, title.Overview, TmdbImages.KeyOf(title.PosterPath)),
        AlternateIds = title.TvdbId is { } tvdb ? new Dictionary<string, string>(StringComparer.Ordinal) { [Tvdb] = tvdb } : [],
        IsAnime = title.IsAnime,
        Seasons = [.. title.Seasons.Select(s => new CatalogueSeason(s.Number, s.Name, s.EpisodeCount, s.AirDate))],
    };

    private static CatalogueTitleDetails DetailsOf(TmdbTitleDetails details) => new()
    {
        Title = new CatalogueTitle(
            details.TmdbId, details.ContentKind, details.Title, details.Year, details.Overview, TmdbImages.KeyOf(details.PosterPath), details.Rating),
        OriginalTitle = details.OriginalTitle,
        Tagline = details.Tagline,
        Genres = details.Genres,
        RuntimeMinutes = details.RuntimeMinutes,
        ContentRating = details.Certification,
        VoteCount = details.VoteCount,
        Adult = details.Adult,
        BackdropKey = TmdbImages.KeyOf(details.BackdropPath),
        Backdrops = Images(details.Backdrops),
        Posters = Images(details.Posters),
        Trailers = [.. details.Videos.Select(v => new CatalogueVideo(v.Key, v.Name, v.Type, v.Language, v.Official, v.PublishedAt))],
        Cast = Credits(details.Cast),
        Crew = Credits(details.Crew),
        OriginalLanguage = details.OriginalLanguage,
    };

    private static List<CatalogueImage> Images(IReadOnlyList<TmdbImage> images) =>
        [.. images.Select(i => TmdbImages.KeyOf(i.Path) is { } key ? new CatalogueImage(key, i.Width, i.Height) : null).OfType<CatalogueImage>()];

    private static List<CatalogueCredit> Credits(IReadOnlyList<TmdbCredit> credits) =>
        [.. credits.Select(c => new CatalogueCredit(c.TmdbId, c.Name, c.Kind, c.Role, TmdbImages.KeyOf(c.ProfilePath)))];
}
