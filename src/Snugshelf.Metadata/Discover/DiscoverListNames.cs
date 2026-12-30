namespace Snugshelf.Metadata.Discover;

/// <summary>The areas of Discover (D127), the parameter <c>category</c> of the Discover API.</summary>
public enum DiscoverCategory
{
    Movies,
    Shows,
    Anime,
}

/// <summary>
/// The lists per area (D127), the parameter <c>list</c> of the Discover API. <see cref="OnTheAir"/> and
/// <see cref="AiringToday"/> (D155) exist for shows and anime shows, <see cref="CurrentSeason"/> only for anime.
/// </summary>
public enum DiscoverList
{
    Trending,
    Popular,
    NowPlaying,
    Upcoming,
    TopRated,
    OnTheAir,
    AiringToday,
    CurrentSeason,
}
