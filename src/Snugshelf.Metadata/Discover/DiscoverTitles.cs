using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Catalogue titles for the request dialog, the request flow and the sync (D146), in the server language, from the
/// title's provider (<see cref="CatalogueAccess"/> order: 400, 409, 404, then 503 for an outage). Titles and their aired
/// episodes are kept in memory for <see cref="DiscoverService.CacheFor"/>, like the Discover lists.
/// </summary>
public sealed class DiscoverTitles(IDbContextFactory<SnugshelfDbContext> contexts, CatalogueAccess catalogue, TimeProvider time) : IDiscoverTitles
{
    private const int MaxCached = 1000;

    private sealed record TitleKey(DiscoverKind Kind, CatalogueId Id, string Language);

    private sealed record AiredKey(CatalogueId Id, DateOnly Today);

    private readonly ConcurrentDictionary<TitleKey, (CatalogueTitleInfo Title, DateTimeOffset ExpiresAt)> _titles = new();
    private readonly ConcurrentDictionary<AiredKey, (IReadOnlyList<CatalogueAiredEpisode> Aired, DateTimeOffset ExpiresAt)> _aired = new();

    public async Task<RequestResult<DiscoverTitle>> GetTitleAsync(DiscoverKind kind, CatalogueId catalogueId, bool includeAiredEpisodes, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind))
            return Fail(CatalogueAccess.Invalid);
        var (provider, refusal) = await catalogue.ResolveAsync(catalogueId, cancellationToken).ConfigureAwait(false);
        if (provider is null)
            return Fail(refusal!);
        string language;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        try
        {
            var key = new TitleKey(kind, catalogueId, language);
            CatalogueTitleInfo title;
            if (_titles.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            {
                title = cached.Title;
            }
            else
            {
                var query = new CatalogueTitleQuery { Key = catalogueId.Key, ContentKind = CatalogueContent.Of(kind), Language = language };
                if (await provider.GetTitleAsync(query, cancellationToken).ConfigureAwait(false) is not { } found)
                    return RequestResult<DiscoverTitle>.Fail(StatusCodes.Status404NotFound, CatalogueErrors.NotFound, "The catalogue does not know this title.");
                title = found;
                Store(_titles, key, (title, now + DiscoverService.CacheFor));
            }
            var show = includeAiredEpisodes && kind == DiscoverKind.Show;
            // A season that has not started has no aired episode, so a show without a started season needs no call.
            IReadOnlyList<CatalogueAiredEpisode> aired = show && title.Seasons.Any(s => s.EpisodeCount > 0 && s.AirDate is { } start && start <= today)
                ? await AiredAsync(provider, catalogueId, today, now, cancellationToken).ConfigureAwait(false)
                : [];
            var seasons = new List<DiscoverSeason>(title.Seasons.Count);
            foreach (var season in title.Seasons.DistinctBy(s => s.Number).OrderBy(s => s.Number))
            {
                IReadOnlyList<int>? episodes = show
                    ? [.. aired.Where(e => e.SeasonNumber == season.Number && e.AirDate <= today).Select(e => e.EpisodeNumber).Distinct().Order()]
                    : null;
                seasons.Add(new DiscoverSeason(season.Number, season.Name, season.EpisodeCount, season.AirDate, episodes));
            }
            return RequestResult<DiscoverTitle>.Ok(new DiscoverTitle(
                kind, catalogueId, title.Title.Title, title.Title.Year, title.Title.Summary,
                ProviderImageKeys.StoredOf(catalogueId.Provider, title.Title.PosterKey),
                title.AlternateIds.Count == 0 ? null : new Dictionary<string, string>(title.AlternateIds, StringComparer.Ordinal),
                title.IsAnime, seasons));
        }
        catch (ProviderUnavailableException)
        {
            return Fail(CatalogueAccess.Unavailable);
        }
    }

    private async Task<IReadOnlyList<CatalogueAiredEpisode>> AiredAsync(
        ICatalogueProvider provider, CatalogueId id, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var key = new AiredKey(id, today);
        if (_aired.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Aired;
        var aired = await provider.GetAiredEpisodesAsync(new CatalogueAiredQuery { Key = id.Key, From = DateOnly.MinValue, To = today }, cancellationToken)
            .ConfigureAwait(false) ?? [];
        Store(_aired, key, (aired, now + DiscoverService.CacheFor));
        return aired;
    }

    private static void Store<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, TKey key, TValue value)
        where TKey : notnull
    {
        if (cache.Count >= MaxCached)
            cache.Clear();
        cache[key] = value;
    }

    private static RequestResult<DiscoverTitle> Fail(CatalogueRefusal refusal) => RequestResult<DiscoverTitle>.Fail(refusal.Status, refusal.Code, refusal.Message, refusal.Text);
}
