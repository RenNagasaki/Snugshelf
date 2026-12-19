using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Catalogue titles (TMDB) for the request dialog, the request flow and the sync (D146), in the server language. Titles and the aired
/// episodes of a season are kept in memory for <see cref="DiscoverService.CacheFor"/>, like the Discover lists.
/// </summary>
public sealed class DiscoverTitles(IDbContextFactory<SnugshelfDbContext> contexts, ITmdbClientProvider tmdb, TimeProvider time) : IDiscoverTitles
{
    private const int MaxCached = 1000;

    private sealed record TitleKey(DiscoverKind Kind, string TmdbId, string Language);

    private sealed record SeasonKey(string TmdbId, int Season, DateOnly Today);

    private readonly ConcurrentDictionary<TitleKey, (TmdbTitle Title, DateTimeOffset ExpiresAt)> _titles = new();
    private readonly ConcurrentDictionary<SeasonKey, (IReadOnlyList<int> Aired, DateTimeOffset ExpiresAt)> _seasons = new();

    public async Task<RequestResult<DiscoverTitle>> GetTitleAsync(DiscoverKind kind, CatalogueId catalogueId, bool includeAiredEpisodes, CancellationToken cancellationToken)
    {
        var check = TransitionalCatalogue.CheckTitle(catalogueId);
        if (check == CatalogueTitleCheck.Invalid || !Enum.IsDefined(kind))
            return RequestResult<DiscoverTitle>.Fail(StatusCodes.Status400BadRequest, CatalogueErrors.IdInvalid, "kind is movie or show, catalogueId tmdb:<positive number>.");
        if (check == CatalogueTitleCheck.NotServed)
            return RequestResult<DiscoverTitle>.Fail(StatusCodes.Status404NotFound, CatalogueErrors.NotFound, "No catalogue serves this title.");
        if (tmdb.Client is not { } client)
            return Unavailable();
        var tmdbId = catalogueId.Key;
        string language;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        try
        {
            var key = new TitleKey(kind, tmdbId, language);
            TmdbTitle title;
            if (_titles.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            {
                title = cached.Title;
            }
            else
            {
                if (await client.GetTitleAsync(kind, tmdbId, language, cancellationToken).ConfigureAwait(false) is not { } found)
                    return RequestResult<DiscoverTitle>.Fail(StatusCodes.Status404NotFound, DiscoverService.NotFoundCode, "TMDB does not know this title.");
                title = found;
                Store(_titles, key, (title, now + DiscoverService.CacheFor));
            }
            var seasons = new List<DiscoverSeason>(title.Seasons.Count);
            foreach (var season in title.Seasons)
            {
                IReadOnlyList<int>? aired = null;
                if (includeAiredEpisodes && kind == DiscoverKind.Show)
                    aired = await AiredAsync(client, tmdbId, season, today, now, cancellationToken).ConfigureAwait(false);
                seasons.Add(new DiscoverSeason(season.Number, season.Name, season.EpisodeCount, season.AirDate, aired));
            }
            return RequestResult<DiscoverTitle>.Ok(new DiscoverTitle(
                kind, catalogueId, title.Title, title.Year, title.Overview, title.PosterPath, AlternateIds(title.TvdbId), title.IsAnime, seasons));
        }
        catch (TmdbUnavailableException)
        {
            return Unavailable();
        }
    }

    private async Task<IReadOnlyList<int>> AiredAsync(TmdbClient client, string tmdbId, TmdbSeason season, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A season that has not started has no aired episode, so it needs no call.
        if (season.EpisodeCount == 0 || season.AirDate is not { } start || start > today)
            return [];
        var key = new SeasonKey(tmdbId, season.Number, today);
        if (_seasons.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Aired;
        var aired = await client.GetAiredEpisodesAsync(tmdbId, season.Number, today, cancellationToken).ConfigureAwait(false) ?? [];
        Store(_seasons, key, (aired, now + DiscoverService.CacheFor));
        return aired;
    }

    private static Dictionary<string, string>? AlternateIds(string? tvdbId) =>
        string.IsNullOrWhiteSpace(tvdbId) ? null : new Dictionary<string, string>(StringComparer.Ordinal) { [TransitionalCatalogue.TvdbProviderId] = tvdbId.Trim() };

    private static void Store<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, TKey key, TValue value)
        where TKey : notnull
    {
        if (cache.Count >= MaxCached)
            cache.Clear();
        cache[key] = value;
    }

    private static RequestResult<DiscoverTitle> Unavailable() =>
        RequestResult<DiscoverTitle>.Fail(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB is not configured or not reachable.");
}
