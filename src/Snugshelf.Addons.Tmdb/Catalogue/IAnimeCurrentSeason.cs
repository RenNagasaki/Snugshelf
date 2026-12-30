using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The titles behind the lists <c>anime.current-season.*</c>. An implementation is a singleton: one load per season and language
/// runs on independently of the request that started it and serves every waiting request, movies and series alike.
/// </summary>
internal interface IAnimeCurrentSeason
{
    /// <summary>
    /// The titles of <paramref name="contentKind"/> of the current season in the order of AniList. <paramref name="cancellationToken"/>
    /// ends only this wait (<see cref="OperationCanceledException"/>), never the load: it carries the budget of the request.
    /// </summary>
    /// <exception cref="ProviderUnavailableException">The load failed; the next call starts a new one.</exception>
    Task<IReadOnlyList<TmdbDiscoverItem>> GetAsync(string contentKind, string language, CancellationToken cancellationToken);
}
