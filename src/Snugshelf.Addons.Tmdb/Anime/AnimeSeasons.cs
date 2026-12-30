namespace Snugshelf.Addons.Tmdb;

/// <summary>An AniList season (<c>WINTER</c>, <c>SPRING</c>, <c>SUMMER</c>, <c>FALL</c>) with its year.</summary>
internal sealed record AnimeSeason(string Season, int Year);

/// <summary>Season rules of the anime current season (D155 (j)).</summary>
internal static class AnimeSeasons
{
    /// <summary>December belongs to WINTER of the next year; January and February WINTER, then three months per season.</summary>
    public static AnimeSeason Current(DateOnly today) => today.Month switch
    {
        12 => new AnimeSeason("WINTER", today.Year + 1),
        1 or 2 => new AnimeSeason("WINTER", today.Year),
        3 or 4 or 5 => new AnimeSeason("SPRING", today.Year),
        6 or 7 or 8 => new AnimeSeason("SUMMER", today.Year),
        _ => new AnimeSeason("FALL", today.Year),
    };
}
